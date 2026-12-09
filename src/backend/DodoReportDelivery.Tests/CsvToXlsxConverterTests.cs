using System.Text;
using ClosedXML.Excel;
using DodoReportDelivery.Infrastructure.Conversion;

namespace DodoReportDelivery.Tests;

public sealed class CsvToXlsxConverterTests
{
    private readonly CsvToXlsxConverter _converter = new();

    private const string SampleCsv =
        "Точка,Выручка,Комментарий\n" +
        "\"Точка, север\",12500.50,\"Повторный заказ\"\n" +
        "Юг,9800.00,\n";

    [Fact]
    public void Convert_HandlesUtf8WithoutBomQuotedFieldsAndEmptyCells()
    {
        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(SampleCsv);

        var result = _converter.Convert(bytes, "report.csv");

        Assert.Equal("report.xlsx", result.FileName);
        Assert.Equal(2, result.RowCount);
        Assert.Equal(3, result.ColumnCount);

        using var ms = new MemoryStream(result.Content);
        using var wb = new XLWorkbook(ms);
        var ws = wb.Worksheet("Report");

        Assert.Equal("Точка", ws.Cell(1, 1).GetString());
        Assert.Equal("Выручка", ws.Cell(1, 2).GetString());
        Assert.Equal("Комментарий", ws.Cell(1, 3).GetString());

        Assert.Equal("Точка, север", ws.Cell(2, 1).GetString());
        Assert.Equal(12500.50m, ws.Cell(2, 2).GetValue<decimal>());
        Assert.Equal("Повторный заказ", ws.Cell(2, 3).GetString());

        Assert.Equal("Юг", ws.Cell(3, 1).GetString());
        Assert.Equal(9800.00m, ws.Cell(3, 2).GetValue<decimal>());
        Assert.True(ws.Cell(3, 3).IsEmpty());
    }

    [Fact]
    public void Convert_HandlesUtf8WithBom()
    {
        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true).GetPreamble()
            .Concat(Encoding.UTF8.GetBytes(SampleCsv))
            .ToArray();

        var result = _converter.Convert(bytes, "sales_daily.csv");

        Assert.Equal("sales_daily.xlsx", result.FileName);
        using var ms = new MemoryStream(result.Content);
        using var wb = new XLWorkbook(ms);
        Assert.Equal("Точка", wb.Worksheet("Report").Cell(1, 1).GetString());
    }

    [Fact]
    public void Convert_PreservesLeadingZerosAndProtectsFormulaPrefixes()
    {
        const string csv =
            "Code,Amount,Flag,ReportDate,FormulaText\n" +
            "00123,-42.5,true,2026-12-08,=SUM(A1:B1)\n";

        var result = _converter.Convert(Encoding.UTF8.GetBytes(csv), null);

        Assert.Equal("report.xlsx", result.FileName);

        using var ms = new MemoryStream(result.Content);
        using var wb = new XLWorkbook(ms);
        var ws = wb.Worksheet("Report");

        Assert.Equal(XLDataType.Text, ws.Cell(2, 1).DataType);
        Assert.Equal("00123", ws.Cell(2, 1).GetString());

        Assert.Equal(XLDataType.Number, ws.Cell(2, 2).DataType);
        Assert.Equal(-42.5m, ws.Cell(2, 2).GetValue<decimal>());

        Assert.Equal(XLDataType.Boolean, ws.Cell(2, 3).DataType);
        Assert.True(ws.Cell(2, 3).GetBoolean());

        Assert.Equal(XLDataType.DateTime, ws.Cell(2, 4).DataType);
        Assert.Equal(new DateTime(2026, 12, 8), ws.Cell(2, 4).GetDateTime().Date);

        Assert.Equal(XLDataType.Text, ws.Cell(2, 5).DataType);
        Assert.False(ws.Cell(2, 5).HasFormula);
        Assert.Equal("=SUM(A1:B1)", ws.Cell(2, 5).GetString());
    }

    [Fact]
    public void Convert_ThrowsOnEmptyPayload()
    {
        Assert.Throws<InvalidOperationException>(() => _converter.Convert([], "empty.csv"));
    }

    [Fact]
    public void Convert_SanitizesPathTraversalAndControlCharactersInFileName()
    {
        var bytes = Encoding.UTF8.GetBytes("Col\nVal\n");
        var result = _converter.Convert(bytes, @"..\..\evil\report\r\n.csv");

        Assert.DoesNotContain("..", result.FileName, StringComparison.Ordinal);
        Assert.DoesNotContain("/", result.FileName, StringComparison.Ordinal);
        Assert.DoesNotContain("\\", result.FileName, StringComparison.Ordinal);
        Assert.EndsWith(".xlsx", result.FileName, StringComparison.Ordinal);
    }
}
