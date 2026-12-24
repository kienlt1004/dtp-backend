using Application.Contracts;
using Application.Contracts.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Application.Common;

public static class CompanyAccess
{
    public const string ForbiddenMessage = "You do not have permission to perform this action";

    /// <summary>True for an admin, or when the caller belongs to the company.</summary>
    public static bool CanAccessCompany(this IUserContextService user, Guid? companyId) =>
        user.IsAdminRole() || (companyId.HasValue && user.GetCompanyId() == companyId);

    /// <summary>Returns null when the caller may change the tour, otherwise the 404 or 403 to send back.</summary>
    public static async Task<ApiResponse<T>?> DenyTourAccessAsync<T>(this IDtpDbContext context,
        IUserContextService user, Guid tourId, CancellationToken cancellationToken)
    {
        var tour = await context.Tours
            .AsNoTracking()
            .Where(x => x.Id == tourId)
            .Select(x => new { x.CompanyId })
            .FirstOrDefaultAsync(cancellationToken);

        if (tour is null) return ApiResponse<T>.Failure("Tour not found", 404);

        return user.CanAccessCompany(tour.CompanyId) ? null : ApiResponse<T>.Failure(ForbiddenMessage, 403);
    }
}
