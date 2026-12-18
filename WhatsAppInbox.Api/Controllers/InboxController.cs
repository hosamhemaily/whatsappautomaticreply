using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using WhatsAppInbox.Api.Data;

namespace WhatsAppInbox.Api.Controllers;

[ApiController]
[Route("api")]
public sealed class InboxController(InboxDbContext db, IConfiguration config, IHttpClientFactory clients) : ControllerBase
{
    [HttpGet("conversations")]
    public async Task<IActionResult> Conversations(CancellationToken ct)
    {
        var rows = await db.Contacts.Select(c => new {
            c.Id, c.WaId, c.Name,
            LastMessage = c.Messages.OrderByDescending(m => m.CreatedAt).Select(m => new { m.Text, m.Direction, m.CreatedAt, m.Status, m.Source }).FirstOrDefault(),
            MessageCount = c.Messages.Count()
        }).OrderByDescending(c => c.LastMessage == null ? DateTimeOffset.MinValue : c.LastMessage.CreatedAt).ToListAsync(ct);
        return Ok(rows);
    }

    [HttpGet("conversations/{contactId:guid}/messages")]
    public async Task<IActionResult> Messages(Guid contactId, CancellationToken ct)
    {
        if (!await db.Contacts.AnyAsync(c => c.Id == contactId, ct)) return NotFound();
        var messages = await db.Messages.Where(m => m.ContactId == contactId).OrderBy(m => m.CreatedAt)
            .Select(m => new { m.Id, m.Direction, m.Text, m.Status, m.Source, m.CreatedAt }).ToListAsync(ct);
        return Ok(messages);
    }

    [HttpPost("conversations/{contactId:guid}/reply")]
    public async Task<IActionResult> Reply(Guid contactId, ReplyRequest request, CancellationToken ct)
    {
        var contact = await db.Contacts.SingleOrDefaultAsync(c => c.Id == contactId, ct);
        if (contact is null) return NotFound();
        var text = request.Text?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > 4096) return BadRequest(new { error = "Reply must contain 1–4096 characters." });

        var token = config["Meta:AccessToken"];
        var phoneId = config["Meta:PhoneNumberId"];
        var graphVersion = config["Meta:GraphVersion"];
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(phoneId) || string.IsNullOrWhiteSpace(graphVersion))
            return Problem("Meta test credentials are not configured. Set Meta__AccessToken, Meta__PhoneNumberId and Meta__GraphVersion.", statusCode: 503);

        var payload = JsonSerializer.Serialize(new { messaging_product = "whatsapp", recipient_type = "individual", to = contact.WaId, type = "text", text = new { body = text } });
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, $"https://graph.facebook.com/{graphVersion}/{phoneId}/messages");
        httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        httpRequest.Content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var response = await clients.CreateClient("meta").SendAsync(httpRequest, ct);
        var responseBody = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode) return StatusCode((int)response.StatusCode, new { error = "Meta rejected the send request.", detail = responseBody });

        using var json = JsonDocument.Parse(responseBody);
        var messageId = json.RootElement.GetProperty("messages")[0].GetProperty("id").GetString();
        var message = new InboxMessage { ContactId = contact.Id, MetaMessageId = messageId, Direction = "outbound", Text = text, Source = "manual", Status = "sent" };
        db.Messages.Add(message);
        await db.SaveChangesAsync(ct);
        return Ok(new { message.Id, message.MetaMessageId, message.Status, message.CreatedAt });
    }

    // n8n calls this only after validating/normalizing Meta's webhook. Keep its shared secret server-side.
    [HttpPost("integrations/n8n/messages")]
    [AllowAnonymous]
    public async Task<IActionResult> Ingest(N8nMessageRequest request, CancellationToken ct)
    {
        if (!HasIntegrationSecret()) return Unauthorized();
        if (string.IsNullOrWhiteSpace(request.WaId) || string.IsNullOrWhiteSpace(request.Text) || request.Text.Length > 4096) return BadRequest();
        if (!string.IsNullOrWhiteSpace(request.MetaMessageId) && await db.Messages.AnyAsync(m => m.MetaMessageId == request.MetaMessageId, ct)) return Ok(new { duplicate = true });
        var contact = await db.Contacts.SingleOrDefaultAsync(c => c.WaId == request.WaId, ct);
        if (contact is null) { contact = new Contact { WaId = request.WaId, Name = request.Name }; db.Contacts.Add(contact); }
        else if (!string.IsNullOrWhiteSpace(request.Name)) contact.Name = request.Name;
        contact.UpdatedAt = DateTimeOffset.UtcNow;
        db.Messages.Add(new InboxMessage { Contact = contact, MetaMessageId = request.MetaMessageId, Direction = request.Direction == "outbound" ? "outbound" : "inbound", Text = request.Text, Source = request.Source ?? "n8n", Status = request.Status ?? "received" });
        await db.SaveChangesAsync(ct);
        return Ok(new { contact.Id });
    }

    // n8n Cloud can forward the trigger payload unchanged; the shared key replaces Meta's signature check here.
    [HttpPost("integrations/n8n/events")]
    [AllowAnonymous]
    public async Task<IActionResult> IngestEvent(JsonElement payload, CancellationToken ct)
    {
        if (!HasIntegrationSecret()) return Unauthorized();
        return await MetaEventIngestor.ProcessAsync(payload, db, ct) ? Ok() : BadRequest(new { error = "Expected a WhatsApp Business Account webhook event." });
    }

    [HttpPost("integrations/n8n/status")]
    [AllowAnonymous]
    public async Task<IActionResult> UpdateStatus(StatusRequest request, CancellationToken ct)
    {
        if (!HasIntegrationSecret()) return Unauthorized();
        var message = await db.Messages.SingleOrDefaultAsync(m => m.MetaMessageId == request.MetaMessageId, ct);
        if (message is null) return NotFound();
        message.Status = request.Status;
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private bool HasIntegrationSecret()
    {
        var expected = config["N8n:SharedSecret"];
        return !string.IsNullOrWhiteSpace(expected) && Request.Headers.TryGetValue("X-Integration-Key", out var supplied) &&
            System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(supplied.ToString()));
    }
}

public sealed record ReplyRequest(string? Text);
public sealed record N8nMessageRequest(string WaId, string? Name, string? MetaMessageId, string Text, string? Direction, string? Source, string? Status);
public sealed record StatusRequest(string MetaMessageId, string Status);
