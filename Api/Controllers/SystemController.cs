using Application.Contracts.Caching;
using Domain.Constants;
using Microsoft.AspNetCore.Mvc;
using Domain.DataModel;
using Infrastructure.Contexts;
using Microsoft.AspNetCore.Authorization;

namespace Api.Controllers;

[Route("api/[controller]")]
[ApiController]
public class SystemController(DtpDbContext context, ISystemSettingService service) : ControllerBase
{
    // GET: api/System
    [HttpGet]
    public ActionResult<IEnumerable<SystemSettingResponse>> GetSystemSetting()
    {
        var result =  context.SystemSetting.AsEnumerable().Select(x => new SystemSettingResponse()
        {
            Id = x.Id,
            SettingValue = x.SettingValue,
            SettingCode = MapSettingCodeToVn(x.SettingCode),
            SettingKey = MapSettingKeyToVn(x.SettingKey)
        }).ToList();
        return result;
    }

    // PUT: api/System/5
    // To protect from overposting attacks, see https://go.microsoft.com/fwlink/?linkid=2123754
    [HttpPut]
    [Authorize(Roles = ApplicationRole.ADMIN)]
    public async Task<IActionResult> PutSystemSetting(SystemSettingRequest requests)
    {
        return await service.UpdateValueAsync(requests.Id, requests.SettingValue) ? NoContent() : BadRequest();
    }

    private string MapSettingCodeToVn(SettingCode settingCode)
    {
        return settingCode switch
        {
            SettingCode.Refund => "Hoàn tiền",
            _ => string.Empty
        };
    }

    private string MapSettingKeyToVn(SettingKey settingKey)
    {
        return settingKey switch
        {
            SettingKey.FreeCancellationPeriod => "Thời gian(date) miễn phí hoàn tiền",
            SettingKey.CancelFee => "Phần trăm phí hủy khách phải chịu",
            SettingKey.NonRefundablePeriod => "Thời gian(date) không hoàn tiền(truớc ngày bắt đầu tour)",
            _ => string.Empty
        };
    }
}

public record SystemSettingResponse
{
    public Guid Id { get; set; }
    public string SettingCode { get; set; }
    public string SettingKey { get; set; }
    public long SettingValue { get; set; }
}

public record SystemSettingRequest
{
    public Guid Id { get; set; }
    public long SettingValue { get; set; }
}