using Domain.Constants;
using Hangfire.Dashboard;

namespace Api.Filters;

public class AdminDashboardAuthorizationFilter : IDashboardAuthorizationFilter
{
    public bool Authorize(DashboardContext context) =>
        context.GetHttpContext().User.IsInRole(ApplicationRole.ADMIN);
}
