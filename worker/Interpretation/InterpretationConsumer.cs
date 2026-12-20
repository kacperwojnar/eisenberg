using System.Threading.Channels;
using Eisenberg.Contracts;
using Eisenberg.Data;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace Eisenberg.Worker.Interpretation;

/// <summary>
/// Claims a queued run and hands it to <see cref="InterpretationRunner"/>. A run can take an hour or
/// more, longer than RabbitMQ lets a delivery stay unacknowledged, so the message is acknowledged
/// once the claim is saved, as before. The claim (queued → running) makes a repeated delivery harmless.
/// </summary>
sealed class InterpretationConsumer(EisenbergDb db, InterpretationRunner runner) : IConsumer<InterpretationRequested>
{
    public async Task Consume(ConsumeContext<InterpretationRequested> context)
    {
        var run = await db.InterpretationRuns.SingleOrDefaultAsync(r => r.Id == context.Message.RunId, context.CancellationToken);
        if (run is null || run.Status != RunStatus.Queued)
            return;
        run.Status = RunStatus.Running;
        run.StatusText = runner.IsBusy ? "Claimed by the worker. Waiting for the run before it to finish." : "Claimed by the worker.";
        await db.SaveChangesAsync(context.CancellationToken);
        await runner.EnqueueAsync(run.Id, context.CancellationToken);
    }
}

/// <summary>
/// Runs interpretations one at a time, outside the message handler. On start it re-queues a run that
/// a stopped worker left half done when that run already saved its actions, so the next pass can
/// repeat them. A run with no saved actions is failed, and a waiting process can compensate.
/// Runs still marked queued are published again.
/// </summary>
sealed class InterpretationRunner(IServiceProvider services, Interpreter interpreter, ILogger<InterpretationRunner> logger) : BackgroundService
{
    private readonly Channel<Guid> _runs = Channel.CreateUnbounded<Guid>();
    private volatile bool _busy;

    public bool IsBusy => _busy;

    public ValueTask EnqueueAsync(Guid runId, CancellationToken cancellationToken) => _runs.Writer.WriteAsync(runId, cancellationToken);

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await RecoverAsync(cancellationToken);
        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var runId in _runs.Reader.ReadAllAsync(stoppingToken))
        {
            _busy = true;
            try
            {
                await interpreter.RunAsync(runId, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Interpretation {RunId} failed outside the run", runId);
            }
            finally
            {
                _busy = false;
            }
        }
    }

    private async Task RecoverAsync(CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<EisenbergDb>();
        var bus = scope.ServiceProvider.GetRequiredService<IPublishEndpoint>();
        var interrupted = await db.InterpretationRuns
            .Where(r => r.Status == RunStatus.Running || r.Status == RunStatus.WaitingForSignIn ||
                        r.Status == RunStatus.BuildingModel || r.Status == RunStatus.Checking)
            .ToListAsync(cancellationToken);
        var interruptedForms = interrupted.Select(r => r.FormId).Distinct().ToArray();
        var holders = await db.Forms.Where(f => interruptedForms.Contains(f.Id)).ToDictionaryAsync(f => f.Id, f => f.FillFrozenByProcessId, cancellationToken);
        var resumed = 0;
        foreach (var run in interrupted)
        {
            var saved = await db.RunArtifacts.AnyAsync(artifact => artifact.RunId == run.Id && artifact.Kind == "actions", cancellationToken);
            if (saved)
            {
                run.Status = RunStatus.Queued;
                run.StatusText = "The worker stopped during the run. The saved actions will be repeated.";
                run.FinishedAt = null;
                run.LiveViewUrl = null;
                resumed++;
                continue;
            }
            run.Status = RunStatus.Failed;
            run.StatusText = "The worker stopped during the run.";
            run.FinishedAt = DateTimeOffset.UtcNow;
            await bus.Publish(new InterpretationFinished(run.Id, run.FormId, false, null, run.StatusText, holders.GetValueOrDefault(run.FormId)), cancellationToken);
        }
        var queued = await db.InterpretationRuns.Where(r => r.Status == RunStatus.Queued).Select(r => r.Id).ToListAsync(cancellationToken);
        foreach (var id in queued)
            await bus.Publish(new InterpretationRequested(id), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        if (interrupted.Count > 0 || queued.Count > 0)
            logger.LogInformation("Resumed {Resumed} interrupted runs, failed {Failed} with no saved actions, and re-queued {Queued} queued runs.", resumed, interrupted.Count - resumed, queued.Count);
    }
}
