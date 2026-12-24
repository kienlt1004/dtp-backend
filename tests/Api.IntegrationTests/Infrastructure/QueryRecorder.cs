using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Api.IntegrationTests.Infrastructure;

public record RecordedAnswer(HttpResponseMessage Response, string Body, IReadOnlyList<RecordedQuery> Queries);

public record RecordedQuery(string Sql, IReadOnlyList<(string Name, object? Value)> Parameters);

/// <summary>
/// Records the database commands of single requests. They are found by a header, because jobs and the outbox use the
/// database at the same time.
/// </summary>
public class QueryRecorder : DbCommandInterceptor
{
    private const string Header = "X-Recorded-Request";
    private readonly ConcurrentDictionary<string, ConcurrentQueue<RecordedQuery>> _requests = new();
    private readonly HttpContextAccessor _httpContext = new();

    public async Task<RecordedAnswer> GetAsync(HttpClient client, string url)
    {
        var id = Guid.NewGuid().ToString("N");
        var queries = _requests[id] = new ConcurrentQueue<RecordedQuery>();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Add(Header, id);
            var response = await client.SendAsync(request);
            return new RecordedAnswer(response, await response.Content.ReadAsStringAsync(), queries.ToList());
        }
        finally
        {
            _requests.TryRemove(id, out _);
        }
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData,
        InterceptionResult<DbDataReader> result)
    {
        Record(command);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
        CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Record(command);
        return ValueTask.FromResult(result);
    }

    private void Record(DbCommand command)
    {
        var id = _httpContext.HttpContext?.Request.Headers[Header].ToString();
        if (string.IsNullOrEmpty(id) || !_requests.TryGetValue(id, out var queries)) return;

        queries.Enqueue(new RecordedQuery(command.CommandText,
            command.Parameters.Cast<DbParameter>().Select(x => (x.ParameterName, x.Value)).ToList()));
    }
}
