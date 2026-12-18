using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using WhatsAppInbox.Api.Data;

namespace WhatsAppInbox.Api.Controllers;

[ApiController]
[Route("api/webhooks/meta")]
[AllowAnonymous]
public sealed class MetaWebhookController(InboxDbContext db, IConfiguration config, ILogger<MetaWebhookController> logger) : ControllerBase
{
    [HttpGet]
    public IActionResult Verify(
        [FromQuery(Name = "hub.mode")] string? mode,
        [FromQuery(Name = "hub.verify_token")] string? verifyToken,
        [FromQuery(Name = "hub.challenge")] string? challenge)
    {
        var expected = config["Meta:WebhookVerifyToken"];
        if (mode != "subscribe" || string.IsNullOrWhiteSpace(challenge) || !FixedEquals(expected, verifyToken))
            return Unauthorized();
        return Content(challenge, "text/plain");
    }

    [HttpPost]
    [Consumes("application/json")]
    [RequestSizeLimit(2_000_000)]
    public async Task<IActionResult> Receive(CancellationToken ct)
    {
        var appSecret = config["Meta:AppSecret"];
        if (string.IsNullOrWhiteSpace(appSecret)) return Problem("Meta app secret is not configured.", statusCode: 503);

        await using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, ct);
        var body = buffer.ToArray();
        if (!IsValidSignature(body, appSecret, Request.Headers["X-Hub-Signature-256"].ToString())) return Unauthorized();

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        if (StringValue(root, "object") != "whatsapp_business_account") return BadRequest();
        var contacts = new Dictionary<string, Contact>(StringComparer.Ordinal);

        if (root.TryGetProperty("entry", out var entries) && entries.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in entries.EnumerateArray())
            {
                if (!entry.TryGetProperty("changes", out var changes) || changes.ValueKind != JsonValueKind.Array) continue;
                foreach (var change in changes.EnumerateArray())
                {
                    if (StringValue(change, "field") != "messages" || !change.TryGetProperty("value", out var value)) continue;
                    var names = ReadContactNames(value);

                    if (value.TryGetProperty("messages", out var inbound) && inbound.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in inbound.EnumerateArray())
                        {
                            var metaId = StringValue(item, "id");
                            var waId = StringValue(item, "from");
                            if (string.IsNullOrWhiteSpace(metaId) || string.IsNullOrWhiteSpace(waId)) continue;
                            if (await db.Messages.AnyAsync(m => m.MetaMessageId == metaId, ct)) continue;

                            if (!contacts.TryGetValue(waId, out var contact))
                            {
                                contact = await db.Contacts.SingleOrDefaultAsync(c => c.WaId == waId, ct)
                                    ?? new Contact { WaId = waId };
                                if (db.Entry(contact).State == EntityState.Detached) db.Contacts.Add(contact);
                                contacts[waId] = contact;
                            }
                            if (names.TryGetValue(waId, out var name) && !string.IsNullOrWhiteSpace(name)) contact.Name = name;
                            contact.UpdatedAt = DateTimeOffset.UtcNow;

                            var kind = StringValue(item, "type") ?? "unknown";
                            var text = kind == "text" && item.TryGetProperty("text", out var textObject)
                                ? StringValue(textObject, "body")
                                : null;
                            text = string.IsNullOrWhiteSpace(text) ? $"[{kind} message received]" : text;
                            var timestamp = DateTimeOffset.UtcNow;
                            if (long.TryParse(StringValue(item, "timestamp"), out var unix))
                            {
                                try { timestamp = DateTimeOffset.FromUnixTimeSeconds(unix); }
                                catch (ArgumentOutOfRangeException) { }
                            }
                            db.Messages.Add(new InboxMessage
                            {
                                Contact = contact,
                                MetaMessageId = metaId,
                                Direction = "inbound",
                                Text = text,
                                Source = "meta",
                                Status = "received",
                                CreatedAt = timestamp
                            });
                        }
                    }

                    if (value.TryGetProperty("statuses", out var statuses) && statuses.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in statuses.EnumerateArray())
                        {
                            var metaId = StringValue(item, "id");
                            var status = StringValue(item, "status");
                            if (string.IsNullOrWhiteSpace(metaId) || string.IsNullOrWhiteSpace(status)) continue;
                            var sentMessage = await db.Messages.SingleOrDefaultAsync(m => m.MetaMessageId == metaId, ct);
                            if (sentMessage is not null) sentMessage.Status = status;
                        }
                    }
                }
            }
        }

        await db.SaveChangesAsync(ct);
        logger.LogInformation("Accepted Meta WhatsApp webhook event");
        return Ok();
    }

    private static Dictionary<string, string> ReadContactNames(JsonElement value)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!value.TryGetProperty("contacts", out var list) || list.ValueKind != JsonValueKind.Array) return names;
        foreach (var contact in list.EnumerateArray())
        {
            var waId = StringValue(contact, "wa_id");
            var name = contact.TryGetProperty("profile", out var profile) ? StringValue(profile, "name") : null;
            if (!string.IsNullOrWhiteSpace(waId) && !string.IsNullOrWhiteSpace(name)) names[waId] = name;
        }
        return names;
    }

    private static string? StringValue(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool IsValidSignature(byte[] body, string appSecret, string signatureHeader)
    {
        if (!signatureHeader.StartsWith("sha256=", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            var provided = Convert.FromHexString(signatureHeader[7..]);
            var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(appSecret), body);
            return CryptographicOperations.FixedTimeEquals(expected, provided);
        }
        catch (FormatException) { return false; }
    }

    private static bool FixedEquals(string? expected, string? provided)
    {
        if (string.IsNullOrEmpty(expected) || provided is null) return false;
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        var providedBytes = Encoding.UTF8.GetBytes(provided);
        return expectedBytes.Length == providedBytes.Length && CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
    }
}
