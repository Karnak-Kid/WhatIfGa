using WhatIfGa.Core.Models;
using WhatIfGa.Core.Services;

namespace WhatIfGa.Tests;

internal static class StorageUnitTests
{
    private static UsageData Reading(int hour = 0, decimal kwh = 1m) => new(new DateTime(2025, 1, 1, hour, 0, 0), kwh);

    [UnitTest]
    public static async Task MissingUsageStoreLoadsEmptyWithoutCreatingFiles()
    {
        using var files = new TestDirectory();
        var manager = new DataManager(files.StorageDirectory);
        TestAssert.Equal(0, (await manager.LoadAsync()).Count);
        TestAssert.False(File.Exists(manager.DatabasePath));
    }

    [UnitTest]
    public static async Task UsageStoreSortsSnapshotAndLeavesInputUnchanged()
    {
        using var files = new TestDirectory();
        var manager = new DataManager(files.StorageDirectory);
        UsageData[] input = [Reading(2, 2m), Reading(0, 1m), Reading(1, 3m)];
        await manager.SaveAsync(input);
        TestAssert.SequenceEqual(new[] { 0, 1, 2 }, (await manager.LoadAsync()).Select(row => row.Hour));
        TestAssert.SequenceEqual(new[] { 2, 0, 1 }, input.Select(row => row.Hour));
        TestAssert.Equal(0, Directory.GetFiles(files.StorageDirectory, "*.tmp").Length);
    }

    [UnitTest]
    public static async Task InvalidUsageSavePreservesExistingSnapshot()
    {
        using var files = new TestDirectory();
        var manager = new DataManager(files.StorageDirectory);
        await manager.SaveAsync([Reading()]);
        var before = await File.ReadAllTextAsync(manager.DatabasePath);
        foreach (IReadOnlyList<UsageData> invalid in new IReadOnlyList<UsageData>[] { [], [Reading(0, -1m)], [Reading(), Reading()] })
            await TestAssert.ThrowsAsync<InvalidDataException>(() => manager.SaveAsync(invalid));
        TestAssert.Equal(before, await File.ReadAllTextAsync(manager.DatabasePath));
    }

    [UnitTest]
    public static async Task NullUsageRecordSaveReportsValidationError()
    {
        using var files = new TestDirectory();
        var manager = new DataManager(files.StorageDirectory);
        // UsageValidation explicitly diagnoses null records; saving invalid history should use that validation.
        await TestAssert.ThrowsAsync<InvalidDataException>(() => manager.SaveAsync([Reading(), null!]));
    }

    [UnitTest]
    public static async Task UsageStoreRejectsNullInputAndPreCancelledOperations()
    {
        using var files = new TestDirectory();
        var manager = new DataManager(files.StorageDirectory);
        await TestAssert.ThrowsAsync<ArgumentNullException>(() => manager.SaveAsync(null!));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await TestAssert.ThrowsAsync<OperationCanceledException>(() => manager.LoadAsync(cancellation.Token));
        await TestAssert.ThrowsAsync<OperationCanceledException>(() => manager.SaveAsync([Reading()], cancellation.Token));
        TestAssert.False(File.Exists(manager.DatabasePath));
    }

    [UnitTest]
    public static async Task UsageStoreRejectsNullRecordsAndIncompleteEnvelopeOnLoad()
    {
        using var files = new TestDirectory();
        var manager = new DataManager(files.StorageDirectory);
        Directory.CreateDirectory(files.StorageDirectory);
        foreach (var json in new[] { "null", "{}", "{\"schemaVersion\":1}", "{\"schemaVersion\":1,\"records\":[]}", "{\"schemaVersion\":1,\"records\":[null]}" })
        {
            await File.WriteAllTextAsync(manager.DatabasePath, json);
            await TestAssert.ThrowsAsync<InvalidDataException>(() => manager.LoadAsync());
        }
    }

    [UnitTest]
    public static async Task UsageStoreRejectsTimezoneAndSubhourPersistedReadings()
    {
        using var files = new TestDirectory();
        var manager = new DataManager(files.StorageDirectory);
        Directory.CreateDirectory(files.StorageDirectory);
        foreach (var timestamp in new[] { "2025-01-01T00:00:00Z", "2025-01-01T00:30:00" })
        {
            await File.WriteAllTextAsync(manager.DatabasePath, $"{{\"schemaVersion\":1,\"records\":[{{\"timestamp\":\"{timestamp}\",\"kWh\":1}}]}}");
            await TestAssert.ThrowsAsync<InvalidDataException>(() => manager.LoadAsync());
        }
    }

