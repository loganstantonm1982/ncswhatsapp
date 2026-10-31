using System.Text.Json;

namespace Ncs.Connect.Core;

public static class Wire
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
}
public sealed record PublicConfiguration(string Product, string SupabaseUrl, string PublishableKey);
public sealed record ConnectRequest(string DisplayName, string WabaId, string PhoneNumberId, string AccessToken,
    string AppId = "", string AppSecret = "")
{
    public override string ToString() => $"Connection {PhoneNumberId}; credentials redacted";
}
public sealed record WebhookConfiguration(string CallbackUrl, string VerifyToken);
public sealed record ConnectionView(Guid Id, string DisplayName, string WabaId, string PhoneNumberId,
    string DisplayPhoneNumber, string VerifiedName, string WebhookStatus, bool Enabled);
public sealed record ConversationView(Guid Id, Guid ConnectionId, string RemoteId, string RemoteName,
    string LastPreview, DateTimeOffset? LastReceivedAt, DateTimeOffset UpdatedAt);
public sealed record MessageView(Guid Id, long Seq, Guid ConversationId, string Direction, string Kind,
    string Content, string State, DateTimeOffset CreatedAt, string? PlatformId, string? ErrorCode);
public sealed record QueueTextRequest(Guid ConversationId, string Content, Guid ClientRequestId);
public sealed record QueueReceipt(Guid MessageId, string State);
public sealed record ConnectionProbe(string WabaId, string PhoneNumberId, string DisplayPhoneNumber,
    string VerifiedName, string AppId, string WebhookStatus);
public sealed record InboundMessage(string WabaId, string PhoneNumberId, string PlatformId,
    string RemoteId, string RemoteName, string Kind, string Content, DateTimeOffset OccurredAt);
public sealed record MessageStatus(string WabaId, string PhoneNumberId, string PlatformId,
    string State, DateTimeOffset OccurredAt);
public sealed record WebhookBatch(List<InboundMessage> Messages, List<MessageStatus> Statuses);
public sealed record SendResult(string State, string? PlatformId, string? ErrorCode);
public sealed record WebhookJob(Guid Id, JsonElement Payload);
public sealed record OutboxJob(Guid MessageId, Guid OwnerId, Guid ConnectionId, string PhoneNumberId,
    string RemoteId, string Content, string TokenCipher);

public sealed class ConnectException(string code, int status = 400) : Exception(code)
{
    public string Code { get; } = code;
    public int Status { get; } = status;
}
public static class MessagingRules
{
    public static bool IsGraphId(string? value) => value is { Length: >= 5 and <= 30 } && value.All(char.IsAsciiDigit);
    public static bool CanReply(DateTimeOffset? lastReceived, DateTimeOffset now) =>
        lastReceived is { } last && last <= now && now - last < TimeSpan.FromHours(24);
    public static void ValidateText(string content)
    {
        if (string.IsNullOrWhiteSpace(content) || content.Length > 4096) throw new ConnectException("TEXT_INVALID");
    }
}
