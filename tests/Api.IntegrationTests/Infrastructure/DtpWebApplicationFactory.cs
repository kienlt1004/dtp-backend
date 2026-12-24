using System.Collections.Concurrent;
using Api.Extensions;
using Application.Contracts.Cloudinary;
using Application.Contracts.EventBus;
using Application.Contracts.Firebase;
using Application.Contracts.Payments;
using Hangfire.Logging;
using Infrastructure.Contexts;
using Infrastructure.Repositories.MessageBroker;
using MassTransit;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Net.payOS;

namespace Api.IntegrationTests.Infrastructure;

public class DtpWebApplicationFactory(
    IReadOnlyDictionary<string, string> settings,
    Action<IServiceCollection>? configureServices = null) : WebApplicationFactory<Program>
{
    public RecordingFcmService Fcm { get; } = new();
    public RecordingCloudinaryService Cloudinary { get; } = new();
    public RecordingPaymentGateway Payments { get; } = new();
    public RecordingMessagePublisher Broker { get; } = new();
    public TestClock Clock { get; } = new();
    public QueryRecorder Queries { get; } = new();

    /// <summary>Everything that was handed to the outbox. What really was sent is in <see cref="Broker"/>.</summary>
    public ConcurrentQueue<object> PublishedMessages { get; } = new();

    /// <summary>
    /// Hangfire keeps the logger factory of the last started host in a static field. Without this, the shared host would
    /// log to a disposed factory, and fail, after a test stopped a host of its own.
    /// </summary>
    public override ValueTask DisposeAsync()
    {
        LogProvider.SetCurrentLogProvider(null);
        return base.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(ConfigurationExtensions.TestingEnvironment);

        // UseSetting reaches Program as command line arguments, the source with the highest precedence.
        // ConfigureAppConfiguration would be too late: Program reads its settings before the host is built.
        foreach (var (key, value) in settings) builder.UseSetting(key, value);

        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<TimeProvider>(Clock);
            services.ConfigureDbContext<DtpDbContext>(options => options.AddInterceptors(Queries));
            services.RemoveAll<IFcmService>();
            services.AddSingleton<IFcmService>(Fcm);
            services.RemoveAll<ICloudinaryService>();
            services.AddSingleton<ICloudinaryService>(Cloudinary);
            services.RemoveAll<IPaymentGateway>();
            services.AddSingleton<IPaymentGateway>(sp =>
            {
                Payments.PayOs = sp.GetRequiredService<PayOS>();
                return Payments;
            });
            services.RemoveAll<IEventBus>();
            services.AddTransient<IEventBus>(sp =>
                new RecordingEventBus(ActivatorUtilities.CreateInstance<EventBus>(sp), PublishedMessages));
            services.RemoveAll<IMessagePublisher>();
            services.AddSingleton<IMessagePublisher>(sp =>
            {
                Broker.Inner = new RabbitMqPublisher(sp.GetRequiredService<IBus>());
                return Broker;
            });
            configureServices?.Invoke(services);
        });
    }
}
