using Application.Features.Basket.Commands;
using Application.Features.Basket.Queries;
using Domain.Constants;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers;

[Route("api/[controller]")]
[ApiController]
[Authorize(Policy = ApplicationConst.AuthenticatedUser)]
public class BasketController(IMediator mediator) : BaseController
{
    // GET: api/Basket
    [HttpGet]
    public async Task<IEnumerable<BasketTourItemResponse>> GetBaskets()
        => await mediator.Send(new GetBaskets());

    // POST: api/Basket
    // To protect from overposting attacks, see https://go.microsoft.com/fwlink/?linkid=2123754
    [HttpPost]
    public async Task<IActionResult> PostBasket(AddTourToBasket request)
    {
        await mediator.Send(request);
        return NoContent();
    }

    // PUT: api/Basket
    [HttpPut]
    public async Task<IEnumerable<BasketTourItemResponse>> PutBasket(UpdateBasket request)
        => await mediator.Send(request);

    // DELETE: api/Basket/5
    [HttpDelete("{id}")]
    public async Task<IActionResult> DeleteBasket(Guid id)
    {
        await mediator.Send(new RemoveTourFromBasket(id));
        return NoContent();
    }

    [HttpDelete]
    public async Task<IActionResult> DeleteBasket()
    {
        await mediator.Send(new RemoveAllFromBasket());
        return NoContent();
    }
}