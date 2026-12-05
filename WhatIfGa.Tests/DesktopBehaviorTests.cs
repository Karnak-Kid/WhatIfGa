using System.Globalization;
using WhatIfGa.Core.Models;
using WhatIfGa.Core.Services;
using WhatIfGa.Services;
using WhatIfGa.ViewModels;

namespace WhatIfGa.Tests;

internal static class DesktopBehaviorTests
{
    [UnitTest]
    public static async Task ScenarioHistoryPreservesFractionalReductionPercentage()
    {
        using var files = new TestDirectory();
        using var vm = await Import(files);
        vm.ReductionPercent = 12.5m;
        vm.ShiftPercent = 0m;
        await vm.RunScenarioCommand.ExecuteAsync();
        TestAssert.False(vm.IsStatusError, vm.StatusMessage);
        var expectedSetting = "Reduce " + 12.5m.ToString("0.##", CultureInfo.CurrentCulture) + "%";
        TestAssert.True(vm.ScenarioHistory.Single().Settings.Contains(expectedSetting, StringComparison.Ordinal),
            $"The UI accepts fractional percentages, but history records '{vm.ScenarioHistory.Single().Settings}' instead of '{expectedSetting}'.");
    }

    [UnitTest]
    public static async Task ScenarioHistoryPreservesFractionalShiftPercentage()
    {
        using var files = new TestDirectory();
        using var vm = await Import(files);
        vm.ReductionPercent = 0m;
        vm.ShiftPercent = 37.25m;
        await vm.RunScenarioCommand.ExecuteAsync();
        TestAssert.False(vm.IsStatusError, vm.StatusMessage);
        var expectedSetting = "shift " + 37.25m.ToString("0.##", CultureInfo.CurrentCulture) + "%";
        TestAssert.True(vm.ScenarioHistory.Single().Settings.Contains(expectedSetting, StringComparison.Ordinal),
            $"The UI accepts fractional percentages, but history records '{vm.ScenarioHistory.Single().Settings}' instead of '{expectedSetting}'.");
    }

    [UnitTest]
    public static async Task CancelWhileUsagePickerIsPendingPreventsLaterImportAndStorageReplacement()
    {
        using var files = new TestDirectory();
        var originalPath = files.File("original.csv", "Timestamp,kWh\n2025-01-01 00:00,10\n");
        var replacementPath = files.File("replacement.csv", "Timestamp,kWh\n2025-02-01 00:00,20\n");
        var picker = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pickCount = 0;
        var manager = new DataManager(files.StorageDirectory);
        var controller = new AppController(manager, new RateCalculator());
        using var vm = new MainViewModel(() => ++pickCount == 1
            ? Task.FromResult<string?>(originalPath) : picker.Task, controller);
        await vm.ImportCommand.ExecuteAsync();
        TestAssert.False(vm.IsStatusError, vm.StatusMessage);
        var previousData = controller.CurrentData.ToArray();
        var previousSource = vm.DataSource;
        var previousStorage = await File.ReadAllTextAsync(manager.DatabasePath);

        var pending = vm.ImportCommand.ExecuteAsync();
        try
        {
            TestAssert.True(vm.IsBusy);
            TestAssert.True(vm.CancelCommand.CanExecute(null));
            vm.CancelCommand.Execute(null);
        }
        finally
        {
            // Return a valid path after Cancel: a canceled operation must not resume importing it.
            picker.TrySetResult(replacementPath);
            await pending;
        }

        TestAssert.Equal(previousData.Sum(row => row.KWh), controller.CurrentData.Sum(row => row.KWh),
            "Cancel during file selection should preserve the previous imported consumption.");
        TestAssert.SequenceEqual(previousData, controller.CurrentData,
            "Cancel during file selection should preserve the previously imported usage.");
        TestAssert.Equal(previousSource, vm.DataSource);
        TestAssert.Equal(previousStorage, await File.ReadAllTextAsync(manager.DatabasePath));
        TestAssert.False(vm.IsBusy);
        TestAssert.False(vm.IsStatusError);
    }

