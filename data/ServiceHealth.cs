using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;

namespace Eisenberg.Data;

/// <summary>Health of the dependencies a process cannot work without. A failed check answers 503.</summary>
public static class ServiceHealth
{
    public static async Task<(bool Ok, string Detail)> CheckAsync(DbContext db, string? kafkaBootstrap, CancellationToken cancellationToken)
    {
        if (!await db.Database.CanConnectAsync(cancellationToken))
            return (false, "database unavailable");
        if (!await KafkaReachableAsync(kafkaBootstrap, cancellationToken))
            return (false, "kafka unavailable");
        var waiting = await db.Set<KafkaOutboxMessage>().CountAsync(row => row.PublishedAt == null, cancellationToken);
        if (waiting > 500)
            return (false, "kafka outbox is behind");
        return (true, waiting == 0 ? "ok" : $"ok, {waiting} event(s) waiting for Kafka");
    }

    public static async Task<bool> KafkaReachableAsync(string? bootstrap, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(bootstrap)) return false;
        var first = bootstrap.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[0];
        var host = first;
        var port = 9092;
        var colon = first.LastIndexOf(':');
        if (colon > 0 && int.TryParse(first[(colon + 1)..], out var parsed))
        {
            host = first[..colon];
            port = parsed;
        }
        try
        {
            using var client = new TcpClient();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            await client.ConnectAsync(host, port, timeout.Token);
            return client.Connected;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or ArgumentException)
        {
            return false;
        }
    }
}
