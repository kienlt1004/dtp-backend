using System.Text;
using Application.Common;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace Api.Extensions;

/// <summary>Sends a CSV file line by line, so its size does not matter to the memory.</summary>
public class CsvResult(CsvFile file) : IActionResult
{
    public async Task ExecuteResultAsync(ActionContext context)
    {
        var response = context.HttpContext.Response;
        var aborted = context.HttpContext.RequestAborted;
        try
        {
            await using var lines = file.Lines.GetAsyncEnumerator(aborted);
            // Before the headers, because an error here is answered as JSON
            var hasLine = await lines.MoveNextAsync();

            response.ContentType = "text/csv; charset=utf-8";
            response.Headers.CacheControl = "no-store";
            response.Headers.ContentDisposition =
                new ContentDispositionHeaderValue("attachment") { FileName = file.Name }.ToString();

            // Excel only reads UTF-8 correctly when the file starts with a byte order mark
            await using var writer = new StreamWriter(response.Body, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true),
                bufferSize: 16 * 1024, leaveOpen: true);
            for (; hasLine; hasLine = await lines.MoveNextAsync())
            {
                await writer.WriteAsync(lines.Current);
                await writer.WriteAsync("\r\n");
            }
        }
        catch (OperationCanceledException) when (aborted.IsCancellationRequested)
        {
            // Nobody is left to answer
        }
    }
}