    [UnitTest]
    public static async Task CancelWhileBillHistoryPickerIsPendingPreventsLaterDraftReplacement()
    {
        using var files = new TestDirectory();
        var historyPath = files.File("bills.csv", "Date,Description\n2025-01-15,Bill\n2025-02-15,Bill\n");
        var picker = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var controller = new AppController(new DataManager(files.StorageDirectory), new RateCalculator());
        using var vm = new MainViewModel(null, controller, () => picker.Task);
        vm.BillingPeriodText = "2024-11-01,2024-12-01,2024-12";
        var previousDraft = vm.BillingPeriodText;
        var previousMode = vm.BillingModeIndex;

        var pending = vm.ImportBillHistoryCommand.ExecuteAsync();
        try
        {
            TestAssert.True(vm.IsBusy);
            TestAssert.True(vm.CancelCommand.CanExecute(null));
            vm.CancelCommand.Execute(null);
        }
        finally
        {
            picker.TrySetResult(historyPath);
            await pending;
        }

        TestAssert.Equal(previousDraft, vm.BillingPeriodText,
            "Cancel during bill-history selection should preserve the existing billing draft.");
        TestAssert.Equal(previousMode, vm.BillingModeIndex);
        TestAssert.Equal("", vm.BillingImportMessage);
        TestAssert.Equal(BillingMode.CalendarMonths, controller.CurrentBillingSchedule.Mode);
        TestAssert.False(vm.IsBusy);
    }

    [UnitTest]
    public static async Task ApplyingNewBillingScheduleClearsScenarioCostsAndChartOverlays()
    {
        using var files = new TestDirectory();
        using var vm = await Import(files);
        vm.ReductionPercent = 50m;
        vm.ShiftPercent = 0m;
        await vm.RunScenarioCommand.ExecuteAsync();
        vm.ChartModeIndex = 2;
        TestAssert.True(vm.HasScenario);
        TestAssert.True(vm.ChartPoints.Any(point => point.Modified.HasValue));

        vm.BillingModeIndex = (int)BillingMode.Estimated;
        vm.BillingClosingDay = 15;
        await vm.ApplyBillingScheduleCommand.ExecuteAsync();

        TestAssert.False(vm.IsStatusError, vm.StatusMessage);
        TestAssert.False(vm.HasScenario);
        TestAssert.Equal(0, vm.ScenarioHistory.Count);
        TestAssert.Equal("—", vm.ScenarioCostText);
        TestAssert.Equal("—", vm.ScenarioSavingsText);
        TestAssert.True(vm.ChartPoints.All(point => point.Modified is null));
        TestAssert.True(vm.MonthlyBills.All(row => row.Period!.End.Day == 15));
    }

    [UnitTest]
    public static async Task RejectingBillingEditRetainsSuccessfulScenarioAndChartOverlays()
    {
        using var files = new TestDirectory();
        using var vm = await Import(files);
        vm.ReductionPercent = 50m;
        vm.ShiftPercent = 0m;
        await vm.RunScenarioCommand.ExecuteAsync();
        vm.ChartModeIndex = 2;
        var previousCosts = vm.ScenarioCostText;
        var previousSavings = vm.ScenarioSavingsText;
        var previousPoints = vm.ChartPoints.ToArray();

        vm.BillingModeIndex = (int)BillingMode.Actual;
        vm.BillingPeriodText = "2025-01-01,2025-02-01,2025-01\n2025-01-15,2025-02-15,2025-02";
        await vm.ApplyBillingScheduleCommand.ExecuteAsync();

        TestAssert.True(vm.IsStatusError);
        TestAssert.True(vm.HasScenario);
        TestAssert.Equal(1, vm.ScenarioHistory.Count);
        TestAssert.Equal(previousCosts, vm.ScenarioCostText);
        TestAssert.Equal(previousSavings, vm.ScenarioSavingsText);
        TestAssert.SequenceEqual(previousPoints, vm.ChartPoints);
        TestAssert.Equal("Calendar-month estimate", vm.BillingScheduleSummary);
    }

    private static async Task<MainViewModel> Import(TestDirectory files)
    {
        var path = files.File("usage.csv", "Timestamp,kWh\n2025-01-01 14:00,10\n");
        var vm = new MainViewModel(() => Task.FromResult<string?>(path),
            new AppController(new DataManager(files.StorageDirectory), new RateCalculator()));
        await vm.ImportCommand.ExecuteAsync();
        TestAssert.False(vm.IsStatusError, vm.StatusMessage);
        return vm;
    }
}
