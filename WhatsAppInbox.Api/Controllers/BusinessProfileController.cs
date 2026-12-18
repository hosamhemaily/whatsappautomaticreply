using System.Text;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using WhatsAppInbox.Api.Data;

namespace WhatsAppInbox.Api.Controllers;

[ApiController]
[Route("api")]
public sealed class BusinessProfileController(InboxDbContext db, IConfiguration config) : ControllerBase
{
    [HttpGet("business-profile")]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var profile = await db.BusinessProfiles.SingleAsync(x => x.Id == 1, ct);
        return Ok(profile);
    }

    // n8n uses this endpoint to add the user's saved business facts to the AI prompt.
    [HttpGet("integrations/n8n/business-profile")]
    [AllowAnonymous]
    public async Task<IActionResult> GetForN8n(CancellationToken ct)
    {
        if (!HasIntegrationSecret()) return Unauthorized();
        var profile = await db.BusinessProfiles.AsNoTracking().SingleAsync(x => x.Id == 1, ct);
        return Ok(new
        {
            profile.BusinessName,
            profile.BusinessType,
            profile.Services,
            profile.Pricing,
            profile.Policies,
            profile.TrialLink,
            profile.ReplyLanguage,
            profile.Tone,
            profile.AdditionalInstructions,
            profile.CustomerGoals,
            profile.InformationToCollect,
            profile.Availability,
            profile.AfterRequest,
            profile.UpdatedAt
        });
    }

    [HttpPut("business-profile")]
    public async Task<IActionResult> Save(BusinessProfileRequest request, CancellationToken ct)
    {
        var fields = new (string Name, string? Value, int MaxLength)[]
        {
            ("Business name", request.BusinessName, 160),
            ("Business type", request.BusinessType, 200),
            ("Services", request.Services, 5000),
            ("Pricing", request.Pricing, 5000),
            ("Policies", request.Policies, 5000),
            ("Trial link", request.TrialLink, 1000),
            ("Reply language", request.ReplyLanguage, 32),
            ("Tone", request.Tone, 80),
            ("Additional instructions", request.AdditionalInstructions, 5000),
            ("Customer goals", request.CustomerGoals, 5000),
            ("Information to collect", request.InformationToCollect, 5000),
            ("Availability", request.Availability, 3000),
            ("After request", request.AfterRequest, 3000)
        };
        var invalid = fields.FirstOrDefault(f => (f.Value?.Length ?? 0) > f.MaxLength);
        if (invalid.Value is not null)
            return BadRequest(new { error = $"{invalid.Name} must be {invalid.MaxLength} characters or fewer." });
        if (string.IsNullOrWhiteSpace(request.BusinessType))
            return BadRequest(new { error = "Please enter the type of business." });
        if (string.IsNullOrWhiteSpace(request.Services))
            return BadRequest(new { error = "Please describe the services or products." });

        var profile = await db.BusinessProfiles.SingleAsync(x => x.Id == 1, ct);
        profile.BusinessName = request.BusinessName?.Trim() ?? "";
        profile.BusinessType = request.BusinessType.Trim();
        profile.Services = request.Services.Trim();
        profile.Pricing = request.Pricing?.Trim() ?? "";
        profile.Policies = request.Policies?.Trim() ?? "";
        profile.TrialLink = request.TrialLink?.Trim() ?? "";
        profile.ReplyLanguage = request.ReplyLanguage?.Trim() is { Length: > 0 } language ? language : "customer";
        profile.Tone = request.Tone?.Trim() is { Length: > 0 } tone ? tone : "friendly";
        profile.AdditionalInstructions = request.AdditionalInstructions?.Trim() ?? "";
        profile.CustomerGoals = request.CustomerGoals?.Trim() ?? "";
        profile.InformationToCollect = request.InformationToCollect?.Trim() ?? "";
        profile.Availability = request.Availability?.Trim() ?? "";
        profile.AfterRequest = request.AfterRequest?.Trim() ?? "";
        profile.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return Ok(profile);
    }

    private bool HasIntegrationSecret()
    {
        var expected = config["N8n:SharedSecret"];
        return !string.IsNullOrWhiteSpace(expected) &&
            HttpContext.Request.Headers.TryGetValue("X-Integration-Key", out var supplied) &&
            CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(supplied.ToString()));
    }
}

public sealed record BusinessProfileRequest(
    string? BusinessName,
    string? BusinessType,
    string? Services,
    string? Pricing,
    string? Policies,
    string? TrialLink,
    string? ReplyLanguage,
    string? Tone,
    string? AdditionalInstructions,
    string? CustomerGoals,
    string? InformationToCollect,
    string? Availability,
    string? AfterRequest);
