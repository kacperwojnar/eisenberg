using Eisenberg.Contracts;
using Eisenberg.Data.Messaging;
using Eisenberg.Host;
using MassTransit;

var builder = ServiceHost.Create<Eisenberg.Data.NotifyDb>(
    args,
    "The notify service",
    "NOTIFY_DATABASE_URL",
    rider => rider.AddConsumer<LiveEventConsumer>(),
    (context, kafka) =>
    {
        foreach (var topic in EisenbergBus.Topics)
            kafka.TopicEndpoint<string, DomainEvent>(topic, "eisenberg-live", endpoint =>
                endpoint.ConfigureConsumer<LiveEventConsumer>(context));
    },
    "IDENTITY_URL");
var app = builder.Build();
await ServiceHost.UsePipelineAsync<Eisenberg.Data.NotifyDb>(app, seed: false, directory: false);
app.MapNotifications();
await ServiceHost.RunAsync(app);
