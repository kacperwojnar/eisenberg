using Eisenberg.Contracts;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Eisenberg.Data.Messaging;

/// <summary>
/// Sends Kafka outbox rows after they commit. A crash between the save and the send leaves the row
/// unpublished, and the next pass sends it. Consumers ignore an event id they have already handled.
/// </summary>
sealed class KafkaOutboxDispatcher<TDb>(IServiceProvider services, ILogger<KafkaOutboxDispatcher<TDb>> logger) : BackgroundService
    where TDb : DbContext
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await DispatchAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Sending the Kafka outbox failed");
            }
            await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
        }
    }

    private async Task DispatchAsync(CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TDb>();
        var producers = scope.ServiceProvider.GetRequiredService<ITopicProducerProvider>();
        var pending = await db.Set<KafkaOutboxMessage>()
            .Where(row => row.PublishedAt == null)
            .OrderBy(row => row.CreatedAt)
            .Take(50)
            .ToListAsync(cancellationToken);
        foreach (var row in pending)
        {
            var producer = producers.GetProducer<string, DomainEvent>(new Uri($"topic:{row.Topic}"));
            await producer.Produce(row.Key, KafkaOutbox.ToEvent(row), cancellationToken);
            row.PublishedAt = DateTimeOffset.UtcNow;
        }
        if (pending.Count > 0)
            await db.SaveChangesAsync(cancellationToken);
    }
}
