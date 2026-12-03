using WhatIfGa.Core.Models;
using WhatIfGa.Core.Services;
using WhatIfGa.Services;

namespace WhatIfGa.Tests;

internal static class ControllerUnitTests
{
    [UnitTest]
    public static void NewControllerExposesEmptyHistoryAndDefaultSchedule()
    {
        using var files = new TestDirectory();
        var manager = new DataManager(files.StorageDirectory);
        using var controller = new AppController(manager, new RateCalculator());
        TestAssert.Equal(0, controller.CurrentData.Count);
        TestAssert.Equal(BillingSchedule.Default, controller.CurrentBillingSchedule);
        TestAssert.Equal(manager.DatabasePath, controller.DatabasePath);
        TestAssert.Equal(7, controller.Plans.Count);
        controller.Cancel();
    }

    [UnitTest]
    public static async Task LoadMissingHistoryReturnsFalse()
    {
        using var files = new TestDirectory();
        using var controller = Create(files);
        TestAssert.False(await controller.LoadAsync());
        TestAssert.Equal(0, controller.CurrentData.Count);
    }

    [UnitTest]
    public static async Task LoadRestoresSavedHistory()
    {
        using var files = new TestDirectory();
        var data = new[] { new UsageData(new DateTime(2025, 1, 1), 3m, 50m) };
        await new DataManager(files.StorageDirectory).SaveAsync(data);
        using var controller = Create(files);
        TestAssert.True(await controller.LoadAsync());
        TestAssert.SequenceEqual(data, controller.CurrentData);
    }

    [UnitTest]
    public static async Task LegacyImportEntryPointPersistsAndReplacesHistory()
    {
        using var files = new TestDirectory();
        using var controller = Create(files);
        var path = files.File("usage.csv", "Timestamp,kWh\n2025-01-01 00:00,3\n");
        var result = await controller.ImportCsv(path);
        TestAssert.True(result.IsValid);
        TestAssert.SequenceEqual(result.Data, controller.CurrentData);
        TestAssert.SequenceEqual(result.Data, await new DataManager(files.StorageDirectory).LoadAsync());
    }

    [UnitTest]
    public static async Task RejectedControllerImportRetainsCurrentAndSavedHistory()
    {
        using var files = new TestDirectory();
        using var controller = Create(files);
        await controller.ImportFileAsync(files.File("good.csv", "Timestamp,kWh\n2025-01-01 00:00,3\n"));
        var previous = controller.CurrentData;
        var saved = await System.IO.File.ReadAllTextAsync(controller.DatabasePath);
        var result = await controller.ImportFileAsync(files.File("bad.csv", "Timestamp,kWh\n2025-01-01 00:00,-3\n"));
        TestAssert.False(result.IsValid);
        TestAssert.True(ReferenceEquals(previous, controller.CurrentData));
        TestAssert.Equal(saved, await System.IO.File.ReadAllTextAsync(controller.DatabasePath));
    }

    [UnitTest]
    public static async Task DemoDoesNotOverwritePreviouslyImportedHistory()
    {
        using var files = new TestDirectory();
        using var controller = Create(files);
        await controller.ImportFileAsync(files.File("good.csv", "Timestamp,kWh\n2025-01-01 00:00,3\n"));
        var saved = await System.IO.File.ReadAllTextAsync(controller.DatabasePath);
        await controller.UseDemoAsync();
        TestAssert.Equal(8760, controller.CurrentData.Count);
        TestAssert.Equal(saved, await System.IO.File.ReadAllTextAsync(controller.DatabasePath));
        TestAssert.True(await controller.LoadAsync());
        TestAssert.Equal(3m, controller.CurrentData.Single().KWh);
    }

    [UnitTest]
    public static async Task ComparisonWithoutDataReturnsNoRecommendation()
    {
        using var files = new TestDirectory();
        using var controller = Create(files);
        var result = await controller.ComparePlans();
        TestAssert.Equal(0, result.Estimates.Count);
        TestAssert.Equal<BillEstimate?>(null, result.Recommendation);
        TestAssert.True(result.Elapsed >= TimeSpan.Zero);
    }

