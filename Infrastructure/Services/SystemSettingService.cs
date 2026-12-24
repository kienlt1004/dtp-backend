using Application.Contracts.Caching;
using Domain.Common;
using Domain.DataModel;
using Infrastructure.Contexts;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Services;

/// <summary>
/// Always reads the database. The values decide about money and are only needed when an order is cancelled, so a cache
/// would save nothing and could be out of date.
/// </summary>
public class SystemSettingService(DtpDbContext dbContext) : ISystemSettingService
{
    private const int MaxDays = 3650;

    public async Task<long> GetValueAsync(SettingKey key)
    {
        var setting = await dbContext.SystemSetting
            .AsNoTracking()
            .OrderBy(x => x.Id)
            .FirstOrDefaultAsync(x => x.SettingKey == key);

        return setting?.SettingValue ?? SystemSetting.DefaultValue(key);
    }

    public async Task<bool> UpdateValueAsync(Guid id, long value)
    {
        var setting = await dbContext.SystemSetting.FirstOrDefaultAsync(x => x.Id == id)
                      ?? throw new NotFoundException("System setting not found");
        if (value < 0 || value > MaxValue(setting.SettingKey)) return false;

        setting.SettingValue = value;
        await dbContext.SaveChangesAsync();
        return true;
    }

    private static int MaxValue(SettingKey key) => key == SettingKey.CancelFee ? 100 : MaxDays;
}
