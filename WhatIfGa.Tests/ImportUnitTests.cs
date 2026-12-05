using System.IO.Compression;
using System.Security;
using System.Text;
using WhatIfGa.Core.Models;
using WhatIfGa.Core.Services;

namespace WhatIfGa.Tests;

internal static class ImportUnitTests
{
    private const string Header = "Timestamp,kWh,Temp\n";

    [UnitTest]
    public static void CsvAcceptsNormalizedAliasesAndReorderedColumns()
    {
        using var files = new TestDirectory();
        var result = ReadCsv(files, "Temperature,Usage (kWh),Start Date/Time\n-5.5,1.25,2025-01-01 00:00\n");
        Valid(result);
        TestAssert.Equal(new UsageData(new DateTime(2025, 1, 1), 1.25m, -5.5m), result.Data.Single());
    }

    [UnitTest]
    public static void CsvRejectsDuplicateNormalizedAndEmptyHeaders()
    {
        using var files = new TestDirectory();
        foreach (var header in new[] { "Timestamp,kWh,K WH", "Timestamp,,kWh", "Timestamp,kWh,kWh" })
            Invalid(ReadCsv(files, header + "\n2025-01-01 00:00,1,2\n"), "header");
    }

    [UnitTest]
    public static void CsvAcceptsTrailingEmptyColumnsWhenPhysicalWidthMatches()
    {
        using var files = new TestDirectory();
        var result = ReadCsv(files, "Timestamp,kWh,,\n2025-01-01 00:00,1,,\n");
        Valid(result);
        TestAssert.Equal(1m, result.Data.Single().KWh);
    }

    [UnitTest]
    public static void CsvRejectsExtraAndMissingFieldsWithoutReturningPartialData()
    {
        using var files = new TestDirectory();
        foreach (var badRow in new[] { "2025-01-01 01:00,2", "2025-01-01 01:00,2,50,unexpected" })
        {
            var result = ReadCsv(files, Header + "2025-01-01 00:00,1,50\n" + badRow + "\n");
            Invalid(result, "Line 3");
            TestAssert.Equal(0, result.Data.Count, "Invalid imports must not expose a usable partial history.");
        }
    }

    [UnitTest]
    public static void CsvSortsRecordsAndWarnsWithoutChangingEnergy()
    {
        using var files = new TestDirectory();
        var result = ReadCsv(files, "Timestamp,kWh\n2025-01-01 02:00,2\n2025-01-01 00:00,1\n2025-01-01 01:00,3\n");
        Valid(result);
        TestAssert.SequenceEqual(new[] { 0, 1, 2 }, result.Data.Select(row => row.Hour));
        TestAssert.Equal(6m, result.Data.Sum(row => row.KWh));
        TestAssert.True(result.Warnings.Any(warning => warning.Contains("out of order", StringComparison.OrdinalIgnoreCase)));
    }

    [UnitTest]
    public static void CsvAcceptsBoundaryUsageAndScientificNotation()
    {
        using var files = new TestDirectory();
        var result = ReadCsv(files, "Timestamp,kWh\n2025-01-01 00:00,0\n2025-01-01 01:00,100000\n2025-01-01 02:00,1.25e1\n");
        Valid(result);
        TestAssert.SequenceEqual(new[] { 0m, 100000m, 12.5m }, result.Data.Select(row => row.KWh));
    }

    [UnitTest]
    public static void CsvRejectsUsageAboveLimitAndInvalidTemperature()
    {
        using var files = new TestDirectory();
        Invalid(ReadCsv(files, Header + "2025-01-01 00:00,100000.001,60\n"), "kWh");
        foreach (var temp in new[] { "NaN", "Infinity", "not-a-temperature", "1e999" })
            Invalid(ReadCsv(files, Header + $"2025-01-01 00:00,1,{temp}\n"), "Temp");
    }

