using Eisenberg.Data;
using Microsoft.EntityFrameworkCore;

/// <summary>Lets a request wake the dispatcher right after it commits outbox rows.</summary>
sealed class OutboxSignal
{
    private readonly SemaphoreSlim _signal = new(0, 1);

    public void Wake()
    {
        if (_signal.CurrentCount == 0)
        {
            try { _signal.Release(); }
            catch (SemaphoreFullException) { }
        }
    }

    public Task WaitAsync(TimeSpan timeout, CancellationToken cancellationToken) => _signal.WaitAsync(timeout, cancellationToken);
}

/// <summary>
/// Sends outbox rows to RabbitMQ until the broker confirms each one. A row is marked sent only after
/// the confirm, so a crash in between sends it again; the worker ignores a request it already finished.
/// Rows are claimed with SKIP LOCKED, so more than one API instance can run this.
/// </summary>
sealed class OutboxDispatcher(IServiceProvider services, QueuePublisher publisher, OutboxSignal signal, ILogger<OutboxDispatcher> logger) : BackgroundService
{
    private const int BatchSize = 50;
    private static readonly TimeSpan Idle = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!publisher.IsConnected)
        {
            logger.LogWarning("RABBITMQ_URL is not set. Outbox messages stay in the database until it is.");
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            var sent = 0;
            try
            {
                sent = await DispatchBatchAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Outbox dispatch failed");
            }

            // A full batch means more may be waiting, so go again at once.
            if (sent < BatchSize)
            {
                try { await signal.WaitAsync(Idle, stoppingToken); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    private async Task<int> DispatchBatchAsync(CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<EisenbergDb>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var due = await db.Outbox
            .FromSql($"""
                SELECT * FROM "OutboxMessages"
                WHERE "SentAt" IS NULL AND "NextAttemptAt" <= {now}
                ORDER BY "CreatedAt"
                LIMIT {BatchSize}
                FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(cancellationToken);
        if (due.Count == 0)
            return 0;

        var sent = 0;
        foreach (var message in due)
        {
            try
            {
                publisher.PublishConfirmed(message.Queue, message.Id, message.PayloadJson);
                message.SentAt = DateTimeOffset.UtcNow;
                message.LastError = null;
                sent++;
            }
            catch (Exception ex)
            {
                message.Attempts++;
                message.LastError = ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;
                message.NextAttemptAt = DateTimeOffset.UtcNow + Outbox.SendDelay(message.Attempts);
                logger.LogWarning(ex, "Outbox message {MessageId} was not sent (attempt {Attempts})", message.Id, message.Attempts);
            }
        }
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return sent == due.Count ? due.Count : 0;
    }
}
