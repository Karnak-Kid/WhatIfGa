using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;
using WhatIfGa.Core.Models;
using WhatIfGa.Core.Services;

namespace WhatIfGa.Tests;

internal static class ImportFixTests
{
    [UnitTest]
    public static void EverySemanticAliasGroupRejectsMultipleHeadersWithUsefulDiagnostics()
    {
        using var files = new TestDirectory();
        foreach (var (header, role) in new[]
        {
            ("Timestamp,DateTime,kWh", "timestamp"),
            ("Start Date/Time,Timestamp,kWh", "timestamp"),
            ("Timestamp,Usage (kWh),kWh", "kWh"),
            ("Timestamp,kWh,Temperature,Temp", "temperature")
        })
        {
            var result = new DataManager(files.StorageDirectory).ValidateCsv(
                files.File(Guid.NewGuid() + ".csv", header + "\n"));
            TestAssert.False(result.IsValid);
            TestAssert.Equal(0, result.Data.Count);
            TestAssert.True(result.Errors.Any(error => error.Contains("Line 1", StringComparison.Ordinal) &&
                error.Contains("multiple", StringComparison.OrdinalIgnoreCase) &&
                error.Contains(role, StringComparison.OrdinalIgnoreCase)), string.Join("; ", result.Errors));
        }
    }

    [UnitTest]
    public static void RepeatedSemanticAliasesAreAmbiguousEvenWhenTheirValuesMatch()
    {
        using var files = new TestDirectory();
        var path = files.File("same-values.csv", "Timestamp,kWh,Usage (kWh)\n2025-01-01 00:00,1.25,1.25\n");
        var result = new DataManager(files.StorageDirectory).ValidateCsv(path);
        TestAssert.False(result.IsValid, "Header ambiguity must not depend on which data rows are present.");
        TestAssert.True(result.Errors.Any(error => error.Contains("multiple", StringComparison.OrdinalIgnoreCase)));
    }

    [UnitTest]
    public static void TimestampColumnsCannotCompeteWithHourOrDateComponents()
    {
        using var files = new TestDirectory();
        foreach (var header in new[]
        {
            "Timestamp,Hour,kWh",
            "DateTime,Year,Month,Day,Hour,kWh",
            "Year,Start Date/Time,kWh",
            "Month,Timestamp,kWh",
            "Timestamp,Day,kWh"
        })
        {
            var result = new DataManager(files.StorageDirectory).ValidateCsv(
                files.File(Guid.NewGuid() + ".csv", header + "\n"));
            TestAssert.False(result.IsValid);
            TestAssert.True(result.Errors.Any(error => error.Contains("multiple timestamp layouts", StringComparison.OrdinalIgnoreCase)),
                string.Join("; ", result.Errors));
        }
    }

    [UnitTest]
    public static void SupportedLayoutsStillAcceptReorderedColumnsAndUnrelatedExtras()
    {
        using var files = new TestDirectory();
        foreach (var csv in new[]
        {
            "Meter,DateTime,Usage (kWh),Temperature,Note\nmeter,2025-01-02 13:00,1.25,5,memo\n",
            "Note,Hour,kWh,Temp\nmemo,2025-01-02 13:00,1.25,5\n",
            "Meter,Year,Month,Day,Hour,Usage (kWh),Temperature,Note\nmeter,2025,1,2,13,1.25,5,memo\n"
        })
        {
            var result = new DataManager(files.StorageDirectory).ValidateCsv(files.File(Guid.NewGuid() + ".csv", csv));
            TestAssert.True(result.IsValid, string.Join("; ", result.Errors));
            TestAssert.Equal(new UsageData(new DateTime(2025, 1, 2, 13, 0, 0), 1.25m, 5m), result.Data.Single());
        }
    }

    [UnitTest]
    public static void WorkbookTemperatureAliasesAndCompetingLayoutsUseSharedHeaderValidation()
    {
        using var files = new TestDirectory();
        foreach (var fields in new[]
        {
            new[] { "Timestamp", "kWh", "Temp", "Temperature" },
            new[] { "Timestamp", "Hour", "kWh" }
        })
        {
            var rows = "<row r=\"1\">" + string.Concat(fields.Select((field, column) =>
                WorkbookFixture.Inline($"{(char)('A' + column)}1", field))) + "</row>";
            var result = new DataManager(files.StorageDirectory).ValidateXlsx(WorkbookFixture.Create(files, rows));
            TestAssert.False(result.IsValid);
            TestAssert.True(result.Errors.Any(error => error.Contains("Row 1", StringComparison.Ordinal) &&
                error.Contains("multiple", StringComparison.OrdinalIgnoreCase)), string.Join("; ", result.Errors));
        }
    }

    [UnitTest]
    public static void ImplicitDateStyleZeroHonorsBothWorkbookDateSystems()
    {
        using var files = new TestDirectory();
        const string styles = "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><cellXfs count=\"2\"><xf numFmtId=\"14\"/><xf numFmtId=\"0\"/></cellXfs></styleSheet>";
        var expected = new DateTime(2025, 1, 1);
        foreach (var date1904 in new[] { false, true })
        {
            var serial = (expected.ToOADate() - (date1904 ? 1462d : 0d)).ToString("R", CultureInfo.InvariantCulture);
            var rows = WorkbookFixture.Header + $"<row r=\"2\"><c r=\"A2\"><v>{serial}</v></c><c r=\"B2\" s=\"1\"><v>1.25</v></c></row>";
            var path = WorkbookFixture.Create(files, rows, styles: styles);
            if (date1904)
            {
                using var zip = ZipFile.Open(path, ZipArchiveMode.Update);
                var entry = zip.GetEntry("xl/workbook.xml")!;
                XDocument workbook;
                using (var stream = entry.Open()) workbook = XDocument.Load(stream);
                workbook.Root!.AddFirst(new XElement(workbook.Root.Name.Namespace + "workbookPr", new XAttribute("date1904", "1")));
                entry.Delete();
                using var output = zip.CreateEntry("xl/workbook.xml").Open();
                workbook.Save(output);
            }
            var result = new DataManager(files.StorageDirectory).ValidateXlsx(path);
            TestAssert.True(result.IsValid, string.Join("; ", result.Errors));
            TestAssert.Equal(new UsageData(expected, 1.25m), result.Data.Single());
        }
    }