    [UnitTest]
    public static void CsvAcceptsLocalTimestampFormats()
    {
        using var files = new TestDirectory();
        foreach (var timestamp in new[] { "2025-01-01T13:00", "2025-01-01 13:00:00", "2025-01-01T13:00:00.0000000", "1/1/2025 1:00 PM" })
        {
            var result = ReadCsv(files, $"Timestamp,kWh\n{timestamp},1\n");
            Valid(result);
            TestAssert.Equal(new DateTime(2025, 1, 1, 13, 0, 0), result.Data.Single().Timestamp);
            TestAssert.Equal(DateTimeKind.Unspecified, result.Data.Single().Timestamp.Kind);
        }
    }

    [UnitTest]
    public static void CsvRejectsTimezoneSuffixesAndSubhourReadings()
    {
        using var files = new TestDirectory();
        foreach (var timestamp in new[] { "2025-01-01T00:00:00Z", "2025-01-01T00:00:00-05:00", "2025-01-01 00:30", "2025-01-01T00:00:00.0000001" })
            Invalid(ReadCsv(files, $"Timestamp,kWh\n{timestamp},1\n"));
    }

    [UnitTest]
    public static void CsvRejectsUnexpectedQuotesAndCharactersAfterClosingQuotes()
    {
        using var files = new TestDirectory();
        foreach (var row in new[] { "2025-01-01 00:00,1\"2", "\"2025-01-01 00:00\"x,1" })
            Invalid(ReadCsv(files, "Timestamp,kWh\n" + row + "\n"), "Line 2");
    }

    [UnitTest]
    public static void CsvQuotedFieldsAllowEscapedQuotesInIgnoredColumns()
    {
        using var files = new TestDirectory();
        var result = ReadCsv(files, "Timestamp,kWh,Note\n\"2025-01-01 00:00\",1,\"He said \"\"hello\"\", then left\"\n");
        Valid(result);
        TestAssert.Equal(1m, result.Data.Single().KWh);
    }

    [UnitTest]
    public static void CsvPreservesPhysicalLineNumbersAfterBlankLines()
    {
        using var files = new TestDirectory();
        Invalid(ReadCsv(files, "\nTimestamp,kWh\n\n2025-01-01 00:00,-1\n"), "Line 4");
    }

    [UnitTest]
    public static void CsvHeaderMustAppearWithinFirst32PhysicalRows()
    {
        using var files = new TestDirectory();
        Valid(ReadCsv(files, new string('\n', 31) + "Timestamp,kWh\n2025-01-01 00:00,1\n"));
        Invalid(ReadCsv(files, new string('\n', 32) + "Timestamp,kWh\n2025-01-01 00:00,1\n"), "first 32");
    }

    [UnitTest]
    public static void CsvSkipsRecognizedMetadataWithoutExposingAccountNumber()
    {
        using var files = new TestDirectory();
        const string account = "synthetic-account-123456";
        var result = ReadCsv(files, $"Disclaimer: Synthetic test data,,\nAccount Number: {account},,\n" + Header + "2025-01-01 00:00,1,50\n");
        Valid(result);
        TestAssert.True(result.Warnings.Any(warning => warning.Contains("metadata", StringComparison.OrdinalIgnoreCase)));
        TestAssert.False(string.Join(" ", result.Errors.Concat(result.Warnings)).Contains(account, StringComparison.Ordinal));
    }

    [UnitTest]
    public static void CsvRejectsOversizedRowsAndFiles()
    {
        using var files = new TestDirectory();
        Invalid(ReadCsv(files, new string('x', 65537)), "65,536");
        var path = files.File("large.csv", "");
        using (var stream = System.IO.File.OpenWrite(path)) stream.SetLength(UsageValidation.MaximumFileBytes + 1);
        Invalid(new DataManager(files.StorageDirectory).ValidateFile(path), "10 MiB");
    }

    [UnitTest]
    public static void CsvRejectsInvalidUtf8WithReadableDiagnostic()
    {
        using var files = new TestDirectory();
        var path = files.File("encoding.csv", "");
        System.IO.File.WriteAllBytes(path, [0xff, 0xff, 0xff]);
        Invalid(new DataManager(files.StorageDirectory).ValidateCsv(path), "Could not read");
    }

