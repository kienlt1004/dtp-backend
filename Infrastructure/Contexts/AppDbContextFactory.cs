using Application.Contracts;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.DependencyInjection;

namespace Infrastructure.Contexts;

/// <summary>
/// Used by the EF Core tools so migrations can be created without running the API or any real configuration.
/// Commands that need a database read the connection string from the environment variable below,
/// or take it from the <c>--connection</c> option.
/// </summary>
public class AppDbContextFactory : IDesignTimeDbContextFactory<DtpDbContext>
{
    private const string ConnectionStringVariable = "Environment__ConnectionStrings__DefaultConnection";
    private const string PlaceholderConnectionString = "Server=localhost;Database=dtp_design_time;";

    public DtpDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable(ConnectionStringVariable);
        return CreateDbContext(string.IsNullOrWhiteSpace(connectionString)
            ? PlaceholderConnectionString
            : connectionString);
    }

    public static DtpDbContext CreateDbContext(string connectionString)
    {
        var options = new DbContextOptionsBuilder<DtpDbContext>()
            .UseMySQL(connectionString)
            .Options;
        var userContext = new DummyUserContextService();
        var mediator = new Mediator(new ServiceCollection().BuildServiceProvider());

        return new DtpDbContext(options, mediator, userContext, new AuditableEntityInterceptor(userContext, TimeProvider.System));
    }
}

public class DummyUserContextService : IUserContextService
{
    public string GetCurrentUserId() => "system";

    public List<string> GetCurrentUserRoles()
        => new List<string> { "Admin" };

    public bool IsAdminRole()
    {
        throw new NotImplementedException();
    }

    public bool IsOperatorRole()
    {
        throw new NotImplementedException();
    }

    public string? GetAccessToken()
    {
        throw new NotImplementedException();
    }

    public Guid? GetCompanyId()
    {
        return Guid.Empty;
    }
}