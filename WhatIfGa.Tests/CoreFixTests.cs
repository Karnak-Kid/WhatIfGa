using WhatIfGa.Core.Models;
using WhatIfGa.Core.Services;

namespace WhatIfGa.Tests;

internal static class CoreFixTests
{
    [UnitTest]
    public static async Task NullRecordRejectionPreservesSavedHistoryWithoutTemporaryFiles()
    {
        using var files = new TestDirectory();
        var manager = new DataManager(files.StorageDirectory);
        UsageData[] saved = [new(new DateTime(2025, 1, 1), 0m, 62m)];
        await manager.SaveAsync(saved);
        var originalJson = await File.ReadAllTextAsync(manager.DatabasePath);

        await TestAssert.ThrowsAsync<InvalidDataException>(() => manager.SaveAsync(
            [new(new DateTime(2025, 1, 2), 8m), null!]));

        TestAssert.Equal(originalJson, await File.ReadAllTextAsync(manager.DatabasePath));
        TestAssert.SequenceEqual(saved, await manager.LoadAsync());
        TestAssert.Equal(0, Directory.GetFiles(files.StorageDirectory, "*.tmp").Length);
    }

    [UnitTest]
    public static async Task NullRecordRejectionDoesNotCreateAnInitialSnapshot()
    {
        using var files = new TestDirectory();
        var manager = new DataManager(files.StorageDirectory);
        await TestAssert.ThrowsAsync<InvalidDataException>(() => manager.SaveAsync([null!]));
        TestAssert.False(Directory.Exists(files.StorageDirectory));
    }

    [UnitTest]
    public static async Task VersionOneSnapshotsAllowOmittedNullAndPopulatedOptionalTemperature()
    {
        using var files = new TestDirectory();
        var manager = new DataManager(files.StorageDirectory);
        Directory.CreateDirectory(files.StorageDirectory);
        // Existing version-one files remain readable; Temp is optional, Timestamp and KWh are required.
        await File.WriteAllTextAsync(manager.DatabasePath,
            "{\"schemaVersion\":1,\"records\":[" +
            "{\"timestamp\":\"2025-01-01T00:00:00\",\"kWh\":0}," +
            "{\"timestamp\":\"2025-01-01T01:00:00\",\"kWh\":1.25,\"temp\":null}," +
            "{\"timestamp\":\"2025-01-01T02:00:00\",\"kWh\":2.5,\"temp\":63.2}]}");

        var loaded = await manager.LoadAsync();
        TestAssert.SequenceEqual(new decimal?[] { null, null, 63.2m }, loaded.Select(row => row.Temp));
        TestAssert.SequenceEqual(new[] { 0m, 1.25m, 2.5m }, loaded.Select(row => row.KWh));
        await manager.SaveAsync(loaded);
        TestAssert.SequenceEqual(loaded, await new DataManager(files.StorageDirectory).LoadAsync());
    }

    [UnitTest]
    public static async Task ExplicitDefaultValuedTimestampAndEnergyAreNotMistakenForMissingFields()
    {
        using var files = new TestDirectory();
        var manager = new DataManager(files.StorageDirectory);
        Directory.CreateDirectory(files.StorageDirectory);
        await File.WriteAllTextAsync(manager.DatabasePath,
            "{\"schemaVersion\":1,\"records\":[{\"timestamp\":\"0001-01-01T00:00:00\",\"kWh\":0}]}");
        TestAssert.SequenceEqual(new[] { new UsageData(DateTime.MinValue, 0m) }, await manager.LoadAsync());
    }

    [UnitTest]
    public static void CancelledScenarioRecalculationPreservesSuccessfulCostPair()
    {
        var calculator = new RateCalculator();
        var scenario = new UsageScenario { ReductionPercent = 50m };
        calculator.CompareScenario([new(new DateTime(2025, 1, 1), 10m)], scenario);
        var original = scenario.OriginalCosts;
        var modified = scenario.ModifiedCosts;

        TestAssert.Throws<OperationCanceledException>(() => calculator.CompareScenario(
            [new(new DateTime(2025, 1, 1), 100m)], scenario, new CancellationToken(true)));

        TestAssert.True(ReferenceEquals(original, scenario.OriginalCosts));
        TestAssert.True(ReferenceEquals(modified, scenario.ModifiedCosts));
        TestAssert.Equal<decimal?>(0.41m, scenario.GetCostDifference("residential-service"));
    }

    [UnitTest]
    public static void SuccessfulScenarioRecalculationPublishesBothNewCostLists()
    {
        var calculator = new RateCalculator();
        var scenario = new UsageScenario { ReductionPercent = 50m };
        calculator.CompareScenario([new(new DateTime(2025, 1, 1), 10m)], scenario);
        scenario.ReductionPercent = 25m;
        var returned = calculator.CompareScenario([new(new DateTime(2025, 1, 1), 100m)], scenario);

        TestAssert.True(ReferenceEquals(returned, scenario.ModifiedCosts));
        TestAssert.True(scenario.OriginalCosts.All(cost => cost.TotalKWh == 100m));
        TestAssert.True(scenario.ModifiedCosts.All(cost => cost.TotalKWh == 75m));
        TestAssert.Equal<decimal?>(2.05m, scenario.GetCostDifference("residential-service"));
    }
}
