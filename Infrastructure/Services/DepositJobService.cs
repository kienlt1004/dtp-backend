using Application.Contracts.Job;
using Application.Features.Wallet.Commands;
using Domain.Constants;
using Hangfire;
using MediatR;

namespace Infrastructure.Services;

public class DepositJobService(IBackgroundJobClient jobClient, IMediator mediator) : IDepositJobService
{
    public void ScheduleExpiration(Guid depositId, TimeSpan delay) =>
        jobClient.Schedule(() => ExpireDeposit(depositId), delay);

    [Queue(ApplicationConst.CancelOrderQueue)]
    public Task ExpireDeposit(Guid depositId) => mediator.Send(new ExpireDeposit(depositId));
}
