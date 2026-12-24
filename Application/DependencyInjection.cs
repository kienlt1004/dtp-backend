using System.Reflection;
using System.Security.Authentication;
using Application.Common;
using Application.Features.Payment;
using Application.Features.Wallet;
using MassTransit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplicationServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssembly(Assembly.GetExecutingAssembly());
            cfg.AddOpenBehavior(typeof(ConfirmUrlBehavior<,>));
        });
        
        services.AddScoped<WalletLedger>();
        services.AddScoped<BookingCancellation>();

        var mqConnection = configuration.GetSection("Environment:RabbitMQ");
        var mqHost = mqConnection["Host"] ?? string.Empty;
        var mqUseSsl = mqConnection.GetValue<bool?>("UseSsl") ?? false;
        var mqPort = mqConnection.GetValue<ushort?>("Port") ?? (ushort)(mqUseSsl ? 5671 : 5672);
        var mqVirtualHost = ValueOrDefault(mqConnection["VirtualHost"], "/");
        var mqUsername = ValueOrDefault(mqConnection["Username"], "guest");
        var mqPassword = ValueOrDefault(mqConnection["Password"], "guest");

        services.AddMassTransit(config =>
        {
            config.SetKebabCaseEndpointNameFormatter();

            config.UsingRabbitMq((ctx, cfg) =>
            {
                cfg.Host(mqHost, mqPort, mqVirtualHost, h =>
                {
                    h.Username(mqUsername);
                    h.Password(mqPassword);

                    if (mqUseSsl)
                    {
                        h.UseSsl(ssl =>
                        {
                            ssl.ServerName = mqHost;
                            ssl.Protocol = SslProtocols.Tls12;
                        });
                    }
                });

                cfg.ConfigureEndpoints(ctx);
            });
        });
        
        return services;
    }

    private static string ValueOrDefault(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value;
}
