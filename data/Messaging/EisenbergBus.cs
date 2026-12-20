using Eisenberg.Contracts;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Eisenberg.Data.Messaging;

/// <summary>
/// One MassTransit setup for api and worker: RabbitMQ for commands, the saga and delayed messages,
/// the EF Core transactional outbox on <see cref="EisenbergDb"/>, and a Kafka rider for domain events.
/// The broker needs the rabbitmq_delayed_message_exchange plugin; see infra/rabbitmq.
/// </summary>
public static class EisenbergBus
{
    public static readonly string[] Topics =
    [
        KafkaTopics.Documents,
        KafkaTopics.Forms,
        KafkaTopics.Records,
        KafkaTopics.Interpretation
    ];

    public static IServiceCollection AddEisenbergBus(this IServiceCollection services, IConfiguration configuration,
        Action<IBusRegistrationConfigurator>? register = null,
        Action<IRiderRegistrationConfigurator>? registerRider = null,
        Action<IRiderRegistrationContext, IKafkaFactoryConfigurator>? configureKafka = null) =>
        AddEisenbergBus<EisenbergDb>(services, configuration, register, registerRider, configureKafka);

    public static IServiceCollection AddEisenbergBus<TDb>(this IServiceCollection services, IConfiguration configuration,
        Action<IBusRegistrationConfigurator>? register = null,
        Action<IRiderRegistrationConfigurator>? registerRider = null,
        Action<IRiderRegistrationContext, IKafkaFactoryConfigurator>? configureKafka = null)
        where TDb : DbContext
    {
        var url = configuration["RABBITMQ_URL"];
        if (string.IsNullOrWhiteSpace(url))
            throw new InvalidOperationException("RABBITMQ_URL is required.");
        var bootstrap = configuration["KAFKA_BOOTSTRAP"];
        if (string.IsNullOrWhiteSpace(bootstrap))
            throw new InvalidOperationException("KAFKA_BOOTSTRAP is required.");
        services.AddMassTransit(x =>
        {
            x.SetKebabCaseEndpointNameFormatter();
            // Messages published through a request's or a worker scope's IPublishEndpoint are written to
            // OutboxMessage in the same SaveChanges as the data, and a delivery service sends them on.
            x.AddEntityFrameworkOutbox<TDb>(o =>
            {
                o.UsePostgres();
                o.QueryDelay = TimeSpan.FromSeconds(1);
                o.DuplicateDetectionWindow = TimeSpan.FromDays(7);
                o.UseBusOutbox();
            });
            x.AddDelayedMessageScheduler();
            register?.Invoke(x);

            var address = new Uri(url);
            x.UsingRabbitMq((context, cfg) =>
            {
                var info = address.UserInfo.Split(':', 2);
                var virtualHost = Uri.UnescapeDataString(address.AbsolutePath.Trim('/'));
                var port = address.IsDefaultPort || address.Port <= 0
                    ? (address.Scheme == "amqps" ? 5671 : 5672)
                    : address.Port;
                cfg.Host(address.Host, (ushort)port, virtualHost.Length == 0 ? "/" : virtualHost, h =>
                {
                    if (info[0].Length > 0) h.Username(Uri.UnescapeDataString(info[0]));
                    if (info.Length > 1) h.Password(Uri.UnescapeDataString(info[1]));
                    if (address.Scheme == "amqps") h.UseSsl(s => s.Protocol = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13);
                });
                cfg.UseDelayedMessageScheduler();
                cfg.ConfigureEndpoints(context);
            });

            x.AddRider(rider =>
            {
                foreach (var topic in Topics)
                    rider.AddProducer<string, DomainEvent>(topic);
                registerRider?.Invoke(rider);
                rider.UsingKafka((context, kafka) =>
                {
                    kafka.Host(bootstrap);
                    configureKafka?.Invoke(context, kafka);
                });
            });
        });
        services.AddHostedService<KafkaOutboxDispatcher<TDb>>();
        return services;
    }
}
