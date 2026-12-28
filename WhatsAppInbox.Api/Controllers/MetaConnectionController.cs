using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.Json.Serialization;
using WhatsAppInbox.Api.Data;

namespace WhatsAppInbox.Api.Controllers;

[ApiController]
[Route("api/meta")]
public sealed class MetaConnectionController(
    InboxDbContext db,
    IConfiguration config,
    IHttpClientFactory clients,
    IDataProtectionProvider protection) : ControllerBase
{
    private readonly IDataProtector tokenProtector = protection.CreateProtector("WhatsAppInbox.MetaAccessToken.v1");

    [HttpGet("connection")]
    public async Task<IActionResult> GetConnection(CancellationToken ct)
    {
        var connection = await db.WhatsAppConnections.AsNoTracking().OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct);
        return connection is null
            ? Ok(new { connected = false })
            : Ok(new { connected = true, connection.BusinessId, connection.WabaId, connection.PhoneNumberId, connection.DisplayPhoneNumber, connection.CreatedAt });
    }

    // The browser sends Meta's short-lived code here. The App Secret never leaves the server,
    // and the exchanged access token is protected before it is written to PostgreSQL.
    [HttpPost("embedded-signup/complete")]
    public async Task<IActionResult> Complete(EmbeddedSignupRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Code) || request.Code.Length > 4096 ||
            !ValidId(request.BusinessId) || !ValidId(request.WabaId) || !ValidId(request.PhoneNumberId))
            return BadRequest(new { error = "Meta did not return the required signup code and account identifiers." });

        var appId = config["Meta:AppId"];
        var appSecret = config["Meta:AppSecret"];
        var graphVersion = config["Meta:GraphVersion"];
        if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(appSecret) || string.IsNullOrWhiteSpace(graphVersion))
            return Problem("Set Meta__AppId, Meta__AppSecret, and Meta__GraphVersion in the API environment.", statusCode: 503);

        var client = clients.CreateClient("meta");
        var exchangeUrl = $"https://graph.facebook.com/{graphVersion}/oauth/access_token" +
            $"?client_id={Uri.EscapeDataString(appId)}&client_secret={Uri.EscapeDataString(appSecret)}&code={Uri.EscapeDataString(request.Code)}";
        using var exchangeResponse = await client.GetAsync(exchangeUrl, ct);
        if (!exchangeResponse.IsSuccessStatusCode)
            return BadRequest(new { error = "Meta could not exchange the temporary signup code. Restart the signup flow and try again." });

        var tokenResult = await exchangeResponse.Content.ReadFromJsonAsync<MetaTokenResponse>(cancellationToken: ct);
        if (string.IsNullOrWhiteSpace(tokenResult?.AccessToken))
            return BadRequest(new { error = "Meta did not return an access token for this signup." });

        // Confirm the returned phone number belongs to the WABA reported by the signup flow.
        using var verifyRequest = new HttpRequestMessage(HttpMethod.Get,
            $"https://graph.facebook.com/{graphVersion}/{request.WabaId}/phone_numbers?fields=id,display_phone_number");
        verifyRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokenResult.AccessToken);
        using var verifyResponse = await client.SendAsync(verifyRequest, ct);
        if (!verifyResponse.IsSuccessStatusCode)
            return BadRequest(new { error = "Meta authorization succeeded, but the WhatsApp account could not be verified. Check that whatsapp_business_management is granted." });

        var phones = await verifyResponse.Content.ReadFromJsonAsync<MetaPhoneNumbersResponse>(cancellationToken: ct);
        var phone = phones?.Data?.SingleOrDefault(x => x.Id == request.PhoneNumberId);
        if (phone is null)
            return BadRequest(new { error = "The selected phone number was not found under the WhatsApp account returned by Meta." });

        var businessId = request.BusinessId!;
        var wabaId = request.WabaId!;
        var phoneNumberId = phone.Id!;

        var encryptedToken = tokenProtector.Protect(tokenResult.AccessToken);
        var connection = await db.WhatsAppConnections.SingleOrDefaultAsync(x => x.PhoneNumberId == phoneNumberId, ct);
        if (connection is null)
        {
            connection = new WhatsAppConnection
            {
                BusinessId = businessId,
                WabaId = wabaId,
                PhoneNumberId = phoneNumberId,
                DisplayPhoneNumber = phone.DisplayPhoneNumber,
                EncryptedAccessToken = encryptedToken
            };
            db.WhatsAppConnections.Add(connection);
        }
        else
        {
            connection.BusinessId = businessId;
            connection.WabaId = wabaId;
            connection.DisplayPhoneNumber = phone.DisplayPhoneNumber;
            connection.EncryptedAccessToken = encryptedToken;
            connection.CreatedAt = DateTimeOffset.UtcNow;
        }

        await db.SaveChangesAsync(ct);
        return Ok(new { connected = true, connection.BusinessId, connection.WabaId, connection.PhoneNumberId, connection.DisplayPhoneNumber, connection.CreatedAt });
    }

    private static bool ValidId(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 64 && value.All(char.IsAsciiDigit);

    private sealed record MetaTokenResponse([property: JsonPropertyName("access_token")] string? AccessToken);
    private sealed record MetaPhoneNumbersResponse(List<MetaPhoneNumber>? Data);
    private sealed record MetaPhoneNumber(string? Id, [property: JsonPropertyName("display_phone_number")] string? DisplayPhoneNumber);
}

public sealed record EmbeddedSignupRequest(string? Code, string? BusinessId, string? WabaId, string? PhoneNumberId);
