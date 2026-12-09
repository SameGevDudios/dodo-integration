using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using CsvHelper;
using CsvHelper.Configuration;

namespace DodoReportDelivery.Api;

public interface ICsvToXlsxConverter
{
    ConvertedWorkbook Convert(byte[] csvBytes, string? sourceFileName);
}

public sealed class CsvToXlsxConverter : ICsvToXlsxConverter
{
    public const int MaxRows = 250_000;
    public const int MaxColumns = 1_000;
    private static readonly string[] IsoDateFormats = ["yyyy-MM-dd", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ssZ", "yyyy-MM-ddTHH:mm:ss.fffZ"];

    public ConvertedWorkbook Convert(byte[] csvBytes, string? sourceFileName)
    {
        if (csvBytes is null || csvBytes.Length == 0)
            throw new InvalidOperationException("CSV payload is empty.");

        using var inputStream = new MemoryStream(csvBytes, writable: false);
        using var reader = new StreamReader(inputStream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
        var config = new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            Delimiter = ",",
            HasHeaderRecord = true,
            MissingFieldFound = null,
            BadDataFound = ctx =>
            {
                var snippet = ctx.RawRecord is { Length: > 120 } ? ctx.RawRecord[..120] + "..." : ctx.RawRecord;
                throw new InvalidDataException($"Malformed CSV field at row {ctx.Context.Parser?.Row}: {snippet}");
            }
        };

        using var csv = new CsvReader(reader, config);
        if (!csv.Read() || !csv.ReadHeader() || csv.HeaderRecord is null || csv.HeaderRecord.Length == 0)
            throw new InvalidDataException("CSV file must contain a header row.");
        if (csv.HeaderRecord.Length > MaxColumns)
            throw new InvalidDataException($"CSV header exceeds maximum supported column count ({MaxColumns}).");

        using var workbook = new XLWorkbook();
        var worksheet = workbook.Worksheets.Add("Report");
        for (var col = 0; col < csv.HeaderRecord.Length; col++)
        {
            var cell = worksheet.Cell(1, col + 1);
            cell.Value = csv.HeaderRecord[col] ?? string.Empty;
            cell.Style.Font.Bold = true;
        }

        var rowNumber = 1;
        var maxColumns = csv.HeaderRecord.Length;
        while (csv.Read())
        {
            if (++rowNumber - 1 > MaxRows)
                throw new InvalidDataException($"CSV exceeds maximum supported row count ({MaxRows}).");
            var fieldCount = csv.Parser.Count;
            if (fieldCount > MaxColumns)
                throw new InvalidDataException($"CSV row {rowNumber} exceeds maximum supported column count ({MaxColumns}).");
            maxColumns = Math.Max(maxColumns, fieldCount);
            for (var col = 0; col < fieldCount; col++)
                SetTypedCellValue(worksheet.Cell(rowNumber, col + 1), csv.GetField(col));
        }

        worksheet.SheetView.FreezeRows(1);
        worksheet.Columns(1, Math.Max(1, maxColumns)).AdjustToContents();

        using var outputStream = new MemoryStream();
        workbook.SaveAs(outputStream);
        return new ConvertedWorkbook(BuildOutputFileName(sourceFileName), outputStream.ToArray(), rowNumber - 1, maxColumns);
    }

    private static void SetTypedCellValue(IXLCell cell, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) { cell.Clear(); return; }
        var trimmed = raw.Trim();
        var span = trimmed.StartsWith('-') ? trimmed.AsSpan(1) : trimmed.AsSpan();
        var hasLeadingZero = span.Length >= 2 && span[0] == '0' && char.IsDigit(span[1]);
        if (!hasLeadingZero && !trimmed.StartsWith('+') && decimal.TryParse(trimmed, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var numeric))
            cell.Value = numeric;
        else if (bool.TryParse(trimmed, out var b))
            cell.Value = b;
        else if (DateTime.TryParseExact(trimmed, IsoDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dt))
            cell.Value = dt;
        else
            cell.Value = raw;
    }

    private static string BuildOutputFileName(string? sourceFileName)
    {
        if (string.IsNullOrWhiteSpace(sourceFileName)) return "report.xlsx";
        var baseName = Path.GetFileNameWithoutExtension(sourceFileName.Split(['/', '\\']).LastOrDefault() ?? string.Empty);
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(baseName.Where(c => !char.IsControl(c) && !invalid.Contains(c)).ToArray()).Trim();
        if (cleaned.Length > 200) cleaned = cleaned[..200];
        return string.IsNullOrWhiteSpace(cleaned) ? "report.xlsx" : $"{cleaned}.xlsx";
    }
}
