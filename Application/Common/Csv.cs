using System.Globalization;
using Domain.Common;

namespace Application.Common;

/// <param name="Lines">Without line ends. The first one is the header.</param>
public record CsvFile(string Name, IAsyncEnumerable<string> Lines);

/// <summary>
/// Fields of a CSV file by RFC 4180, for people who open it in a spreadsheet. Everything that somebody typed in has to go
/// through <see cref="Text"/>.
/// </summary>
public static class Csv
{
    // The wide ones are read as the others by some versions of Excel
    private const string FormulaStarts = "=+-@＝＋－＠";

    public static string Line(params string[] fields) => string.Join(',', fields);

    /// <summary>A spreadsheet would run a text that looks like a formula, so that gets an apostrophe in front.</summary>
    public static string Text(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";

        var visible = value.AsSpan().TrimStart();
        if (value[0] is '\t' or '\r' or '\n' || (visible.Length > 0 && FormulaStarts.Contains(visible[0]))) value = "'" + value;

        return value.AsSpan().IndexOfAny(",\"\r\n") < 0 ? value : $"\"{value.Replace("\"", "\"\"")}\"";
    }

    /// <summary>With a point, without grouping and without decimals that are 0.</summary>
    public static string Number(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    public static string Day(DateOnly value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>For the days of a tour, which are stored as days in Vietnam.</summary>
    public static string Day(DateTime? value) => value is null ? "" : Day(DateOnly.FromDateTime(value.Value));

    /// <summary>A technical time, written as a clock in Vietnam shows it.</summary>
    public static string UtcTime(DateTime? value) =>
        value is null ? "" : VietnamTime.FromUtc(value.Value).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
}