    [UnitTest]
    public static async Task ComparisonReturnsCheapestPlanWithoutMutatingHistory()
    {
        using var files = new TestDirectory();
        using var controller = Create(files);
        await controller.ImportFileAsync(files.File("good.csv", "Timestamp,kWh\n2025-01-01 00:00,3\n"));
        var original = controller.CurrentData.ToArray();
        var result = await controller.ComparePlans();
        TestAssert.Equal(4, result.Estimates.Count);
        TestAssert.Equal(result.Estimates.Min(estimate => estimate.TotalCost), result.Recommendation!.TotalCost);
        TestAssert.SequenceEqual(original, controller.CurrentData);
    }

    [UnitTest]
    public static async Task InvalidScheduleDoesNotChangeControllerStateOrCreateStorage()
    {
        using var files = new TestDirectory();
        using var controller = Create(files);
        await TestAssert.ThrowsAsync<ArgumentException>(() => controller.ApplyBillingScheduleAsync(
            new BillingSchedule(BillingMode.Estimated, 0, [])));
        TestAssert.Equal(BillingSchedule.Default, controller.CurrentBillingSchedule);
        TestAssert.False(System.IO.File.Exists(Path.Combine(files.StorageDirectory, "billing-schedule.json")));
    }

    [UnitTest]
    public static async Task AppliedScheduleIsRestoredByNewController()
    {
        using var files = new TestDirectory();
        using (var first = Create(files))
        {
            var result = await first.ApplyBillingScheduleAsync(new BillingSchedule(BillingMode.Estimated, 15, []));
            TestAssert.Equal(0, result.Estimates.Count);
            TestAssert.Equal(15, first.CurrentBillingSchedule.ClosingDay);
        }
        using var second = Create(files);
        await second.LoadBillingScheduleAsync();
        TestAssert.Equal(BillingMode.Estimated, second.CurrentBillingSchedule.Mode);
        TestAssert.Equal(15, second.CurrentBillingSchedule.ClosingDay);
    }

    [UnitTest]
    public static async Task ControllerScenarioReturnsIndependentOriginalAndModifiedResults()
    {
        using var files = new TestDirectory();
        using var controller = Create(files);
        await controller.ImportFileAsync(files.File("good.csv", "Timestamp,kWh\n2025-01-01 00:00,10\n"));
        var definition = new UsageScenario { ReductionPercent = 20m };
        var result = await controller.RunScenario(definition);
        TestAssert.True(ReferenceEquals(definition, result.Scenario));
        TestAssert.Equal(10m, controller.CurrentData.Single().KWh);
        TestAssert.Equal(8m, result.Data.Single().KWh);
        TestAssert.True(ReferenceEquals(definition.OriginalCosts, result.OriginalCosts));
        TestAssert.True(ReferenceEquals(definition.ModifiedCosts, result.ModifiedCosts));
        TestAssert.True(result.OriginalCosts.All(bill => bill.TotalKWh == 10m));
        TestAssert.True(result.ModifiedCosts.All(bill => bill.TotalKWh == 8m));
    }

    [UnitTest]
    public static async Task CancelledCompletedOperationDoesNotCancelTheNextOperation()
    {
        using var files = new TestDirectory();
        using var controller = Create(files);
        await controller.LoadAsync();
        controller.Cancel();
        var result = await controller.ComparePlans();
        TestAssert.Equal(0, result.Estimates.Count);
    }

    [UnitTest]
    public static async Task ControllerDisposalIsIdempotentAfterAnOperation()
    {
        using var files = new TestDirectory();
        var controller = Create(files);
        await controller.LoadAsync();
        controller.Dispose();
        // IDisposable implementations should allow repeated cleanup; this is an issue-revealing test.
        controller.Dispose();
    }

    private static AppController Create(TestDirectory files) => new(new DataManager(files.StorageDirectory), new RateCalculator());
}
