using Api.Extensions;
using Api.OutputCachingPolicy;
using Application.Features.Feedback.Commands;
using Application.Features.Rating.Commands;
using Application.Features.Tour.Commands;
using Application.Features.Tour.Queries;
using Domain.Constants;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OData.Query;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.RateLimiting;

namespace Api.Controllers;

[Route("api/[controller]")]
[ApiController]
public class TourController(ILogger<TourController> logger, IMediator mediator)
    : BaseController
{
    [HttpGet]
    [OutputCache(PolicyName = PublicTourCachePolicy.Name)]
    [EnableQuery]
    public async Task<IQueryable<TourTemplateResponse>> Get()
    {
        return await mediator.Send(new GetTours());
    }

    /// <summary>Not cached, because every booking and the time change which tours can be booked.</summary>
    [HttpGet("search")]
    [EnableRateLimiting(RateLimitPolicies.TourSearch)]
    public async Task<IActionResult> SearchTours([FromQuery] SearchToursQuery query)
    {
        var response = await mediator.Send(query);
        return HandleServiceResult(response);
    }

    /// <summary>The destinations and categories to choose from in the search. Shares its rate limit.</summary>
    [HttpGet("filters")]
    [EnableRateLimiting(RateLimitPolicies.TourSearch)]
    public async Task<IActionResult> GetTourFilters()
    {
        var response = await mediator.Send(new GetTourFiltersQuery());
        return HandleServiceResult(response);
    }

    [HttpGet("{id}")]
    [OutputCache(PolicyName = PublicTourCachePolicy.Name)]
    public async Task<ActionResult<TourDetailResponse>> GetTours(Guid id)
    {
        var result = await mediator.Send(new GetTourDetail(id));

        return result.Match<ActionResult<TourDetailResponse>>(
            Some: (value) => Ok(value),
            None: () => NotFound($"Tour ({id}) not found."));
    }


    [HttpPost]
    [Authorize(Policy = ApplicationConst.HighLevelPermission)]
    public async Task<IActionResult> CreateTour([FromBody] CreateTourCommand command)
    {
        var response = await mediator.Send(command);
        return HandleServiceResult(response);
    }

    [HttpGet("get")]
    public async Task<IActionResult> GetListTour()
    {
        var response = await mediator.Send(new GetListTour());
        return HandleServiceResult(response);
    }

    [HttpPut("tourinfor/{id}")]
    [Authorize(Policy = ApplicationConst.HighLevelPermission)]
    public async Task<IActionResult> PutTour(Guid id, [FromBody] UpdateTourInforCommand command)
    {
        var updatedCommand = command with { TourId = id };
        var response = await mediator.Send(updatedCommand);
        return HandleServiceResult(response);

    }

    [HttpPut("tourdestination/{id}")]
    [Authorize(Policy = ApplicationConst.HighLevelPermission)]
    public async Task<IActionResult> UpdateTourDestination(Guid id, [FromBody] UpdateTourDestinationCommand command)
    {
        var updatedCommand = command with { TourId = id };
        var response = await mediator.Send(updatedCommand);
        return HandleServiceResult(response);
    }

    [HttpDelete("tourschedule/{id}")]
    [Authorize(Policy = ApplicationConst.HighLevelPermission)]
    public async Task<IActionResult> DeleteTourSchedule(Guid id, [FromBody] DeleteTourSchedule command)
    {
        var updatedCommand = command with { TourId = id };
        var response = await mediator.Send(updatedCommand);
        return HandleServiceResult(response);

    }

    [HttpPost("addschedule/{id}")]
    [Authorize(Policy = ApplicationConst.HighLevelPermission)]
    public async Task<IActionResult> AddSchedule(Guid id, [FromBody] AddScheduleCommand command)
    {
        var updatedCommand = command with { TourId = id };
        var response = await mediator.Send(updatedCommand);
        return HandleServiceResult(response);
    }

    [HttpPut("scheduleticket/{id}")]
    [Authorize(Policy = ApplicationConst.HighLevelPermission)]
    public async Task<IActionResult> UpdateTicketSchedule(Guid id, [FromBody] UpdateTicketScheduleByTicketKindCommand command)
    {
        var updatedCommand = command with { TourId = id };
        var response = await mediator.Send(updatedCommand);
        return HandleServiceResult(response);
    }

    /// <summary>The id is that of the schedule, not of the tour.</summary>
    [HttpPut("schedule/{id}/capacity")]
    [Authorize(Policy = ApplicationConst.HighLevelPermission)]
    public async Task<IActionResult> UpdateScheduleCapacity(Guid id, [FromBody] UpdateScheduleCapacityCommand command)
    {
        var updatedCommand = command with { ScheduleId = id };
        var response = await mediator.Send(updatedCommand);
        return HandleServiceResult(response);
    }

    [HttpGet("tourinfor/{id}")]
    public async Task<IActionResult> GetTourInforByTourID(Guid id)
    {
        var response = await mediator.Send(new GetTourInforByTourIDQuery(id));
        return HandleServiceResult(response);
    }
    [HttpGet("tourdestination/{id}")]
    public async Task<IActionResult> GetTourDestinationByTourID(Guid id)
    {
        var response = await mediator.Send(new GetTourDestinationByTourIDQuery(id));
        return HandleServiceResult(response);
    }
    [HttpGet("scheduleticket/{id}")]
    public async Task<IActionResult> GetListTicketScheduleByTourID(Guid id)
    {
        var response = await mediator.Send(new GetListTicketScheduleByTourIDQuery(id));
        return HandleServiceResult(response);
    }
    [HttpPut("closetour/{id}")]
    [Authorize(Policy = ApplicationConst.HighLevelPermission)]
    public async Task<IActionResult> CloseTour(Guid id, [FromBody] string remark)
    {    
        var response = await mediator.Send(new CloseTourCommand(id,remark));
        return HandleServiceResult(response);
    }
    [HttpGet("schedule/{id}")]
    public async Task<IActionResult> GetTourScheduleByTourID(Guid id)
    {
        var response = await mediator.Send(new GetTourScheduleByTourIDQuery(id));
        return HandleServiceResult(response);
    }
    [HttpPost("feedback")]
    [Authorize(Policy = ApplicationConst.AuthenticatedUser)]
    public async Task<IActionResult> CreateFeedback([FromBody] CreateFeedbackCommand command)
    {
        var response = await mediator.Send(command);
        return HandleServiceResult(response);
    }
    [HttpGet("feedback")]
    [Authorize(Policy = ApplicationConst.HighLevelPermission)]
    public async Task<IActionResult> GetFeedbackByTourID()
    {
        var response = await mediator.Send(new GetListFeedbackQuery());
        return HandleServiceResult(response);
    }
    [HttpPost("rating")]
    [Authorize(Policy = ApplicationConst.AuthenticatedUser)]
    public async Task<IActionResult> CreateRating([FromBody] CreateRatingCommand command)
    {
        var response = await mediator.Send(command);
        return HandleServiceResult(response);
    }
    [HttpGet("rating/{id}")]
    public async Task<IActionResult> GetRatingByTourID(Guid id)
    {
        var response = await mediator.Send(new GetListRatingByTourQuery(id));
        return HandleServiceResult(response);
    }
    [HttpGet("operator/analys")]
    [Authorize(Policy = ApplicationConst.HighLevelPermission)]
    public async Task<IActionResult> GetOperatorIncomeAnalysis(DateOnly? from, DateOnly? to)
    {
        var response = await mediator.Send(new GetOperatorIncomeAnalysisQuery(from, to));
        return HandleServiceResult(response);
    }
    [HttpGet("admin/analys")]
    [Authorize(Policy = ApplicationConst.AdminPermission)]
    public async Task<IActionResult> GetAdminIncomeAnalysis(DateOnly? from, DateOnly? to)
    {
        var response = await mediator.Send(new GetAdminIncomeAnalysisQuery(from, to));
        return HandleServiceResult(response);
    }

}