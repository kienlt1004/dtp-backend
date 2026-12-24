using Api.Extensions;
using Application.Features.Report.Queries;
using Domain.Constants;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers;

/// <summary>The money of a period, and the bookings behind it as a file. All days are days in Vietnam.</summary>
[Route("api/[controller]")]
[ApiController]
public class ReportController(IMediator mediator) : BaseController
{
    [HttpGet("admin")]
    [Authorize(Policy = ApplicationConst.AdminPermission)]
    public Task<IActionResult> GetPlatformSummary(DateOnly? from, DateOnly? to, Guid? companyId) =>
        SummarizeAsync(new GetMoneySummary(true, companyId, from, to));

    [HttpGet("admin/export")]
    [Authorize(Policy = ApplicationConst.AdminPermission)]
    public Task<IActionResult> ExportPlatform(DateOnly? from, DateOnly? to, Guid? companyId) =>
        ExportAsync(new ExportMoneyReport(true, companyId, from, to));

    [HttpGet("operator")]
    [Authorize(Policy = ApplicationConst.HighLevelPermission)]
    public Task<IActionResult> GetCompanySummary(DateOnly? from, DateOnly? to) =>
        SummarizeAsync(new GetMoneySummary(false, null, from, to));

    [HttpGet("operator/export")]
    [Authorize(Policy = ApplicationConst.HighLevelPermission)]
    public Task<IActionResult> ExportCompany(DateOnly? from, DateOnly? to) =>
        ExportAsync(new ExportMoneyReport(false, null, from, to));

    private async Task<IActionResult> SummarizeAsync(GetMoneySummary query) => HandleServiceResult(await mediator.Send(query));

    private async Task<IActionResult> ExportAsync(ExportMoneyReport query)
    {
        var result = await mediator.Send(query);
        return result.Success ? new CsvResult(result.Data!) : HandleServiceResult(result);
    }
}
