using Api;
using Api.Extensions;
using Api.Filters;
using Api.Middlewares;
using Application;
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
builder.Services.AddControllers()
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new VietnamTimeJsonConverter()));

builder.Services.AddInfrastructureService(configuration)
    .AddApplicationServices(configuration)
    .AddEndpointServices(configuration)
    .AddDependencyHealthChecks(configuration)
    .AddConfiguredCors(configuration, builder.Environment)
    .AddSingleton(configuration.CreateConfirmUrlPolicy(builder.Environment));
builder.Services.AddRouting(options => options.LowercaseUrls = true);

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var seedAccountInitializer = scope.ServiceProvider.GetRequiredService<SeedAccountInitializer>();
    await seedAccountInitializer.SecureLegacyAccountsAsync();
}

app.WarnWhenCorsIsClosed();
app.WarnWhenConfirmUrlsAreRejected();

var recurringJobs = app.Services.GetRequiredService<IRecurringJobManager>();
recurringJobs.RemoveIfExists("HardDeleteJob"); // see HangfireJobService
recurringJobs.AddOrUpdate<IOrderJobService>(
    nameof(IOrderJobService.MarkToursAsCompleted),
    service => service.MarkToursAsCompleted(),
    // 02:00 in Vietnam. In UTC, because the name of the time zone is not known to every server
    "0 19 * * *");

// app.ApplyMigrations();
app.UseTrustedForwardedHeaders(); // first, so that everything after it sees the address of the client
app.UseMiddleware<RequestLoggingMiddleware>();
app.UseMiddleware<ErrorHandlingMiddleware>();
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
    app.UseODataRouteDebug();
}
app.UseCors(CorsExtensions.PolicyName);
// Probes call the container directly over HTTP
app.UseWhen(context => !context.Request.Path.StartsWithSegments(HealthCheckExtensions.PathPrefix),
    branch => branch.UseHttpsRedirection());
app.UseRateLimiter();
app.UseAuthentication();
app.UseMiddleware<JwtBlacklistMiddleware>();
app.UseAuthorization();
app.UseHangfireDashboard("/hangfire", new DashboardOptions
{
    Authorization = [new AdminDashboardAuthorizationFilter()]
});
app.UseOutputCache(); // after authentication, because only visitors who are not logged in get cached answers
app.UseMiddleware<TransactionMiddleware>();
app.MapControllers();
app.MapHealthEndpoints();

app.Run();

public partial class Program;
