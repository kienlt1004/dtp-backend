using Application.Contracts;
using Application.Contracts.Persistence;
using Domain.Entities;
using Domain.Enum;
using Functional.Option;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Wallet.Queries;

public record DepositResponse
{
    public long OrderCode { get; init; }

    /// <summary>What the user asked for.</summary>
    public decimal Amount { get; init; }

    /// <summary>What arrived and was added to the balance.</summary>
    public decimal ReceivedAmount { get; init; }

    public DepositStatus Status { get; init; }

    /// <summary>Only while the deposit can still be paid.</summary>
    public string? CheckoutUrl { get; init; }

    public DateTime CreatedAt { get; init; }

    public DateTime ExpiresAt { get; init; }

    public static DepositResponse From(DepositRequest deposit, DateTimeOffset now)
    {
        var status = deposit.GetStatus(now);
        return new DepositResponse
        {
            OrderCode = deposit.OrderCode,
            Amount = deposit.Amount,
            ReceivedAmount = deposit.ReceivedAmount,
            Status = status,
            CheckoutUrl = status == DepositStatus.Pending ? deposit.CheckoutUrl : null,
            CreatedAt = deposit.CreatedAt,
            ExpiresAt = deposit.ExpiresAt
        };
    }
}

/// <summary>The newest deposits of the user.</summary>
public record GetOwnDeposits : IRequest<List<DepositResponse>>
{
    public const int MaxCount = 100;
}

public record GetOwnDeposit(long OrderCode) : IRequest<Option<DepositResponse>>;

public class GetOwnDepositsHandler(IDtpDbContext context, IUserContextService service, TimeProvider clock)
    : IRequestHandler<GetOwnDeposits, List<DepositResponse>>, IRequestHandler<GetOwnDeposit, Option<DepositResponse>>
{
    public async Task<List<DepositResponse>> Handle(GetOwnDeposits request, CancellationToken cancellationToken)
    {
        var deposits = await OwnDeposits()
            .OrderByDescending(x => x.CreatedAt)
            .Take(GetOwnDeposits.MaxCount)
            .ToListAsync(cancellationToken);
        return deposits.Select(x => DepositResponse.From(x, clock.GetUtcNow())).ToList();
    }

    public async Task<Option<DepositResponse>> Handle(GetOwnDeposit request, CancellationToken cancellationToken)
    {
        var deposit = await OwnDeposits().FirstOrDefaultAsync(x => x.OrderCode == request.OrderCode, cancellationToken);
        return deposit is null ? Option.None : Option.Some(DepositResponse.From(deposit, clock.GetUtcNow()));
    }

    private IQueryable<DepositRequest> OwnDeposits()
    {
        var userId = service.GetCurrentUserId()!;
        return context.DepositRequests.AsNoTracking().Where(x => x.UserId == userId);
    }
}
