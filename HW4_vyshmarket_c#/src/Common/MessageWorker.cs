using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace VyshMarket.Common;

public sealed class MessageWorker<T>(
    Database store, string broker, string outbound, string inbound, string group,
    Action<T> process, ILogger<MessageWorker<T>> logger) : BackgroundService where T : IOrderEvent
{
    private readonly string consumer = $"{Environment.MachineName}-{Guid.NewGuid():N}";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var options = ConfigurationOptions.Parse(broker);
        options.AbortOnConnectFail = false;
        using var redis = await ConnectionMultiplexer.ConnectAsync(options);
        var db = redis.GetDatabase();
        await Task.WhenAll(
            RepeatAsync(() => PublishAsync(db, stoppingToken), stoppingToken),
            RepeatAsync(() => ConsumeAsync(db, stoppingToken), stoppingToken));
    }

    private async Task RepeatAsync(Func<Task> action, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try { await action(); }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Retrying {Stream} worker after failure", inbound);
                await Task.Delay(1000, token);
            }
        }
    }

    private async Task PublishAsync(IDatabase db, CancellationToken token)
    {
        var batch = store.Pending();
        foreach (var item in batch)
        {
            token.ThrowIfCancellationRequested();
            await db.StreamAddAsync(outbound, "payload", item.Payload);
            store.MarkSent(item.Sequence);
        }
        if (batch.Count == 0) await Task.Delay(150, token);
    }

    private async Task ConsumeAsync(IDatabase db, CancellationToken token)
    {
        try { await db.StreamCreateConsumerGroupAsync(inbound, group, "0-0", createStream: true); }
        catch (RedisServerException ex) when (ex.Message.StartsWith("BUSYGROUP", StringComparison.Ordinal)) { }

        RedisValue cursor = "0-0";
        while (!token.IsCancellationRequested)
        {
            var pending = await db.StreamAutoClaimAsync(inbound, group, consumer, 5000, cursor, count: 32);
            cursor = pending.NextStartId;
            foreach (var item in pending.ClaimedEntries) await ApplyAsync(db, item);

            var fresh = await db.StreamReadGroupAsync(inbound, group, consumer, ">", count: 32);
            foreach (var item in fresh) await ApplyAsync(db, item);
            if (pending.ClaimedEntries.Length + fresh.Length == 0) await Task.Delay(150, token);
        }
    }

    private async Task ApplyAsync(IDatabase db, StreamEntry item)
    {
        var message = JsonSerializer.Deserialize<T>(item["payload"].ToString())
            ?? throw new JsonException("Missing event");
        // Подтверждаем доставку только после записи результата в базу
        process(message); 
        var tx = db.CreateTransaction();
        var ack = tx.StreamAcknowledgeAsync(inbound, group, item.Id);
        var delete = tx.StreamDeleteAsync(inbound, [item.Id]);
        if (!await tx.ExecuteAsync()) throw new InvalidOperationException("Redis transaction aborted");
        await Task.WhenAll(ack, delete);
    }
}