    [UnitTest]
    public static void ImplicitGeneralStyleAndAbsentStylesLeaveUsageNumeric()
    {
        using var files = new TestDirectory();
        const string generalStyles = "<styleSheet><cellXfs><xf numFmtId=\"0\"/></cellXfs></styleSheet>";
        foreach (var styles in new string?[] { null, generalStyles })
        {
            var result = new DataManager(files.StorageDirectory).ValidateXlsx(
                WorkbookFixture.Create(files, WorkbookFixture.ValidRows, styles: styles));
            TestAssert.True(result.IsValid, string.Join("; ", result.Errors));
            TestAssert.Equal(1m, result.Data.Single().KWh);
        }
    }

    [UnitTest]
    public static void ExplicitStyleReferencesStillRequireAnExistingStyleEntry()
    {
        using var files = new TestDirectory();
        const string generalStyles = "<styleSheet><cellXfs><xf numFmtId=\"0\"/></cellXfs></styleSheet>";
        foreach (var (styles, style) in new (string? Styles, int Style)[] { (null, 0), (generalStyles, 1) })
        {
            var rows = WorkbookFixture.ValidRows.Replace("r=\"B2\">", $"r=\"B2\" s=\"{style}\">", StringComparison.Ordinal);
            var result = new DataManager(files.StorageDirectory).ValidateXlsx(WorkbookFixture.Create(files, rows, styles: styles));
            TestAssert.False(result.IsValid);
            TestAssert.True(result.Errors.Any(error => error.Contains("invalid cell style reference", StringComparison.OrdinalIgnoreCase)),
                string.Join("; ", result.Errors));
        }
    }

    [UnitTest]
    public static void BillHistoryMissingOrBlankDescriptionReportsItsPhysicalLine()
    {
        using var files = new TestDirectory();
        foreach (var malformed in new[] { "2025-02-01", "2025-02-01,", "2025-02-01,   " })
        {
            var path = files.File(Guid.NewGuid() + ".csv",
                "\nDate,Description\n2025-01-01,Bill\n\n" + malformed + "\n2025-03-01,Bill\n");
            var error = TestAssert.Throws<InvalidDataException>(() => BillHistoryImporter.Read(path));
            TestAssert.True(error.Message.Contains("Line 5", StringComparison.Ordinal), error.Message);
            TestAssert.True(error.Message.Contains("Description", StringComparison.Ordinal), error.Message);
        }
    }

    [UnitTest]
    public static void BillHistoryRejectsMissingDescriptionInReorderedColumns()
    {
        using var files = new TestDirectory();
        var path = files.File("reordered.csv", "Description,Date\nBill,2025-01-01\n,2025-02-01\nBill,2025-03-01\n");
        var error = TestAssert.Throws<InvalidDataException>(() => BillHistoryImporter.Read(path));
        TestAssert.True(error.Message.Contains("Line 3", StringComparison.Ordinal), error.Message);
        TestAssert.True(error.Message.Contains("Description", StringComparison.Ordinal), error.Message);
    }

    [UnitTest]
    public static void WorkbookBillHistoryMissingDescriptionReportsWorksheetRow()
    {
        using var files = new TestDirectory();
        var rows = "<row r=\"1\">" + WorkbookFixture.Inline("A1", "Date") + WorkbookFixture.Inline("B1", "Description") + "</row>" +
            "<row r=\"2\">" + WorkbookFixture.Inline("A2", "2025-01-01") + WorkbookFixture.Inline("B2", "Bill") + "</row>" +
            "<row r=\"4\">" + WorkbookFixture.Inline("A4", "2025-02-01") + "</row>" +
            "<row r=\"5\">" + WorkbookFixture.Inline("A5", "2025-03-01") + WorkbookFixture.Inline("B5", "Bill") + "</row>";
        var error = TestAssert.Throws<InvalidDataException>(() => BillHistoryImporter.Read(WorkbookFixture.Create(files, rows)));
        TestAssert.True(error.Message.Contains("Worksheet row 4", StringComparison.Ordinal), error.Message);
        TestAssert.True(error.Message.Contains("Description", StringComparison.Ordinal), error.Message);
    }

    [UnitTest]
    public static void BillHistoryStillIgnoresBlankSeparatorsAndNonBillTransactionDates()
    {
        using var files = new TestDirectory();
        var path = files.File("transactions.csv", "Date,Description\n2025-01-01,Bill\n\n,\ninvalid,Payment\n,Adjustment\n2025-02-01,Bill\n");
        var result = BillHistoryImporter.Read(path);
        TestAssert.Equal(1, result.Periods.Count);
        TestAssert.Equal(2, result.IgnoredTransactionCount);
        TestAssert.Equal(new DateOnly(2025, 1, 1), result.Periods.Single().Start);
        TestAssert.Equal(new DateOnly(2025, 2, 1), result.Periods.Single().End);
    }
}
