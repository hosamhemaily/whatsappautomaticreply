using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace WhatsAppInbox.Api.Data;

public static class MetaEventIngestor
{
    public static async Task<bool> ProcessAsync(JsonElement root, InboxDbContext db, CancellationToken ct)
    {
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.Object)
            root = body;
        if (StringValue(root, "object") != "whatsapp_business_account") return false;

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
                                contact = await db.Contacts.SingleOrDefaultAsync(c => c.WaId == waId, ct) ?? new Contact { WaId = waId };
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
        return true;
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
}
