using System.Reflection;
using System.Security.Authentication;
using Application.Common;
using Application.Features.Payment;
using Application.Features.Wallet;
using FluentValidation;
using MassTransit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RabbitMQ.Client;

namespace Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplicationServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssembly(Assembly.GetExecutingAssembly());
            // In this order: a caller without permission learns nothing about the validation
            cfg.AddOpenBehavior(typeof(ConfirmUrlBehavior<,>));
            cfg.AddOpenBehavior(typeof(PermissionBehavior<,>));
            cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
        });
        services.AddValidatorsFromAssembly(Assembly.GetExecutingAssembly());
        
        services.AddScoped<WalletLedger>();
        services.AddScoped<BookingCancellation>();
        services.AddScoped<WalletPayment>();
        services.AddOptions<DepositSettings>()
            .Bind(configuration.GetSection(DepositSettings.SectionKey))
            .Validate(x => x.IsValid(), $"{DepositSettings.SectionKey} has a limit that makes no sense")
            .ValidateOnStart();

        var mqConnection = configuration.GetSection("Environment:RabbitMQ");
        var mqHost = mqConnection["Host"] ?? string.Empty;
        var mqUseSsl = mqConnection.GetValue<bool?>("UseSsl") ?? false;
        var mqPort = mqConnection.GetValue<ushort?>("Port") ?? (ushort)(mqUseSsl ? 5671 : 5672);
        var mqVirtualHost = ValueOrDefault(mqConnection["VirtualHost"], "/");
        var mqUsername = ValueOrDefault(mqConnection["Username"], "guest");
        var mqPassword = ValueOrDefault(mqConnection["Password"], "guest");

        // Only for the health check, messages are sent by MassTransit
        services.AddSingleton(new ConnectionFactory
        {
            HostName = mqHost,
            Port = mqPort,
            VirtualHost = mqVirtualHost,
            UserName = mqUsername,
            Password = mqPassword,
            AutomaticRecoveryEnabled = false,
            Ssl = new SslOption(mqHost, enabled: mqUseSsl) { Version = SslProtocols.Tls12 }
        });
        services.AddMassTransit(config =>
        {
            config.SetKebabCaseEndpointNameFormatter();
            config.ConfigureHealthCheckOptions(options =>
            {
                // No endpoint uses this tag, and an empty list would mean the default tags. The check stays healthy for minutes after the broker stopped answering, so
                // the API has a check of its own
                options.Tags.Clear();
                options.Tags.Add("masstransit");
            });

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
