using Api.Filters;
using Api.Middlewares;
using Application.Contracts.Payments;
using Application.Features.Payment.Commands;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Net.payOS.Types;

namespace Api.Controllers;

[Route("api/[controller]")]
[ApiController]
public class PaymentController(
    IPaymentGateway gateway,
    IMediator mediator) : ControllerBase
{
    [Authorize]
    [ServiceFilter(typeof(PaymentOtpFilter))]
    [HttpPost]
    [NoRequestTransaction]
    public async Task<ActionResult> Checkout(PaymentProcessor request)
    {
        var result = await mediator.Send(request);

        return result.Match<ActionResult>(
            Some: Ok,
            None: () => NotFound($"Order ({request.BookingId}) not found."));
    }

    /// <summary>PayOS sends the message again unless it gets a 2xx answer, so that is only sent after the commit.</summary>
    [HttpPost("callback")]
    [NoRequestTransaction]
    public async Task<IActionResult> PayOsTransferHandler(WebhookType body)
    {
        if (!gateway.TryReadWebhook(body, out var transfer)) return BadRequest();

        if (transfer is not null)
        {
            await mediator.Send(new ReceiveTransfer(transfer.OrderCode, transfer.Amount, transfer.Reference));
        }
        return Ok();
    }

    [Authorize]
    [HttpPut("{id}")]
    public async Task<ActionResult> PayOsPaymentHandler(string id)
    {
        await mediator.Send(new CancelPayment(id));
        return NoContent();
    }
}