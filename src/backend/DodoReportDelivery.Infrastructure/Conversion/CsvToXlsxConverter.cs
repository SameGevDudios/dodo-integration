using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using CsvHelper;
using CsvHelper.Configuration;
using DodoReportDelivery.Application.Common.Interfaces;

namespace DodoReportDelivery.Infrastructure.Conversion;

/// <summary>
/// Converts UTF-8 (with or without BOM) comma-separated CSV into an Excel XLSX workbook.
/// </summary>
public sealed class CsvToXlsxConverter : ICsvToXlsxConverter
{
    public const int MaxRows = 250_000;
    public const int MaxColumns = 1_000;

    private static readonly string[] IsoDateFormats =
    [
        "yyyy-MM-dd",
        "yyyy-MM-ddTHH:mm:ss",
        "yyyy-MM-ddTHH:mm:ssZ",
        "yyyy-MM-ddTHH:mm:ss.fffZ"
    ];

    public ConvertedWorkbook Convert(byte[] csvBytes, string? sourceFileName)
    {
        if (csvBytes is null || csvBytes.Length == 0)
            throw new InvalidOperationException("CSV payload is empty.");

        using var inputStream = new MemoryStream(csvBytes, writable: false);
        using var reader = new StreamReader(
            inputStream,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
            detectEncodingFromByteOrderMarks: true);

        var config = new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            Delimiter = ",",
            HasHeaderRecord = true,
            MissingFieldFound = null,
            BadDataFound = context =>
            {
                var snippet = context.RawRecord is { Length: > 120 }
                    ? context.RawRecord[..120] + "..."
                    : context.RawRecord;
                throw new InvalidDataException($"Malformed CSV field at row {context.Context.Parser?.Row}: {snippet}");
            }
        };

        using var csv = new CsvReader(reader, config);
        if (!csv.Read() || !csv.ReadHeader() || csv.HeaderRecord is null || csv.HeaderRecord.Length == 0)
            throw new InvalidDataException("CSV file must contain a header row.");

        if (csv.HeaderRecord.Length > MaxColumns)
            throw new InvalidDataException($"CSV header exceeds maximum supported column count ({MaxColumns}).");

        using var workbook = new XLWorkbook();
        var worksheet = workbook.Worksheets.Add("Report");

        var headers = csv.HeaderRecord;
        for (var col = 0; col < headers.Length; col++)
        {
            var cell = worksheet.Cell(1, col + 1);
            cell.Value = headers[col] ?? string.Empty;
            cell.Style.Font.Bold = true;
        }

        var rowNumber = 1;
        var maxColumns = headers.Length;
        while (csv.Read())
        {
            rowNumber++;
            if (rowNumber - 1 > MaxRows)
                throw new InvalidDataException($"CSV exceeds maximum supported row count ({MaxRows}).");

            var fieldCount = csv.Parser.Count;
            if (fieldCount > MaxColumns)
                throw new InvalidDataException($"CSV row {rowNumber} exceeds maximum supported column count ({MaxColumns}).");

            if (fieldCount > maxColumns) maxColumns = fieldCount;

            for (var col = 0; col < fieldCount; col++)
            {
                var raw = csv.GetField(col);
                SetTypedCellValue(worksheet.Cell(rowNumber, col + 1), raw);
            }
        }

        worksheet.SheetView.FreezeRows(1);
        worksheet.Columns(1, Math.Max(1, maxColumns)).AdjustToContents();

        using var outputStream = new MemoryStream();
        workbook.SaveAs(outputStream);

        return new ConvertedWorkbook(
            BuildOutputFileName(sourceFileName),
            outputStream.ToArray(),
            rowNumber - 1,
            maxColumns);
    }

    private static void SetTypedCellValue(IXLCell cell, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            cell.Clear();
            return;
        }

        var trimmed = raw.Trim();

        // Keep formula-like prefixes (=, +, @, or non-numeric '-') as plain text.
        if (!HasRedundantLeadingZero(trimmed)
            && !trimmed.StartsWith('+')
            && decimal.TryParse(trimmed, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var numeric))
        {
            cell.Value = numeric;
            return;
        }

        if (bool.TryParse(trimmed, out var booleanValue))
        {
            cell.Value = booleanValue;
            return;
        }

        if (DateTime.TryParseExact(trimmed, IsoDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dateValue))
        {
            cell.Value = dateValue;
            return;
        }

        cell.Value = raw;
    }

    private static bool HasRedundantLeadingZero(string value)
    {
        var span = value.AsSpan();
        if (span.Length > 0 && span[0] == '-')
            span = span[1..];

        return span.Length >= 2 && span[0] == '0' && char.IsDigit(span[1]);
    }

    private static string BuildOutputFileName(string? sourceFileName)
    {
        if (string.IsNullOrWhiteSpace(sourceFileName))
            return "report.xlsx";

        var fileOnly = sourceFileName.Split(['/', '\\']).LastOrDefault() ?? string.Empty;
        var baseName = Path.GetFileNameWithoutExtension(fileOnly);
        var invalidChars = Path.GetInvalidFileNameChars();
        var cleaned = new string(baseName.Where(c => !char.IsControl(c) && !invalidChars.Contains(c)).ToArray()).Trim();
        if (cleaned.Length > 200)
            cleaned = cleaned[..200];

        return string.IsNullOrWhiteSpace(cleaned) ? "report.xlsx" : $"{cleaned}.xlsx";
    }
}
