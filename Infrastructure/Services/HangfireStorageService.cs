using Application.Contracts.Job;
using Hangfire;
using Hangfire.Storage;

namespace Infrastructure.Services;

public class HangfireStorageService(JobStorage jobStorage) : IHangfireStorageService
{
    private readonly IMonitoringApi _api = jobStorage.GetMonitoringApi();

    public string? GetScheduleJobIdByArgId(string methodName, Guid argId, int? from = null, int? count = null)
    {
        var list = _api.ScheduledJobs(from ?? 0, count ?? int.MaxValue);
        if (list == null) return null;
        var item = list.FirstOrDefault(kv =>
        {
            var job = kv.Value.Job;
            if (job == null) return false;
            return job.Args.FirstOrDefault() is Guid id && id == argId
                   && job.Method.Name == methodName;
        });

        return item.Key;
    }
}