using Domain.DataModel;

namespace Application.Contracts.Caching;
public interface ISystemSettingService
{
    /// <summary>The stored value, or the default when there is none.</summary>
    Task<long> GetValueAsync(SettingKey key);
    /// <summary>Returns false when the setting does not exist or the value makes no sense for it.</summary>
    Task<bool> UpdateValueAsync(Guid id, long value);
}
