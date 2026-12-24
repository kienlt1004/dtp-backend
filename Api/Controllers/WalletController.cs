using Api.Filters;
using Api.Middlewares;
using Application.Features.Wallet.Commands;
using Application.Features.Wallet.Queries;
using Domain.Constants;
using Microsoft.AspNetCore.Mvc;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.OData.Query;
using Microsoft.AspNetCore.OData.Routing.Controllers;

namespace Api.Controllers;

[Route("api/[controller]")]
[ApiController]
[Authorize]
public class WalletController(IMediator mediator) : ODataController
{
    [HttpGet("otp")]
    public async Task<ActionResult> OtpConfig()
    {
        Response.Headers.CacheControl = "no-store";

        var currentOtp = Request.Headers[ApplicationConst.XOtp].FirstOrDefault();
        var result = await mediator.Send(new OtpUserConfig(currentOtp));
        return result.Success ? Ok(result.Data) : StatusCode(result.StatusCode, result.Message);
    }

    [HttpGet]
    public async Task<ActionResult<WalletDetailsResponse>> GetWalletDetails()
    {
        var result = await mediator.Send(new GetOwnWallet());

        return result.Match<ActionResult<WalletDetailsResponse>>(
            Some: (value) => Ok(value),
            None: () => NotFound($"Wallet not found."));
    }

    [EnableQuery]
    [HttpGet("transaction")]
    public async Task<IQueryable<TransactionResponse>> Get()
    {
        return await mediator.Send(new GetTransactionHistory());
    }
    
    [EnableQuery]
    [HttpGet("external-transaction")]
    [Authorize(Roles = ApplicationRole.ADMIN)]
    public async Task<IQueryable<ExternalTransactionResponse>> ExternalTransaction()
    {
        return await mediator.Send(new GetExternalTransaction());
    }
    
    [HttpPost("external-transaction/{id}/accept")]
    [Authorize(Roles = ApplicationRole.ADMIN)]
    public async Task<IActionResult> AcceptExternalTransaction(Guid id)
    {
        await mediator.Send(new AcceptExternalTransaction(id));
        return NoContent();
    }
    
    [HttpPost("external-transaction/{id}/reject")]
    [Authorize(Roles = ApplicationRole.ADMIN)]
    public async Task<IActionResult> RejectExternalTransaction(Guid id, RejectExternalTransaction request)
    {
        request.Id = id;
        await mediator.Send(request);
        return NoContent();
    }
    
    [EnableQuery]
    [HttpGet("own-external-transaction")]
    public async Task<IQueryable<ExternalTransactionResponse>> OwnExternalTransaction()
    {
        return await mediator.Send(new GetOwnExternalTransaction());
    }

    [HttpGet("transaction/{id}")]
    public async Task<ActionResult<TransactionDetailResponse>> GetWalletTransactionDetails(Guid id)
    {
        var result = await mediator.Send(new GetTransactionDetails(id));

        return result.Match<ActionResult<TransactionDetailResponse>>(
            Some: (value) => Ok(value),
            None: () => NotFound($"Wallet not found."));
    }

    [ServiceFilter(typeof(OtpAuthorizeFilter))]
    [HttpPost("deposit")]
    [NoRequestTransaction]
    public async Task<IActionResult> Deposit(WalletDeposit request)
    {
        var result = await mediator.Send(request);

        return result.Match<ActionResult>(
            Some: Ok,
            None: () => NotFound($"Wallet not found."));
    }

    [HttpGet("deposit")]
    public async Task<ActionResult<List<DepositResponse>>> GetDeposits()
    {
        return Ok(await mediator.Send(new GetOwnDeposits()));
    }

    /// <summary>PayOS adds the order code to the return URL.</summary>
    [HttpGet("deposit/{orderCode:long}")]
    public async Task<ActionResult<DepositResponse>> GetDeposit(long orderCode)
    {
        var result = await mediator.Send(new GetOwnDeposit(orderCode));

        return result.Match<ActionResult<DepositResponse>>(
            Some: (value) => Ok(value),
            None: () => NotFound($"Deposit ({orderCode}) not found."));
    }

    [ServiceFilter(typeof(OtpAuthorizeFilter))]
    [HttpPost("withdraw")]
    public async Task<IActionResult> Withdraw(WalletWithdraw request)
    {
        var withdrawRequest = await mediator.Send(request);
        
        return withdrawRequest.Match<ActionResult>(
            Some: (value) => Ok(new {id = value.Id}),
            None: () => NotFound($"Wallet not found."));
    }
    
    [ServiceFilter(typeof(OtpAuthorizeFilter))]
    [HttpPost("tranfer")]
    public async Task<IActionResult> Transfer(WalletTransfer request)
    {
        return Created();
    }
}