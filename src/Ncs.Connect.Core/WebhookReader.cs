using System.Globalization;
using System.Text.Json;

namespace Ncs.Connect.Core;

public static class WebhookReader
{
    private static string Read(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    private static IEnumerable<JsonElement> Array(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];
    private static DateTimeOffset Timestamp(JsonElement e)
    {
        if (!long.TryParse(Read(e, "timestamp"), NumberStyles.None, CultureInfo.InvariantCulture, out long unix))
            throw new ConnectException("WEBHOOK_TIMESTAMP_INVALID");
        try { return DateTimeOffset.FromUnixTimeSeconds(unix); }
        catch (ArgumentOutOfRangeException) { throw new ConnectException("WEBHOOK_TIMESTAMP_INVALID"); }
    }
    public static WebhookBatch Parse(JsonElement root)
    {
        if (Read(root, "object") != "whatsapp_business_account") throw new ConnectException("WEBHOOK_OBJECT_INVALID");
        List<InboundMessage> messages = []; List<MessageStatus> statuses = [];
        foreach (var entry in Array(root, "entry"))
        {
            string waba = Read(entry, "id");
            foreach (var change in Array(entry, "changes"))
            {
                if (Read(change, "field") != "messages") continue;
                if (!change.TryGetProperty("value", out var value) || !value.TryGetProperty("metadata", out var metadata)) continue;
                string phone = Read(metadata, "phone_number_id");
                if (!MessagingRules.IsGraphId(waba) || !MessagingRules.IsGraphId(phone)) throw new ConnectException("WEBHOOK_ROUTE_INVALID");
                var names = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var contact in Array(value, "contacts"))
                    if (contact.TryGetProperty("profile", out var profile)) names[Read(contact, "wa_id")] = Read(profile, "name");
                foreach (var message in Array(value, "messages"))
                {
                    string id = Read(message, "id"), from = Read(message, "from"), kind = Read(message, "type");
                    if (id.Length == 0 || from.Length == 0) throw new ConnectException("WEBHOOK_MESSAGE_INVALID");
                    string text = kind == "text" && message.TryGetProperty("text", out var t) ? Read(t, "body") : "[" + kind + "]";
                    messages.Add(new(waba, phone, id, from, names.GetValueOrDefault(from, from), kind, text, Timestamp(message)));
                }
                foreach (var status in Array(value, "statuses"))
                {
                    string state = Read(status, "status");
                    if (state is not ("sent" or "delivered" or "read" or "failed")) continue;
                    statuses.Add(new(waba, phone, Read(status, "id"), state, Timestamp(status)));
                }
            }
        }
        return new(messages, statuses);
    }
}