    [UnitTest]
    public static void CsvReportsBoundedErrorsWhenManyRowsAreInvalid()
    {
        using var files = new TestDirectory();
        var text = "Timestamp,kWh\n" + string.Concat(Enumerable.Repeat("2025-01-01 00:00,-1\n", 200));
        var result = ReadCsv(files, text);
        Invalid(result);
        TestAssert.True(result.Errors.Count <= 102, "Diagnostics must remain bounded.");
        TestAssert.True(result.Errors.Any(error => error.Contains("Further errors", StringComparison.Ordinal)));
    }

    [UnitTest]
    public static void CsvAcceptsMaximumLeapYearRecordCount()
    {
        using var files = new TestDirectory();
        var start = new DateTime(2024, 1, 1);
        var text = "Timestamp,kWh\n" + string.Concat(Enumerable.Range(0, UsageValidation.MaximumRecords)
            .Select(hour => start.AddHours(hour).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) + ",1\n"));
        var result = ReadCsv(files, text);
        Valid(result);
        TestAssert.Equal(UsageValidation.MaximumRecords, result.Data.Count);
        TestAssert.Equal(8784m, result.Data.Sum(row => row.KWh));
    }

    [UnitTest]
    public static void CsvRejectsRecordAndPhysicalRowCountOverflow()
    {
        using var files = new TestDirectory();
        var start = new DateTime(2024, 1, 1);
        var text = "Timestamp,kWh\n" + string.Concat(Enumerable.Range(0, UsageValidation.MaximumRecords + 1)
            .Select(hour => start.AddHours(hour).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) + ",1\n"));
        Invalid(ReadCsv(files, text), "hourly records");
        // The parser itself also limits rows before shared record validation is reached.
        Invalid(ReadCsv(files, "Timestamp,kWh\n" + string.Concat(Enumerable.Repeat("2025-01-01 00:00,1\n", UsageValidation.MaximumRecords + 33))), "too many rows");
    }

    [UnitTest]
    public static void FileDispatchSupportsUppercaseExtensionsAndRejectsOtherTypes()
    {
        using var files = new TestDirectory();
        var manager = new DataManager(files.StorageDirectory);
        Valid(manager.ValidateFile(files.File("DATA.CSV", "Timestamp,kWh\n2025-01-01 00:00,1\n")));
        Invalid(manager.ValidateFile(files.File("data.txt", "Timestamp,kWh\n2025-01-01 00:00,1\n")), "Unsupported");
        TestAssert.False(System.IO.File.Exists(manager.DatabasePath), "Validation must not persist history.");
    }

    [UnitTest]
    public static void XlsxReaderReturnsPhysicalRowsAndInlineRichText()
    {
        using var files = new TestDirectory();
        var rows = WorkbookFixture.Header + "<row r=\"4\"><c r=\"A4\" t=\"inlineStr\"><is><r><t>2025-01-01 </t></r><r><t>00:00</t></r><rPh><t>ignored pronunciation</t></rPh></is></c><c r=\"B4\"><v>1.25</v></c></row>";
        var path = WorkbookFixture.Create(files, rows);
        var raw = XlsxUsageReader.Read(path);
        TestAssert.Equal(4, raw[1].Number);
        TestAssert.Equal("2025-01-01 00:00", raw[1].Fields[0]);
        Valid(new DataManager(files.StorageDirectory).ValidateXlsx(path));
    }

    [UnitTest]
    public static void XlsxAllowsImplicitRowAndCellReferences()
    {
        using var files = new TestDirectory();
        var rows = "<row><c t=\"inlineStr\"><is><t>Timestamp</t></is></c><c t=\"inlineStr\"><is><t>kWh</t></is></c></row>" +
            "<row><c t=\"inlineStr\"><is><t>2025-01-01 00:00</t></is></c><c><v>1</v></c></row>";
        Valid(new DataManager(files.StorageDirectory).ValidateXlsx(WorkbookFixture.Create(files, rows)));
    }

    [UnitTest]
    public static void XlsxBuiltInDateStylesConvertEarly1900SerialsCorrectly()
    {
        using var files = new TestDirectory();
        const string styles = "<styleSheet><cellXfs><xf numFmtId=\"0\"/><xf numFmtId=\"14\"/></cellXfs></styleSheet>";
        foreach (var (serial, expected) in new[]
        {
            ("1", new DateTime(1900, 1, 1)),
            ("59", new DateTime(1900, 2, 28)),
            ("61", new DateTime(1900, 3, 1))
        })
        {
            var rows = WorkbookFixture.Header + $"<row r=\"2\"><c r=\"A2\" s=\"1\"><v>{serial}</v></c><c r=\"B2\"><v>1</v></c></row>";
            var result = new DataManager(files.StorageDirectory).ValidateXlsx(WorkbookFixture.Create(files, rows, styles: styles));
            Valid(result);
            TestAssert.Equal(expected, result.Data.Single().Timestamp);
        }
    }

    [UnitTest]
    public static void XlsxPreservesExplicitDateAndStringCellValues()
    {
        using var files = new TestDirectory();
        foreach (var type in new[] { "d", "str" })
        {
            var rows = WorkbookFixture.Header + $"<row r=\"2\"><c r=\"A2\" t=\"{type}\"><v>2025-01-01T13:00:00</v></c><c r=\"B2\"><v>1</v></c></row>";
            var result = new DataManager(files.StorageDirectory).ValidateXlsx(WorkbookFixture.Create(files, rows));
            Valid(result);
            TestAssert.Equal(new DateTime(2025, 1, 1, 13, 0, 0), result.Data.Single().Timestamp);
        }
    }

    [UnitTest]
    public static void XlsxRejectsInvalidRowAndCellReferences()
    {
        using var files = new TestDirectory();
        foreach (var row in new[]
        {
            "<row r=\"1\"><c r=\"A1\"><v>1</v></c></row>",
            "<row r=\"2\"><c r=\"A3\"><v>1</v></c></row>",
            "<row r=\"2\"><c r=\"B2\"><v>1</v></c><c r=\"A2\"><v>1</v></c></row>",
            "<row r=\"2\"><c r=\"BM2\"><v>1</v></c></row>",
            "<row r=\"2\"><c r=\"a2\"><v>1</v></c></row>",
            "<row r=\"1048577\"><c r=\"A1048577\"><v>1</v></c></row>"
        })
            Invalid(new DataManager(files.StorageDirectory).ValidateXlsx(WorkbookFixture.Create(files, WorkbookFixture.Header + row)));
    }

    [UnitTest]
    public static void XlsxRejectsBooleanUnknownCellTypesAndInvalidStyles()
    {
        using var files = new TestDirectory();
        foreach (var cell in new[] { "<c r=\"B2\" t=\"b\"><v>1</v></c>", "<c r=\"B2\" t=\"unknown\"><v>1</v></c>", "<c r=\"B2\" s=\"999\"><v>1</v></c>", "<c r=\"B2\" s=\"-1\"><v>1</v></c>" })
        {
            var rows = WorkbookFixture.Header + "<row r=\"2\">" + WorkbookFixture.Inline("A2", "2025-01-01 00:00") + cell + "</row>";
            Invalid(new DataManager(files.StorageDirectory).ValidateXlsx(WorkbookFixture.Create(files, rows)), "Worksheet row 2");
        }
    }

    [UnitTest]
    public static void XlsxRejectsHiddenOnlyWorksheetAndMissingRequiredParts()
    {
        using var files = new TestDirectory();
        Invalid(new DataManager(files.StorageDirectory).ValidateXlsx(WorkbookFixture.Create(files, WorkbookFixture.ValidRows, state: "hidden")), "No visible worksheet");
        var path = Path.Combine(files.Root, "empty.xlsx");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create)) zip.CreateEntry("unrelated.xml");
        Invalid(new DataManager(files.StorageDirectory).ValidateXlsx(path), "required workbook package part");
    }

    [UnitTest]
    public static void XlsxRejectsDuplicatePackagePartsAndRelationships()
    {
        using var files = new TestDirectory();
        var path = WorkbookFixture.Create(files, WorkbookFixture.ValidRows);
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update)) zip.CreateEntry("xl/workbook.xml");
        Invalid(new DataManager(files.StorageDirectory).ValidateXlsx(path), "duplicate package parts");
        var duplicateRelation = "<Relationship Id=\"sheet\" Type=\"test/worksheet\" Target=\"worksheets/usage.xml\"/>";
        Invalid(new DataManager(files.StorageDirectory).ValidateXlsx(WorkbookFixture.Create(files, WorkbookFixture.ValidRows, extraRelationships: duplicateRelation)), "duplicate relationships");
    }

    [UnitTest]
    public static void XlsxRejectsExternalAndEscapingPackagePaths()
    {
        using var files = new TestDirectory();
        foreach (var target in new[] { "https://example.invalid/usage.xml", "../../outside.xml", "worksheets/usage.xml?query=1", "worksheets/usage.xml#fragment", "..%2f..%2foutside.xml" })
            Invalid(new DataManager(files.StorageDirectory).ValidateXlsx(WorkbookFixture.Create(files, WorkbookFixture.ValidRows, target: target)), "package path");
    }

    [UnitTest]
    public static void XlsxRejectsDtdDeclarations()
    {
        using var files = new TestDirectory();
        var path = WorkbookFixture.Create(files, WorkbookFixture.ValidRows);
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
        {
            zip.GetEntry("xl/workbook.xml")!.Delete();
            using var writer = new StreamWriter(zip.CreateEntry("xl/workbook.xml").Open());
            writer.Write("<!DOCTYPE workbook [<!ENTITY x 'forbidden'>]><workbook>&x;</workbook>");
        }
        Invalid(new DataManager(files.StorageDirectory).ValidateXlsx(path), "Could not read");
    }

    [UnitTest]
    public static void XlsxCancellationIsObservedBeforeReadingMissingFile()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        TestAssert.Throws<OperationCanceledException>(() => XlsxUsageReader.Read("does-not-exist.xlsx", cancellation.Token));
    }

    [UnitTest]
    public static void BillHistoryAcceptsTrimmedCaseInsensitiveHeadersAndDescriptions()
    {
        using var files = new TestDirectory();
        var result = BillHistoryImporter.Read(files.File("bills.CSV", " Description , DATE ,Other\n bIlL ,2025-01-10,x\n BILL ,2/10/2025,y\n"));
        TestAssert.Equal(2, result.BillDateCount);
        TestAssert.Equal(new DateOnly(2025, 1, 10), result.OldestBillDate);
        TestAssert.Equal(new BillingPeriod(new DateOnly(2025, 1, 10), new DateOnly(2025, 2, 10), new DateOnly(2025, 2, 1)), result.Periods.Single());
    }

    [UnitTest]
    public static void BillHistoryRejectsMissingOrDuplicateHeaders()
    {
        using var files = new TestDirectory();
        foreach (var header in new[] { "Date,Date,Description", "Date,Description,Description", "Date,Amount", "Description" })
            TestAssert.Throws<InvalidDataException>(() => BillHistoryImporter.Read(files.File(Guid.NewGuid() + ".csv", header + "\n")));
    }

    [UnitTest]
    public static void BillHistoryIgnoresInvalidPaymentDatesButReportsInvalidBillLine()
    {
        using var files = new TestDirectory();
        var good = BillHistoryImporter.Read(files.File("payments.csv", "Date,Description\ninvalid,Payment\n2025-01-01,Bill\n2025-02-01,Bill\n"));
        TestAssert.Equal(1, good.IgnoredTransactionCount);
        var error = TestAssert.Throws<InvalidDataException>(() => BillHistoryImporter.Read(files.File("bad-bill.csv", "\nDate,Description\n2025-01-01,Bill\ninvalid,Bill\n")));
        TestAssert.True(error.Message.Contains("Line 4", StringComparison.Ordinal));
    }

    [UnitTest]
    public static void BillHistoryRejectsTimeBearingCsvDatesAndUnsupportedFiles()
    {
        using var files = new TestDirectory();
        TestAssert.Throws<InvalidDataException>(() => BillHistoryImporter.Read(files.File("times.csv", "Date,Description\n2025-01-01 00:00:00,Bill\n2025-02-01,Bill\n")));
        TestAssert.Throws<InvalidDataException>(() => BillHistoryImporter.Read(files.File("bills.xls", "")));
        TestAssert.Throws<ArgumentException>(() => BillHistoryImporter.Read(" "));
    }

    [UnitTest]
    public static void BillHistoryCancellationPrecedesFileAccess()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        TestAssert.Throws<OperationCanceledException>(() => BillHistoryImporter.Read("missing.csv", cancellation.Token));
    }

    private static CsvValidationResult ReadCsv(TestDirectory files, string contents)
        => new DataManager(files.StorageDirectory).ValidateCsv(files.File(Guid.NewGuid() + ".csv", contents));

    private static void Valid(CsvValidationResult result)
        => TestAssert.True(result.IsValid, string.Join("; ", result.Errors));

    private static void Invalid(CsvValidationResult result, string? diagnostic = null)
    {
        TestAssert.False(result.IsValid, "Invalid input was accepted.");
        TestAssert.True(result.Errors.Count > 0, "Rejected input needs an explanatory error.");
        TestAssert.Equal(0, result.Data.Count);
        if (diagnostic is not null)
            TestAssert.True(result.Errors.Any(error => error.Contains(diagnostic, StringComparison.OrdinalIgnoreCase)), string.Join("; ", result.Errors));
    }
}

