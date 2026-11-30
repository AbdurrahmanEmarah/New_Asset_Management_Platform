using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Http;
using MiniExcelLibs;

namespace Inventra.BuildingBlocks.Http;

/// <summary>A column of an export: its header and how to read the value from a row.</summary>
public sealed record ExportColumn<T>(string Header, Func<T, object?> Value);

/// <summary>
/// CSV and XLSX downloads for reports. Exports are capped at <see cref="MaxRows"/> rows; a bigger
/// export is refused with a sentence saying how to narrow it, never silently cut short.
/// </summary>
public static class Exports
{
    public const int MaxRows = 100_000;

    /// <summary>Why this format can't be exported, or null. Format: csv (default) or xlsx.</summary>
    public static string? FormatProblem(string? format) =>
        format is null or "" || format.Equals("csv", StringComparison.OrdinalIgnoreCase) || format.Equals("xlsx", StringComparison.OrdinalIgnoreCase)
            ? null
            : "Choose csv or xlsx.";

    /// <summary>The refusal for an export over the row limit.</summary>
    public static IResult TooBig(int rows) => Problems.Conflict(
        $"This export would have {rows:N0} rows, more than the {MaxRows:N0} allowed. Narrow it with the filters (a shorter date range, one site or one type) and export again.");

    /// <summary>The file, as CSV (UTF-8 with BOM, so Excel reads accents) or XLSX. Name without extension, e.g. "assets-2026-11-30".</summary>
    public static IResult File<T>(string? format, string name, IReadOnlyList<ExportColumn<T>> columns, IEnumerable<T> rows)
    {
        if (format is not null && format.Equals("xlsx", StringComparison.OrdinalIgnoreCase))
        {
            var sheet = rows.Select(r =>
            {
                var row = new Dictionary<string, object?>(columns.Count);
                foreach (var c in columns) row[c.Header] = Cell(c.Value(r));
                return (IDictionary<string, object?>)row;
            }).ToList();
            var stream = new MemoryStream();
            if (sheet.Count == 0)
                stream.SaveAs(new[] { columns.ToDictionary(c => c.Header, _ => (object?)null) }, printHeader: true);
            else
                stream.SaveAs(sheet);
            stream.Position = 0;
            return TypedResults.File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"{name}.xlsx");
        }

        var csv = new StringBuilder();
        csv.AppendJoin(',', columns.Select(c => Escape(c.Header))).Append("\r\n");
        foreach (var r in rows) csv.AppendJoin(',', columns.Select(c => Escape(Text(c.Value(r))))).Append("\r\n");
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv.ToString())).ToArray();
        return TypedResults.File(bytes, "text/csv; charset=utf-8", $"{name}.csv");
    }

    private static object? Cell(object? value) => value switch
    {
        DateTimeOffset d => d.UtcDateTime,
        DateOnly d => d.ToDateTime(TimeOnly.MinValue),
        Guid g => g.ToString(),
        Enum e => e.ToString(),
        _ => value,
    };

    private static string Text(object? value) => value switch
    {
        null => "",
        DateTimeOffset d => d.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        decimal m => m.ToString("0.####", CultureInfo.InvariantCulture),
        double f => f.ToString("0.####", CultureInfo.InvariantCulture),
        bool b => b ? "yes" : "no",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };

    /// <summary>Quotes when needed, and defuses formula injection (a cell starting with = + - @ is prefixed with ').</summary>
    private static string Escape(string value)
    {
        if (value.Length > 0 && "=+-@\t\r".Contains(value[0]) && !decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out _))
            value = "'" + value;
        return value.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? $"\"{value.Replace("\"", "\"\"")}\"" : value;
    }
}
