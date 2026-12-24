using Application.Contracts;
using Application.Contracts.Job;
using Application.Contracts.Payments;
using Application.Contracts.Persistence;
using Application.Features.Payment;
using Application.Features.Payment.Commands;
using Domain.Common;
using Domain.Entities;
using Domain.Enum;
using Functional.Option;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Application.Features.Wallet.Commands;

/// <summary>Answers with the address of the PayOS page, or with nothing when the user has no wallet.</summary>
public record WalletDeposit : IRequest<Option<string>>
{
    /// <summary>In dong.</summary>
    public decimal Amount { get; init; }

    /// <summary>Without it, the addresses in <see cref="DepositSettings"/> are used.</summary>
    public UriResponse? ResponseUrl { get; init; }
}

/// <summary>
/// The deposit is saved first and the link is requested without a transaction, so no lock waits for PayOS and there is no
/// link that the webhook does not know. The balance only changes in <see cref="CreditDeposit"/>.
/// </summary>
public class WalletDepositHandler(
    IDtpDbContext context,
    IUnitOfWork unitOfWork,
    WalletLedger ledger,
    IUserContextService service,
    IPaymentGateway gateway,
    IDepositJobService jobService,
    IOptions<DepositSettings> options,
    TimeProvider clock,
    ILogger<WalletDepositHandler> logger) : IRequestHandler<WalletDeposit, Option<string>>
{
    private readonly DepositSettings _settings = options.Value;

    public async Task<Option<string>> Handle(WalletDeposit request, CancellationToken cancellationToken)
    {
        EnsureValid(request.Amount);
        var responseUrl = request.ResponseUrl ?? GetDefaultUrls();

        var userId = service.GetCurrentUserId()!;
        var user = await context.Users
            .Where(x => x.Id == userId && x.Wallet != null)
            .Select(x => new { x.Name, x.Email, x.PhoneNumber })
            .FirstOrDefaultAsync(cancellationToken);
        if (user is null) return Option.None;

        var deposit = await unitOfWork.ExecuteAsync(() => ReserveAsync(userId, request.Amount, cancellationToken),
            cancellationToken);

        // From here on the deposit has to be finished or closed, even when the client disconnects
        var link = await CreateLinkAsync(deposit, new PaymentLinkRequest(
            deposit.OrderCode,
            deposit.Amount,
            [new PaymentLinkItem("Nạp tiền vào ví", 1, deposit.Amount)],
            responseUrl.ReturnUrl,
            responseUrl.CancelUrl,
            user.Name,
            user.Email!,
            user.PhoneNumber,
            new DateTimeOffset(deposit.ExpiresAt, TimeSpan.Zero)));
        try
        {
            await unitOfWork.ExecuteAsync(() =>
                ChangeAsync(deposit.Id, x => x.AssignLink(link.Id, link.CheckoutUrl)));
        }
        catch (Exception)
        {
            await gateway.TryCancelLinkAsync(deposit.OrderCode, "Deposit was not started", logger);
            throw;
        }

        return link.CheckoutUrl;
    }

    private void EnsureValid(decimal amount)
    {
        if (amount != Money.RoundToDong(amount)) throw new BadRequestException("The amount must be a whole number.");
        if (amount < _settings.MinAmount || amount > _settings.MaxAmount)
        {
            throw new BadRequestException($"The amount must be between {_settings.MinAmount} and {_settings.MaxAmount}.");
        }
    }

    private UriResponse GetDefaultUrls()
    {
        if (string.IsNullOrWhiteSpace(_settings.ReturnUrl) || string.IsNullOrWhiteSpace(_settings.CancelUrl))
        {
            throw new BadRequestException("responseUrl is required.");
        }

        return new UriResponse(_settings.ReturnUrl, _settings.CancelUrl);
    }

    private async Task<DepositRequest> ReserveAsync(string userId, decimal amount, CancellationToken cancellationToken)
    {
        // Parallel requests of the user wait here, so they cannot all pass the check
        await ledger.HoldAsync(userId, cancellationToken);
        var now = clock.GetUtcNow();
        var pending = await context.DepositRequests.CountAsync(x =>
            x.UserId == userId && x.Status == DepositStatus.Pending && x.ExpiresAt > now.UtcDateTime, cancellationToken);
        if (pending >= _settings.MaxPending)
        {
            throw new ConflictException(
                $"You already have {pending} deposits that are not paid. Pay one of them or wait until it expires.");
        }

        var code = OrderCode.Generate();
        while (await context.OrderCodes.AnyAsync(x => x.Code == code.Code, cancellationToken))
        {
            code = OrderCode.Generate();
        }

        var lifetime = TimeSpan.FromMinutes(_settings.ExpirationMinutes);
        var deposit = new DepositRequest(userId, code, amount, now.Add(lifetime));
        context.DepositRequests.Add(deposit);
        await context.SaveChangesAsync(cancellationToken);
        unitOfWork.AfterCommit(() =>
        {
            jobService.ScheduleExpiration(deposit.Id, lifetime);
            return Task.CompletedTask;
        });
        return deposit;
    }

    private async Task<PaymentLink> CreateLinkAsync(DepositRequest deposit, PaymentLinkRequest request)
    {
        try
        {
            return await gateway.CreateLinkAsync(request);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "PayOS did not create a link for deposit {OrderCode}", deposit.OrderCode);

            // After a timeout the link may exist all the same
            await gateway.TryCancelLinkAsync(deposit.OrderCode, "Deposit was not started", logger);
            await unitOfWork.ExecuteAsync(() => ChangeAsync(deposit.Id, x => x.Fail()));
            throw new BadRequestException("The payment could not be started. Please try again later.");
        }
    }

    private async Task ChangeAsync(Guid depositId, Action<DepositRequest> change)
    {
        await unitOfWork.LockDepositAsync(depositId);
        change(await context.DepositRequests.SingleAsync(x => x.Id == depositId));
        await context.SaveChangesAsync(CancellationToken.None);
    }
}
