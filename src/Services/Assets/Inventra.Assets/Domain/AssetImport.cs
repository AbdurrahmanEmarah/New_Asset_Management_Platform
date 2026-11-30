using System.Globalization;
using System.Text;
using MiniExcelLibs;

namespace Inventra.Assets.Domain;

public enum ImportStatus
{
    /// <summary>Uploaded and checked; nothing created yet.</summary>
    Preview,
    /// <summary>Every row became an asset.</summary>
    Committed,
}

/// <summary>One row of an uploaded file: its line in the file, the raw cells by column, and the problems per column.</summary>
public sealed record ImportRow(int Line, Dictionary<string, string> Values, Dictionary<string, string[]> Errors);

/// <summary>
/// An upload of assets of one type, kept so the person can look at the preview and then commit it.
/// The rows are checked again on commit (the type or the sites may have changed meanwhile).
/// </summary>
public sealed class AssetImport
{
    public const int MaxRows = 5000;
    public const long MaxBytes = 10 * 1024 * 1024;

    private AssetImport() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid TypeId { get; private set; }
    public string FileName { get; private set; } = "";
    public ImportStatus Status { get; private set; }
    public List<string> Columns { get; private set; } = [];
    public List<ImportRow> Rows { get; private set; } = [];
    public string CreatedByName { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? CommittedAt { get; private set; }
    public int Created { get; private set; }
    public uint Version { get; private set; }

    public int Invalid => Rows.Count(r => r.Errors.Count > 0);

    public static AssetImport Start(Guid tenantId, Guid typeId, string fileName, List<string> columns, List<ImportRow> rows, string byName, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now), TenantId = tenantId, TypeId = typeId, FileName = fileName.Length > 200 ? fileName[..200] : fileName,
        Status = ImportStatus.Preview, Columns = columns, Rows = rows, CreatedByName = byName, CreatedAt = now,
    };

    public void Recheck(List<ImportRow> rows) => Rows = rows;

    public string? CannotCommitReason() =>
        Status == ImportStatus.Committed ? $"This import was already committed ({Created} assets). Upload the file again to import more."
        : Rows.Count == 0 ? "The file has no rows to import. Add rows under the header and upload it again."
        : Invalid > 0 ? $"{Invalid} row{(Invalid == 1 ? " has" : "s have")} errors. Fix {(Invalid == 1 ? "it" : "them")} in the file and upload it again; nothing was imported."
        : null;

    public void Committed(int created, DateTimeOffset now) => (Status, Created, CommittedAt) = (ImportStatus.Committed, created, now);
}

/// <summary>Reads the header and rows of an uploaded CSV (UTF-8, comma or semicolon) or XLSX (first sheet) file as text.</summary>
public static class ImportFile
{
    public static (List<string> Columns, List<Dictionary<string, string>> Rows)? Read(Stream stream, string fileName, out string? problem)
    {
        problem = null;
        try
        {
            if (fileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)) return ReadXlsx(stream);
            if (fileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) return ReadCsv(stream);
            problem = "Upload a .csv or .xlsx file. Download the template for this type to start from.";
            return null;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or FormatException or InvalidOperationException or System.Xml.XmlException)
        {
            problem = "This file can't be read. Save it again as CSV (UTF-8) or Excel (.xlsx) and upload it again.";
            return null;
        }
    }

    private static (List<string>, List<Dictionary<string, string>>) ReadXlsx(Stream stream)
    {
        var columns = new List<string>();
        var rows = new List<Dictionary<string, string>>();
        foreach (IDictionary<string, object?> row in stream.Query(useHeaderRow: true))
        {
            if (columns.Count == 0) columns = row.Keys.Select(k => k.Trim()).ToList();
            var values = row.ToDictionary(kv => kv.Key.Trim(), kv => Cell(kv.Value), StringComparer.OrdinalIgnoreCase);
            rows.Add(values);
            if (rows.Count > AssetImport.MaxRows) break;
        }

        return (columns, rows);
    }

    private static string Cell(object? value) => value switch
    {
        null => "",
        DateTime d => d.TimeOfDay == TimeSpan.Zero ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : d.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        double f => f.ToString(CultureInfo.InvariantCulture),
        decimal m => m.ToString(CultureInfo.InvariantCulture),
        bool b => b ? "yes" : "no",
        _ => value.ToString()?.Trim() ?? "",
    };

    private static (List<string>, List<Dictionary<string, string>>) ReadCsv(Stream stream)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var text = reader.ReadToEnd();
        var firstLine = text.Split('\n', 2)[0];
        var separator = firstLine.Count(c => c == ';') > firstLine.Count(c => c == ',') ? ';' : ',';
        var records = Parse(text, separator);
        if (records.Count == 0) return ([], []);
        var columns = records[0].Select(c => c.Trim()).ToList();
        var rows = new List<Dictionary<string, string>>();
        foreach (var record in records.Skip(1))
        {
            if (record.All(string.IsNullOrWhiteSpace)) { rows.Add(new Dictionary<string, string>()); continue; }
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < columns.Count; i++) values[columns[i]] = i < record.Count ? record[i].Trim() : "";
            rows.Add(values);
            if (rows.Count > AssetImport.MaxRows) break;
        }

        return (columns, rows);
    }

    /// <summary>RFC 4180: quoted fields, doubled quotes, line breaks inside quotes.</summary>
    private static List<List<string>> Parse(string text, char separator)
    {
        var records = new List<List<string>>();
        var record = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else field.Append(c);
            }
            else if (c == '"' && field.Length == 0) quoted = true;
            else if (c == separator) { record.Add(field.ToString()); field.Clear(); }
            else if (c == '\r') { }
            else if (c == '\n') { record.Add(field.ToString()); field.Clear(); records.Add(record); record = []; }
            else field.Append(c);
        }

        if (field.Length > 0 || record.Count > 0) { record.Add(field.ToString()); records.Add(record); }
        return records;
    }
}
