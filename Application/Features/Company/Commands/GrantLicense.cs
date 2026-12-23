using Application.Common;
using Application.Contracts.Authentication;
using Application.Contracts.Caching;
using Application.Contracts.EventBus;
using Application.Contracts.Persistence;
using Application.Messaging;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Application.Features.Company.Commands;

public record GrantLicenseCommand(Guid CompanyId,string ConfirmUrl, bool Accept = true)
    : IConfirmUrlRequest;

public class GrantLicenseCommandHandler(
    ICompanyRepository companyRepository,
    IEventBus eventBus,
    ILogger<GrantLicenseCommandHandler> logger,
    IAuthenticationService authenticationService,
    IRedisCacheService redisCache)
    : IRequestHandler<GrantLicenseCommand, ApiResponse<bool>>
{
    public async Task<ApiResponse<bool>> Handle(GrantLicenseCommand request, CancellationToken cancellationToken)
    {
        if (!request.Accept)
        {
            return ApiResponse<bool>.SuccessResult(false, "Company Lack Information To Accept License");
        }

        try
        {
            const string cacheKey = "GetAllCompanies";
            var result = await companyRepository.GrantCompanyAsync(request.CompanyId);
            var staff = result.Operator;

            await eventBus.PublishAsync(new UserCreated(
                staff.Name,
                staff.Email,
                staff.UserName,
                result.InitialPassword,
                result.Company.Name,
                await authenticationService.GenerateConfirmUrl(staff.Email, request.ConfirmUrl, false)
            ), cancellationToken);

            logger.LogInformation(
                "Published UserCreated event to queue: Name={Name}, UserName={UserName}, Email={Email}",
                staff.Name,
                staff.UserName,
                staff.Email
            );

            await redisCache.RemoveDataAsync(cacheKey);
            return ApiResponse<bool>.SuccessResult(true, "Company Already Granted License");
        }
        catch (Exception ex)
        {
            return ApiResponse<bool>.FromException(ex, logger);
        }
    }
}