internal static class WorkbookFixture
{
    internal static string Header => "<row r=\"1\">" + Inline("A1", "Timestamp") + Inline("B1", "kWh") + "</row>";
    internal static string ValidRows => Header + "<row r=\"2\">" + Inline("A2", "2025-01-01 00:00") + "<c r=\"B2\"><v>1</v></c></row>";
    internal static string Inline(string address, string value)
        => $"<c r=\"{address}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{SecurityElement.Escape(value)}</t></is></c>";

    internal static string Create(TestDirectory files, string rows, string? state = null, string target = "worksheets/usage.xml", string extraRelationships = "", string? styles = null)
    {
        var path = Path.Combine(files.Root, Guid.NewGuid() + ".xlsx");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        const string main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string relationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        Add("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/><Override PartName=\"/xl/worksheets/usage.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/></Types>");
        Add("_rels/.rels", $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"office\" Type=\"{relationships}/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
        Add("xl/workbook.xml", $"<workbook xmlns=\"{main}\" xmlns:r=\"{relationships}\"><sheets><sheet name=\"Usage\" sheetId=\"1\" r:id=\"sheet\"{(state is null ? "" : $" state=\"{state}\"")}/></sheets></workbook>");
        Add("xl/_rels/workbook.xml.rels", $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"sheet\" Type=\"{relationships}/worksheet\" Target=\"{SecurityElement.Escape(target)}\"/>{(styles is null ? "" : $"<Relationship Id=\"styles\" Type=\"{relationships}/styles\" Target=\"styles.xml\"/>")}{extraRelationships}</Relationships>");
        Add("xl/worksheets/usage.xml", $"<worksheet xmlns=\"{main}\"><sheetData>{rows}</sheetData></worksheet>");
        if (styles is not null) Add("xl/styles.xml", styles);
        return path;

        void Add(string name, string contents)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
            writer.Write(contents);
        }
    }
}
