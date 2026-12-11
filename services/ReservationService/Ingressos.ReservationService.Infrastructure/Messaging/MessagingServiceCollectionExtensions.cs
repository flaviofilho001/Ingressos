using Ingressos.ReservationService.Infrastructure.Persistence;
using MassTransit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Ingressos.ReservationService.Infrastructure.Messaging;

public static class MessagingServiceCollectionExtensions
{
    public static IServiceCollection AddReservationMessaging(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddMassTransit(x =>
        {
            x.SetKebabCaseEndpointNameFormatter();

            x.AddConsumer<ReleaseSeatConsumer>();
            x.AddConsumer<ConfirmSeatReservationConsumer>();

            x.AddEntityFrameworkOutbox<ReservationDbContext>(o =>
            {
                o.UsePostgres();
                o.UseBusOutbox();
                o.QueryDelay = TimeSpan.FromMilliseconds(200);
                o.QueryMessageLimit = 500;
                o.DuplicateDetectionWindow = TimeSpan.FromMinutes(10);
            });

            x.AddConfigureEndpointsCallback((context, _, cfg) =>
            {
                cfg.UseEntityFrameworkOutbox<ReservationDbContext>(context);
                cfg.UseMessageRetry(r => r.Exponential(
                    retryLimit: 5,
                    minInterval: TimeSpan.FromMilliseconds(100),
                    maxInterval: TimeSpan.FromSeconds(5),
                    intervalDelta: TimeSpan.FromMilliseconds(250)));
            });

            var useInMemory = string.Equals(
                configuration["Messaging:UseInMemory"],
                "true",
                StringComparison.OrdinalIgnoreCase);
            if (useInMemory)
            {
                x.UsingInMemory((context, cfg) => cfg.ConfigureEndpoints(context));
                return;
            }

            x.UsingRabbitMq((context, cfg) =>
            {
                var rabbitUrl = configuration["RABBITMQ_URL"] ?? configuration["RabbitMQ:Url"];
                if (!string.IsNullOrWhiteSpace(rabbitUrl))
                {
                    cfg.Host(new Uri(rabbitUrl));
                }
                else
                {
                    var host = configuration["RabbitMQ:Host"] ?? "localhost";
                    var vhost = configuration["RabbitMQ:VirtualHost"] ?? "/";
                    var user = configuration["RabbitMQ:User"] ?? "guest";
                    var pass = configuration["RabbitMQ:Password"] ?? "guest";

                    cfg.Host(host, vhost, h =>
                    {
                        h.Username(user);
                        h.Password(pass);
                    });
                }

                cfg.ConfigureEndpoints(context);
            });
        });

        return services;
    }
}