    [UnitTest]
    public static async Task UsageStoreRejectsOversizedSnapshotBeforeJsonParsing()
    {
        using var files = new TestDirectory();
        var manager = new DataManager(files.StorageDirectory);
        Directory.CreateDirectory(files.StorageDirectory);
        using (var stream = File.Create(manager.DatabasePath)) stream.SetLength(UsageValidation.MaximumFileBytes + 1);
        var error = await TestAssert.ThrowsAsync<InvalidDataException>(() => manager.LoadAsync());
        TestAssert.True(error.Message.Contains("10 MiB", StringComparison.Ordinal));
    }

    [UnitTest]
    public static async Task ConcurrentUsageSavesLeaveOneCompleteSnapshot()
    {
        using var files = new TestDirectory();
        var manager = new DataManager(files.StorageDirectory);
        var first = new[] { Reading(0, 1m), Reading(1, 2m) };
        var second = new[] { Reading(0, 7m), Reading(1, 8m), Reading(2, 9m) };
        await Task.WhenAll(manager.SaveAsync(first), manager.SaveAsync(second));
        var loaded = await manager.LoadAsync();
        TestAssert.True(loaded.SequenceEqual(first) || loaded.SequenceEqual(second));
        TestAssert.Equal(0, Directory.GetFiles(files.StorageDirectory, "*.tmp").Length);
    }

    [UnitTest]
    public static async Task FileImportPersistsOnlyValidatedNormalizedRecords()
    {
        using var files = new TestDirectory();
        var manager = new DataManager(files.StorageDirectory);
        var path = files.File("import.csv", "Timestamp,kWh\n2025-01-01 01:00,2\n2025-01-01 00:00,1\n");
        var imported = await manager.ImportFileAsync(path);
        TestAssert.True(imported.IsValid, string.Join("; ", imported.Errors));
        TestAssert.SequenceEqual(imported.Data, await manager.LoadAsync());
        var before = await File.ReadAllTextAsync(manager.DatabasePath);
        var rejected = await manager.ImportFileAsync(files.File("unsupported.txt", "anything"));
        TestAssert.False(rejected.IsValid);
        TestAssert.Equal(before, await File.ReadAllTextAsync(manager.DatabasePath));
    }

    [UnitTest]
    public static async Task BillingStoreMissingFileLoadsDefaultWithoutWriting()
    {
        using var files = new TestDirectory();
        var store = new BillingScheduleStore(files.StorageDirectory);
        TestAssert.Equal(BillingSchedule.Default, await store.LoadAsync(CancellationToken.None));
        TestAssert.False(File.Exists(Path.Combine(files.StorageDirectory, "billing-schedule.json")));
    }

    [UnitTest]
    public static async Task BillingStoreRoundTripsEstimatedAndActualSchedules()
    {
        using var files = new TestDirectory();
        var store = new BillingScheduleStore(files.StorageDirectory);
        BillingPeriod[] periods =
        [
            new(new DateOnly(2025, 2, 10), new DateOnly(2025, 3, 10), new DateOnly(2025, 3, 1)),
            new(new DateOnly(2025, 1, 10), new DateOnly(2025, 2, 10), new DateOnly(2025, 2, 1))
        ];
        foreach (var schedule in new[] { new BillingSchedule(BillingMode.Estimated, 31, []), new BillingSchedule(BillingMode.Actual, 1, periods) })
        {
            await store.SaveAsync(schedule, CancellationToken.None);
            var loaded = await store.LoadAsync(CancellationToken.None);
            TestAssert.Equal(schedule.Mode, loaded.Mode);
            TestAssert.Equal(schedule.ClosingDay, loaded.ClosingDay);
            TestAssert.SequenceEqual(schedule.Periods.OrderBy(period => period.Start), loaded.Periods);
        }
        TestAssert.Equal(0, Directory.GetFiles(files.StorageDirectory, "*.tmp").Length);
    }

