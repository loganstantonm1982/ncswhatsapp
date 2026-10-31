using Microsoft.AspNetCore.SignalR;
using Ncs.Connect.Core;

namespace Ncs.Connect.Api;

public sealed class InboxWorker(Database db, MetaGraphClient meta, TokenVault vault,
    IHubContext<InboxHub> hub, ILogger<InboxWorker> log) : BackgroundService
{
    private async Task Changed(Guid owner, CancellationToken ct) => await hub.Clients.Group("u:" + owner.ToString("D")).SendAsync("changed", cancellationToken: ct);
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                Guid[] recovered = await db.ServiceRpcAsync<Guid[]>("ncs_recover_sends", new { }, stoppingToken);
                foreach (var owner in recovered) await Changed(owner, stoppingToken);
                WebhookJob[] events = await db.ServiceRpcAsync<WebhookJob[]>("ncs_claim_webhook", new { }, stoppingToken);
                foreach (var item in events)
                {
                    try
                    {
                        var batch = WebhookReader.Parse(item.Payload);
                        Guid[] owners = await db.ServiceRpcAsync<Guid[]>("ncs_apply_webhook", new { p_event_id = item.Id,
                            p_messages = batch.Messages, p_statuses = batch.Statuses }, stoppingToken);
                        foreach (var owner in owners) await Changed(owner, stoppingToken);
                    }
                    catch (ConnectException e) when (e.Code.StartsWith("WEBHOOK_", StringComparison.Ordinal))
                    { await db.ServiceRpcAsync<bool>("ncs_reject_webhook", new { p_event_id = item.Id, p_code = e.Code }, stoppingToken); }
                }
                OutboxJob[] jobs = await db.ServiceRpcAsync<OutboxJob[]>("ncs_claim_send", new { }, stoppingToken);
                foreach (var job in jobs)
                {
                    if (!await db.ServiceRpcAsync<bool>("ncs_authorize_dispatch", new { p_message_id = job.MessageId }, stoppingToken))
                    { await Changed(job.OwnerId, stoppingToken); continue; }
                    SendResult result;
                    try
                    {
                        string token = vault.Decrypt(job.ConnectionId, job.TokenCipher);
                        result = await meta.SendTextAsync(job.PhoneNumberId, job.RemoteId, job.Content, token, stoppingToken);
                    }
                    catch (System.Security.Cryptography.CryptographicException)
                    { result = new("failed", null, "SERVER_KEY_UNAVAILABLE"); }
                    await db.ServiceRpcAsync<bool>("ncs_complete_send", new { p_message_id = job.MessageId,
                        p_state = result.State, p_platform_id = result.PlatformId, p_error_code = result.ErrorCode }, stoppingToken);
                    await Changed(job.OwnerId, stoppingToken);
                }
                if (events.Length == 0 && jobs.Length == 0) await Task.Delay(1000, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception e)
            {
                // No event bodies, request URIs, customer message text, access tokens or exception messages in logs.
                log.LogWarning("Inbox worker temporarily unavailable ({ErrorType}); durable jobs are retained.", e.GetType().Name);
                await Task.Delay(3000, stoppingToken);
            }
        }
    }
}
