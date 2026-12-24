using Domain.DataModel;

namespace Application.Contracts.Caching;
public interface ISystemSettingService
{
    /// <summary>The stored value, or the default when there is none.</summary>
    Task<long> GetValueAsync(SettingKey key);
    /// <summary>Returns false when the value makes no sense for the setting.</summary>
    /// <exception cref="Domain.Common.NotFoundException">The setting does not exist.</exception>
    Task<bool> UpdateValueAsync(Guid id, long value);
}