    [UnitTest]
    public static async Task BillingStoreRejectsMalformedUnsupportedAndOversizedSnapshots()
    {
        using var files = new TestDirectory();
        var store = new BillingScheduleStore(files.StorageDirectory);
        Directory.CreateDirectory(files.StorageDirectory);
        var path = Path.Combine(files.StorageDirectory, "billing-schedule.json");
        foreach (var json in new[] { "{broken", "null", "{}", "{\"Version\":99,\"Schedule\":null}", "{\"Version\":1,\"Schedule\":null}" })
        {
            await File.WriteAllTextAsync(path, json);
            await TestAssert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync(CancellationToken.None));
        }
        using (var stream = File.Create(path)) stream.SetLength(65537);
        await TestAssert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync(CancellationToken.None));
    }

    [UnitTest]
    public static async Task BillingStoreInvalidOrCancelledSavePreservesPreviousSchedule()
    {
        using var files = new TestDirectory();
        var store = new BillingScheduleStore(files.StorageDirectory);
        await store.SaveAsync(new BillingSchedule(BillingMode.Estimated, 15, []), CancellationToken.None);
        var path = Path.Combine(files.StorageDirectory, "billing-schedule.json");
        var before = await File.ReadAllTextAsync(path);
        await TestAssert.ThrowsAsync<ArgumentException>(() => store.SaveAsync(new BillingSchedule(BillingMode.Estimated, 0, []), CancellationToken.None));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await TestAssert.ThrowsAsync<OperationCanceledException>(() => store.SaveAsync(BillingSchedule.Default, cancellation.Token));
        await TestAssert.ThrowsAsync<OperationCanceledException>(() => store.LoadAsync(cancellation.Token));
        TestAssert.Equal(before, await File.ReadAllTextAsync(path));
    }

    [UnitTest]
    public static void CoverageWarningsHandleEmptyUnsortedAndInvalidHistory()
    {
        TestAssert.Equal(0, DataManager.GetCoverageWarnings([]).Count);
        TestAssert.Throws<ArgumentNullException>(() => DataManager.GetCoverageWarnings(null!));
        TestAssert.Throws<ArgumentException>(() => DataManager.GetCoverageWarnings([Reading(0, -1m)]));
        TestAssert.SequenceEqual(DataManager.GetCoverageWarnings([Reading(), Reading(2)]), DataManager.GetCoverageWarnings([Reading(2), Reading()]));
        TestAssert.True(DataManager.GetCoverageWarnings([Reading(), Reading(2)]).Any(warning => warning.StartsWith("1 hourly", StringComparison.Ordinal)));
    }

    [UnitTest]
    public static void CompleteMonthHasNoIncompleteMonthWarning()
    {
        var start = new DateTime(2025, 2, 1);
        var data = Enumerable.Range(0, 28 * 24).Select(hour => new UsageData(start.AddHours(hour), 1m)).ToArray();
        var warnings = DataManager.GetCoverageWarnings(data);
        TestAssert.False(warnings.Any(warning => warning.Contains("Incomplete", StringComparison.OrdinalIgnoreCase)));
        TestAssert.False(warnings.Any(warning => warning.Contains("missing between", StringComparison.OrdinalIgnoreCase)));
    }

    [UnitTest]
    public static void CoverageCountsLeapDaySpringForwardAndFallBackLabels()
    {
        TestAssert.Equal(24, UsageCoverage.CountExpectedHours(new DateOnly(2024, 2, 29), new DateOnly(2024, 3, 1)));
        TestAssert.Equal(23, UsageCoverage.CountExpectedHours(new DateOnly(2025, 3, 9), new DateOnly(2025, 3, 10)));
        TestAssert.Equal(24, UsageCoverage.CountExpectedHours(new DateOnly(2025, 11, 2), new DateOnly(2025, 11, 3)));
        TestAssert.Equal(0, UsageCoverage.CountExpectedHours(new DateOnly(2025, 1, 1), new DateOnly(2025, 1, 1)));
        TestAssert.Throws<ArgumentOutOfRangeException>(() => UsageCoverage.CountExpectedHours(new DateOnly(2025, 1, 2), new DateOnly(2025, 1, 1)));
    }

    [UnitTest]
    public static void ExpectedHourUsesEasternWallClockRegardlessOfDateTimeKind()
    {
        foreach (var kind in new[] { DateTimeKind.Unspecified, DateTimeKind.Local, DateTimeKind.Utc })
        {
            TestAssert.False(UsageCoverage.IsExpectedHour(new DateTime(2025, 3, 9, 2, 0, 0, kind)));
            TestAssert.True(UsageCoverage.IsExpectedHour(new DateTime(2025, 11, 2, 1, 0, 0, kind)));
        }
    }

    [UnitTest]
    public static void SampleYearIsDeterministicCompleteAndValid()
    {
        var data = SampleDataService.CreateYear();
        TestAssert.Equal(8760, data.Count);
        TestAssert.Equal(new DateTime(2025, 1, 1), data[0].Timestamp);
        TestAssert.Equal(new DateTime(2025, 12, 31, 23, 0, 0), data[^1].Timestamp);
        TestAssert.True(data.All(row => row.KWh > 0 && row.Temp is not null));
        TestAssert.True(data.Zip(data.Skip(1)).All(pair => pair.Second.Timestamp - pair.First.Timestamp == TimeSpan.FromHours(1)));
        TestAssert.Equal(0, UsageValidation.GetErrors(data).Count);
        TestAssert.SequenceEqual(data, SampleDataService.CreateYear());
    }
}
