using System.Text;
using WhatIfGa.Core.Models;
using WhatIfGa.Core.Services;

namespace WhatIfGa.Tests;

/// <summary>Additional behavioral checks for ambiguous input and incomplete persisted history.</summary>
internal static class ImportBehaviorTests
{
    [UnitTest]
    public static async Task SavedUsageRequiresExplicitKWhRatherThanInventingZero()
    {
        using var files = new TestDirectory();
        var manager = new DataManager(files.StorageDirectory);
        Directory.CreateDirectory(files.StorageDirectory);
        await File.WriteAllTextAsync(manager.DatabasePath,
            "{\"schemaVersion\":1,\"records\":[{\"timestamp\":\"2025-01-01T00:00:00\"}]}");

        await TestAssert.ThrowsAsync<InvalidDataException>(() => manager.LoadAsync(),
            "An incomplete saved reading must not silently become a zero-kWh reading.");
    }

    [UnitTest]
    public static async Task SavedUsageRequiresExplicitTimestampRatherThanInventingYearOne()
    {
        using var files = new TestDirectory();
        var manager = new DataManager(files.StorageDirectory);
        Directory.CreateDirectory(files.StorageDirectory);
        await File.WriteAllTextAsync(manager.DatabasePath,
            "{\"schemaVersion\":1,\"records\":[{\"kWh\":1.25}]}");

        await TestAssert.ThrowsAsync<InvalidDataException>(() => manager.LoadAsync(),
            "An incomplete saved reading must not silently receive the default DateTime timestamp.");
    }

    [UnitTest]
    public static async Task ExplicitZeroConsumptionStillRoundTripsCorrectly()
    {
        using var files = new TestDirectory();
        var manager = new DataManager(files.StorageDirectory);
        var reading = new UsageData(new DateTime(2025, 1, 1), 0m);
        await manager.SaveAsync([reading]);

        TestAssert.SequenceEqual(new[] { reading }, await manager.LoadAsync());
    }

    [UnitTest]
    public static void CsvRejectsConflictingUsageAliasesInsteadOfDroppingAColumn()
    {
        using var files = new TestDirectory();
        var path = files.File("ambiguous-usage.csv",
            "Timestamp,kWh,Usage (kWh)\n2025-01-01 00:00,1,50\n");
        var result = new DataManager(files.StorageDirectory).ValidateCsv(path);

        TestAssert.False(result.IsValid,
            "Both kWh and Usage (kWh) identify consumption; conflicting supported columns need an ambiguity error.");
    }

    [UnitTest]
    public static void CsvRejectsConflictingTimestampAliasesInsteadOfDroppingAColumn()
    {
        using var files = new TestDirectory();
        var path = files.File("ambiguous-timestamps.csv",
            "Timestamp,DateTime,kWh\n2025-01-01 00:00,2025-06-01 17:00,1\n");
        var result = new DataManager(files.StorageDirectory).ValidateCsv(path);

        TestAssert.False(result.IsValid,
            "Conflicting supported timestamp columns must not silently assign energy to whichever column comes first.");
    }

    [UnitTest]
    public static void CsvAcceptsEachSupportedAliasWhenUnambiguous()
    {
        using var files = new TestDirectory();
        var manager = new DataManager(files.StorageDirectory);
        foreach (var header in new[] { "Timestamp,kWh", "DateTime,Usage (kWh)", "Start Date/Time,kWh" })
        {
            var result = manager.ValidateCsv(files.File(Guid.NewGuid() + ".csv", header + "\n2025-01-01 00:00,1.25\n"));
            TestAssert.True(result.IsValid, string.Join("; ", result.Errors));
            TestAssert.Equal(new UsageData(new DateTime(2025, 1, 1), 1.25m), result.Data.Single());
        }
    }

    [UnitTest]
    public static void XlsxRejectsConflictingUsageAliasesInsteadOfDroppingAColumn()
    {
        using var files = new TestDirectory();
        var rows = "<row r=\"1\">" + WorkbookFixture.Inline("A1", "Timestamp") +
            WorkbookFixture.Inline("B1", "kWh") + WorkbookFixture.Inline("C1", "Usage (kWh)") + "</row>" +
            "<row r=\"2\">" + WorkbookFixture.Inline("A2", "2025-01-01 00:00") +
            "<c r=\"B2\"><v>1</v></c><c r=\"C2\"><v>50</v></c></row>";
        var path = WorkbookFixture.Create(files, rows);
        var result = new DataManager(files.StorageDirectory).ValidateXlsx(path);

        TestAssert.False(result.IsValid,
            "The shared workbook schema must reject conflicting supported consumption columns.");
    }

    [UnitTest]
    public static void XlsxUsesDateStyleZeroWhenTheCellOmitsItsOptionalStyleAttribute()
    {
        using var files = new TestDirectory();
        const string styles = "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><cellXfs count=\"2\"><xf numFmtId=\"14\"/><xf numFmtId=\"0\"/></cellXfs></styleSheet>";
        var expected = new DateTime(2025, 1, 1);
        var serial = expected.ToOADate().ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        var rows = WorkbookFixture.Header + $"<row r=\"2\"><c r=\"A2\"><v>{serial}</v></c><c r=\"B2\" s=\"1\"><v>1.25</v></c></row>";
        var explicitStyleRows = rows.Replace("r=\"A2\">", "r=\"A2\" s=\"0\">", StringComparison.Ordinal);
        var explicitStyleResult = new DataManager(files.StorageDirectory).ValidateXlsx(
            WorkbookFixture.Create(files, explicitStyleRows, styles: styles));
        TestAssert.True(explicitStyleResult.IsValid, string.Join("; ", explicitStyleResult.Errors));
        TestAssert.Equal(new UsageData(expected, 1.25m), explicitStyleResult.Data.Single());
        var path = WorkbookFixture.Create(files, rows, styles: styles);
        var result = new DataManager(files.StorageDirectory).ValidateXlsx(path);

        TestAssert.True(result.IsValid,
            "An absent cell style attribute selects the default style zero: " + string.Join("; ", result.Errors));
        TestAssert.Equal(new UsageData(expected, 1.25m), result.Data.Single());
    }

    [UnitTest]
    public static void BillHistoryRejectsTruncatedRowsInsteadOfSilentlyJoiningPeriods()
    {
        using var files = new TestDirectory();
        var path = files.File("truncated-bill-history.csv",
            "Date,Description\n2025-01-01,Bill\n2025-02-01\n2025-03-01,Bill\n");

        TestAssert.Throws<InvalidDataException>(() => BillHistoryImporter.Read(path),
            "A row missing the required Description field must not be treated as a known non-Bill transaction.");
    }

    [UnitTest]
    public static void Utf8BomDoesNotPreventUsageOrBillHistoryHeaderRecognition()
    {
        using var files = new TestDirectory();
        var usagePath = files.File("bom-usage.csv", "");
        var historyPath = files.File("bom-history.csv", "");
        File.WriteAllText(usagePath, "Timestamp,kWh\n2025-01-01 00:00,1.25\n", new UTF8Encoding(true));
        File.WriteAllText(historyPath, "Date,Description\n2025-01-01,Bill\n2025-02-01,Bill\n", new UTF8Encoding(true));

        var usage = new DataManager(files.StorageDirectory).ValidateCsv(usagePath);
        TestAssert.True(usage.IsValid, string.Join("; ", usage.Errors));
        TestAssert.Equal(1.25m, usage.Data.Single().KWh);
        TestAssert.Equal(1, BillHistoryImporter.Read(historyPath).Periods.Count);
    }
}
