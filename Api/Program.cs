using Api;
using Api.Extensions;
using Api.Filters;
using Api.Middlewares;
using Application;
using Application.Contracts.Caching;
using Application.Contracts.Job;
using Hangfire;
using Infrastructure;
using Infrastructure.Common.Extensions;
using Infrastructure.Services;
using Microsoft.AspNetCore.OData;

var builder = WebApplication.CreateBuilder(args);

builder.AddLocalConfiguration(args);
builder.Configuration.ValidateRequiredConfiguration();

var configuration = builder.Configuration;
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddControllers();

builder.Services.AddInfrastructureService(configuration)
    .AddApplicationServices(configuration)
    .AddEndpointServices(configuration)
    .AddConfiguredCors(configuration, builder.Environment)
    .AddSingleton(configuration.CreateConfirmUrlPolicy(builder.Environment));
builder.Services.AddRouting(options => options.LowercaseUrls = true);

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var seedAccountInitializer = scope.ServiceProvider.GetRequiredService<SeedAccountInitializer>();
    await seedAccountInitializer.SecureLegacyAccountsAsync();

    var settingService = scope.ServiceProvider.GetRequiredService<ISystemSettingService>();
    await settingService.LoadAllSettingsToCacheAsync();
}

app.WarnWhenCorsIsClosed();
app.WarnWhenConfirmUrlsAreRejected();

var recurringJobs = app.Services.GetRequiredService<IRecurringJobManager>();
recurringJobs.AddOrUpdate<IHangfireJobService>("HardDeleteJob",
    job => job.HardDeleteExpiredEntities(), Cron.Monthly);
recurringJobs.AddOrUpdate<IOrderJobService>(
    nameof(IOrderJobService.MarkToursAsCompleted),
    service => service.MarkToursAsCompleted(),
    "0 2 * * *");

// app.ApplyMigrations();
app.UseTrustedForwardedHeaders(); // first, so that everything after it sees the address of the client
app.UseMiddleware<ErrorHandlingMiddleware>();
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
    app.UseODataRouteDebug();
}
app.UseCors(CorsExtensions.PolicyName);
app.UseHttpsRedirection();
app.UseRateLimiter();
app.UseAuthentication();
app.UseMiddleware<JwtBlacklistMiddleware>();
app.UseAuthorization();
app.UseHangfireDashboard("/hangfire", new DashboardOptions
{
    Authorization = [new AdminDashboardAuthorizationFilter()]
});
// app.UseOutputCache();
app.UseMiddleware<TransactionMiddleware>();
app.MapControllers();

app.Run();

public partial class Program;
