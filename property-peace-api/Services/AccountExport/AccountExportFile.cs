using System.IO.Compression;
using System.Text;
using System.Text.Json;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Microsoft.EntityFrameworkCore;

namespace brownstone_hub_api.Services.AccountExport;

internal enum AccountExportFormat { Csv, Excel, Json }

internal sealed record AccountExportTable(string Name, string[] Columns, JsonElement Rows)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static async Task<AccountExportTable> LoadAsync<T>(string name, IQueryable<T> query, CancellationToken ct)
    {
        var rows = await query.ToListAsync(ct);
        var columns = typeof(T).GetProperties().Select(property => JsonNamingPolicy.CamelCase.ConvertName(property.Name)).ToArray();
        return new(name, columns, JsonSerializer.SerializeToElement(rows, JsonOptions));
    }
}

internal sealed record AccountExportFile(byte[] Content, string ContentType, string FileName)
{
    public static AccountExportFile Create(AccountExportTable[] tables, AccountExportFormat format, CancellationToken ct)
    {
        using var stream = new MemoryStream();
        var (contentType, extension) = Write(stream, tables, format, ct);
        return new(stream.ToArray(), contentType, $"property-peace-export.{extension}");
    }

    private static (string ContentType, string Extension) Write(Stream stream, AccountExportTable[] tables, AccountExportFormat format, CancellationToken ct)
    {
        switch (format)
        {
            case AccountExportFormat.Csv:
                WriteCsvArchive(stream, tables, ct);
                return ("application/zip", "zip");
            case AccountExportFormat.Excel:
                WriteWorkbook(stream, tables, ct);
                return ("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "xlsx");
            case AccountExportFormat.Json:
                using (var writer = new Utf8JsonWriter(stream))
                {
                    writer.WriteStartObject();
                    foreach (var table in tables)
                    {
                        ct.ThrowIfCancellationRequested();
                        writer.WritePropertyName(table.Name);
                        table.Rows.WriteTo(writer);
                    }
                    writer.WriteEndObject();
                }
                return ("application/json", "json");
            default:
                throw new ArgumentOutOfRangeException(nameof(format));
        }
    }

    private static void WriteCsvArchive(Stream stream, AccountExportTable[] tables, CancellationToken ct)
    {
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        foreach (var table in tables)
        {
            ct.ThrowIfCancellationRequested();
            using var writer = new StreamWriter(archive.CreateEntry($"{table.Name}.csv").Open(), new UTF8Encoding(true))
            {
                NewLine = "\r\n"
            };
            writer.WriteLine(string.Join(',', table.Columns));
            foreach (var row in table.Rows.EnumerateArray())
            {
                ct.ThrowIfCancellationRequested();
                writer.WriteLine(string.Join(',', table.Columns.Select(column => CsvField(row.GetProperty(column)))));
            }
        }
    }

    private static string CsvField(JsonElement value)
    {
        var text = value.ToString();
        if (value.ValueKind == JsonValueKind.String &&
            (text.AsSpan().TrimStart() is ['=' or '+' or '-' or '@', ..] || text is ['\t' or '\r' or '\n', ..]))
        {
            text = "'" + text;
        }

        return text.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? $"\"{text.Replace("\"", "\"\"")}\"" : text;
    }

    private static void WriteWorkbook(Stream stream, AccountExportTable[] tables, CancellationToken ct)
    {
        using var document = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook);
        var workbook = document.AddWorkbookPart();
        workbook.Workbook = new Workbook();
        var sheets = workbook.Workbook.AppendChild(new Sheets());
        foreach (var table in tables)
        {
            ct.ThrowIfCancellationRequested();
            var worksheet = workbook.AddNewPart<WorksheetPart>();
            sheets.Append(new Sheet { Id = workbook.GetIdOfPart(worksheet), SheetId = (uint)(sheets.ChildElements.Count + 1), Name = table.Name });
            using var writer = OpenXmlWriter.Create(worksheet);
            writer.WriteStartElement(new Worksheet());
            writer.WriteStartElement(new SheetData());
            writer.WriteStartElement(new Row());
            foreach (var column in table.Columns) writer.WriteElement(TextCell(column));
            writer.WriteEndElement();

            foreach (var row in table.Rows.EnumerateArray())
            {
                ct.ThrowIfCancellationRequested();
                writer.WriteStartElement(new Row());
                foreach (var column in table.Columns) writer.WriteElement(WorkbookCell(column, row.GetProperty(column)));
                writer.WriteEndElement();
            }
            writer.WriteEndElement();
            writer.WriteEndElement();
        }
    }

    private static Cell WorkbookCell(string column, JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => new Cell(),
        // Excel's number precision is limited to 15 digits. Keep record identifiers exact.
        JsonValueKind.Number when column != "id" && !column.EndsWith("Id", StringComparison.Ordinal) =>
            new Cell { DataType = CellValues.Number, CellValue = new CellValue(value.GetRawText()) },
        JsonValueKind.True or JsonValueKind.False =>
            new Cell { DataType = CellValues.Boolean, CellValue = new CellValue(value.GetBoolean()) },
        _ => TextCell(value.ToString())
    };

    private static Cell TextCell(string text) => new()
    {
        DataType = CellValues.InlineString,
        InlineString = new InlineString(new Text(text) { Space = SpaceProcessingModeValues.Preserve })
    };
}
