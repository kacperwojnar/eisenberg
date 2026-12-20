using Eisenberg.Data;
using Eisenberg.Data.Messaging;
using Eisenberg.Worker.Documents;
using Eisenberg.Worker.Instances;
using Eisenberg.Worker.Interpretation;
using Eisenberg.Worker.Notifications;
using Eisenberg.Worker.Process;
using MassTransit;

namespace Eisenberg.Worker;

/// <summary>Every consumer and the reinterpretation saga the worker hosts, and how their endpoints behave.</summary>
static class WorkerMessaging
{
    public const string FileUploadedQueue = "file-uploaded";
    public const string FileDeletedQueue = "file-deleted";
    public const string FormArchivedQueue = "form-archived";
    public const string InterpretationQueue = "form-interpretation-requested";
    public const string RebuildQueue = "organization-records-rebuild-requested";
    public const string ReinterpretationQueue = "form-reinterpretation";

    // These two save progress as they go and can run for minutes, so they are not wrapped in one
    // outbox transaction. Both are safe to receive twice on their own: a file is read again, and a
    // run is claimed only while it is still queued.
    private static readonly HashSet<string> Direct = [FileUploadedQueue, InterpretationQueue];

    public static IServiceCollection AddWorkerMessaging(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<InterpretationRunner>();
        services.AddHostedService(provider => provider.GetRequiredService<InterpretationRunner>());
        services.AddSingleton(Timeouts(configuration));

        services.AddEisenbergBus(configuration, x =>
        {
            x.AddConfigureEndpointsCallback((context, name, endpoint) =>
            {
                // Order matters: redelivery wraps retry, which wraps the outbox.
                if (name == RebuildQueue)
                    endpoint.UseDelayedRedelivery(r => r.Intervals(TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(8)));
                endpoint.UseMessageRetry(r => r.Intervals(TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5)));
                if (!Direct.Contains(name))
                    endpoint.UseEntityFrameworkOutbox<EisenbergDb>(context);
            });

            // A few files are read at once; Content Understanding is slow but should not be flooded.
            x.AddConsumer<FileUploadedConsumer>().Endpoint(e =>
            {
                e.Name = FileUploadedQueue;
                e.ConcurrentMessageLimit = 4;
            });
            x.AddConsumer<FileDeletedConsumer>().Endpoint(e => e.Name = FileDeletedQueue);
            x.AddConsumer<FormArchivedConsumer>().Endpoint(e => e.Name = FormArchivedQueue);
            x.AddConsumer<InterpretationConsumer>().Endpoint(e =>
            {
                e.Name = InterpretationQueue;
                e.ConcurrentMessageLimit = 1;
            });
            // Every record build goes through this queue, one at a time, so two builds never replace the
            // same organization's records side by side. Run one worker replica (see infra/k8s).
            x.AddConsumer<RecordsRebuildConsumer>().Endpoint(e =>
            {
                e.Name = RebuildQueue;
                e.ConcurrentMessageLimit = 1;
            });
            x.AddConsumer<RecordsRebuildFaultConsumer>();

            // One fact, several listeners: each consumer below gets its own queue bound to the event.
            x.AddConsumer<RecordsChangeFeed>();
            x.AddConsumer<RecordsAudit>();
            x.AddConsumer<SignInDeadlineScheduler>();
            x.AddConsumer<LiveViewCloser>();
            x.AddConsumer<SignInDeadlineNotifier>();
            x.AddConsumer<AdminNoticeConsumer>();

            x.AddConsumer<ProposeMigrationConsumer>();
            x.AddConsumer<ApplyReinterpretationConsumer>();
            x.AddConsumer<UnfreezeFormFillConsumer>();
            x.AddSagaStateMachine<ReinterpretationStateMachine, ReinterpretationState>()
                .EntityFrameworkRepository(r =>
                {
                    r.ConcurrencyMode = ConcurrencyMode.Pessimistic;
                    r.ExistingDbContext<EisenbergDb>();
                    r.UsePostgres();
                })
                .Endpoint(e => e.Name = ReinterpretationQueue);
        });
        return services;
    }

    private static ReinterpretationTimeouts Timeouts(IConfiguration configuration)
    {
        var defaults = ReinterpretationTimeouts.Default;
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        var interpretation = double.TryParse(configuration["REINTERPRETATION_RUN_HOURS"], culture, out var hours) && hours > 0 ? TimeSpan.FromHours(hours) : defaults.Interpretation;
        var review = double.TryParse(configuration["REINTERPRETATION_REVIEW_HOURS"], culture, out var reviewHours) && reviewHours > 0 ? TimeSpan.FromHours(reviewHours) : defaults.Review;
        return new ReinterpretationTimeouts(interpretation, review);
    }
}
