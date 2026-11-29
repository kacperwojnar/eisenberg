using System.Text;
using Eisenberg.Data;
using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Eisenberg.Worker.Instances;

/// <summary>
/// Rebuilds one organization's records against one published model. The request id is the
/// idempotency key: the rebuilt records and the <see cref="RecordRebuild"/> row are saved together,
/// so a request delivered twice is rebuilt once, and two deliveries racing each other cannot both
/// commit. A failed rebuild is scheduled again through the outbox, up to
/// <see cref="Outbox.MaxRebuildAttempts"/> attempts.
/// </summary>
sealed class RecordsRebuildConsumer(IServiceProvider services, IConfiguration configuration, InstanceBuilder instances, ILogger<RecordsRebuildConsumer> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var url = configuration["RABBITMQ_URL"]
            ?? throw new InvalidOperationException("RABBITMQ_URL is required.");
        var factory = new ConnectionFactory { Uri = new Uri(url), DispatchConsumersAsync = true };
        var connection = factory.CreateConnection();
        var channel = connection.CreateModel();
        channel.QueueDeclare(Outbox.RecordsRebuildQueue, durable: true, exclusive: false, autoDelete: false);
        channel.BasicQos(0, 1, false);
        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.Received += async (_, delivery) =>
        {
            RecordsRebuildRequest request;
            try
            {
                request = Outbox.ParseRecordsRebuild(Encoding.UTF8.GetString(delivery.Body.Span));
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "{Queue} carried a message that is not a rebuild request", Outbox.RecordsRebuildQueue);
                channel.BasicAck(delivery.DeliveryTag, false);
                return;
            }

            try
            {
                await HandleAsync(request, stoppingToken);
                channel.BasicAck(delivery.DeliveryTag, false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                channel.BasicNack(delivery.DeliveryTag, false, true);
            }
            catch (Exception ex)
            {
                // Recording the failure itself failed, most likely because the database is away.
                // Put the message back after a pause so it is not lost and does not spin.
                logger.LogError(ex, "Rebuild {RequestId} could not be recorded", request.RequestId);
                try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); } catch (OperationCanceledException) { }
                channel.BasicNack(delivery.DeliveryTag, false, true);
            }
        };
        channel.BasicConsume(Outbox.RecordsRebuildQueue, autoAck: false, consumer);
        stoppingToken.Register(() =>
        {
            channel.Dispose();
            connection.Dispose();
        });
        return Task.Delay(Timeout.Infinite, stoppingToken);
    }

    private async Task HandleAsync(RecordsRebuildRequest request, CancellationToken cancellationToken)
    {
        string? error;
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EisenbergDb>();
            var earlier = await db.RecordRebuilds.SingleOrDefaultAsync(r => r.RequestId == request.RequestId, cancellationToken);
            if (Outbox.AlreadyFinished(earlier))
            {
                logger.LogInformation("Rebuild {RequestId} already finished", request.RequestId);
                return;
            }

            var publishedModelId = await db.Forms.Where(f => f.Id == request.FormId).Select(f => f.PublishedModelId).SingleOrDefaultAsync(cancellationToken);
            var receives = await db.FormPublications.AnyAsync(p => p.FormId == request.FormId && p.OrganizationId == request.OrganizationId, cancellationToken);
            var stale = Outbox.IsStale(request, publishedModelId, receives);

            try
            {
                if (!stale)
                    await instances.StageRebuildAsync(db, request.OrganizationId, request.ModelId, cancellationToken);
                Record(db, earlier, request, stale ? RebuildStatus.Skipped : RebuildStatus.Done, null);
                await db.SaveChangesAsync(cancellationToken);
                logger.LogInformation("Rebuild {RequestId} for organization {OrganizationId} {Status}", request.RequestId, request.OrganizationId, stale ? "skipped as stale" : "done");
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // A unique-key or version conflict means another delivery of this request committed first.
                if (ex is DbUpdateException && await FinishedElsewhereAsync(request.RequestId, cancellationToken))
                {
                    logger.LogInformation("Rebuild {RequestId} was finished by another delivery", request.RequestId);
                    return;
                }
                logger.LogError(ex, "Rebuild {RequestId} for organization {OrganizationId} failed", request.RequestId, request.OrganizationId);
                error = ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;
            }
        }

        // The failed attempt's staged changes are thrown away with its scope. Record the failure,
        // and schedule the next attempt in the same save.
        await using var retryScope = services.CreateAsyncScope();
        var retryDb = retryScope.ServiceProvider.GetRequiredService<EisenbergDb>();
        var row = await retryDb.RecordRebuilds.SingleOrDefaultAsync(r => r.RequestId == request.RequestId, cancellationToken);
        if (Outbox.AlreadyFinished(row))
            return;
        var attempts = Record(retryDb, row, request, RebuildStatus.Failed, error);
        if (attempts < Outbox.MaxRebuildAttempts)
        {
            var now = DateTimeOffset.UtcNow;
            retryDb.Outbox.Add(Outbox.RecordsRebuild(request, now, now + Outbox.RebuildRetryDelay(attempts)));
        }
        else
        {
            logger.LogError("Rebuild {RequestId} for organization {OrganizationId} gave up after {Attempts} attempts", request.RequestId, request.OrganizationId, attempts);
        }
        await retryDb.SaveChangesAsync(cancellationToken);
    }

    private static int Record(EisenbergDb db, RecordRebuild? row, RecordsRebuildRequest request, string status, string? error)
    {
        if (row is null)
        {
            row = new RecordRebuild
            {
                RequestId = request.RequestId,
                OrganizationId = request.OrganizationId,
                FormId = request.FormId,
                ModelId = request.ModelId
            };
            db.RecordRebuilds.Add(row);
        }
        row.Status = status;
        row.Attempts++;
        row.Error = error;
        row.UpdatedAt = DateTimeOffset.UtcNow;
        row.Version = Guid.NewGuid();
        return row.Attempts;
    }

    private async Task<bool> FinishedElsewhereAsync(Guid requestId, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<EisenbergDb>();
        var row = await db.RecordRebuilds.AsNoTracking().SingleOrDefaultAsync(r => r.RequestId == requestId, cancellationToken);
        return Outbox.AlreadyFinished(row);
    }
}
