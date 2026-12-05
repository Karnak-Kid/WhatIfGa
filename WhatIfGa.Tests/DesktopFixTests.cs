using System.Globalization;
using WhatIfGa.Core.Models;
using WhatIfGa.Core.Services;
using WhatIfGa.Services;
using WhatIfGa.ViewModels;

namespace WhatIfGa.Tests;

internal static class DesktopFixTests
{
    [UnitTest]
    public static void ControllerCanBeDisposedRepeatedlyBeforeItsFirstOperation()
    {
        using var files = new TestDirectory();
        var controller = CreateController(files);
        controller.Dispose();
        controller.Dispose();
        TestAssert.Throws<ObjectDisposedException>(controller.Cancel);
    }

    [UnitTest]
    public static async Task DisposedControllerRejectsEveryNewOperation()
    {
        using var files = new TestDirectory();
        var controller = CreateController(files);
        await controller.LoadAsync();
        controller.Dispose();
        var operations = new Func<Task>[]
        {
            () => controller.LoadAsync(),
            () => controller.ImportCsv("unused.csv"),
            () => controller.ImportFileAsync("unused.csv"),
            () => controller.UseDemoAsync(),
            () => controller.ComparePlans(),
            () => controller.LoadBillingScheduleAsync(),
            () => controller.ReadBillHistoryAsync("unused.csv"),
            () => controller.ApplyBillingScheduleAsync(BillingSchedule.Default),
            () => controller.RunScenario(new UsageScenario())
        };
        foreach (var operation in operations)
            await TestAssert.ThrowsAsync<ObjectDisposedException>(operation);
        TestAssert.False(Directory.Exists(files.StorageDirectory));
        controller.Dispose();
    }

    [UnitTest]
    public static async Task AlreadyCancelledControllerScopeRejectsEveryOperationWithoutSideEffects()
    {
        using var files = new TestDirectory();
        using var controller = CreateController(files);
        var token = new CancellationToken(true);
        var operations = new Func<Task>[]
        {
            () => controller.LoadAsync(token),
            () => controller.ImportCsv("unused.csv", token),
            () => controller.ImportFileAsync("unused.csv", token),
            () => controller.UseDemoAsync(token),
            () => controller.ComparePlans(token),
            () => controller.LoadBillingScheduleAsync(token),
            () => controller.ReadBillHistoryAsync("unused.csv", token),
            () => controller.ApplyBillingScheduleAsync(BillingSchedule.Default, token),
            () => controller.RunScenario(new UsageScenario(), token)
        };
        foreach (var operation in operations)
            await TestAssert.ThrowsAsync<OperationCanceledException>(operation);
        TestAssert.Equal(0, controller.CurrentData.Count);
        TestAssert.False(Directory.Exists(files.StorageDirectory));
        TestAssert.Equal(0, (await controller.ComparePlans()).Estimates.Count);
    }

    [UnitTest]
    public static async Task CancelledUsagePickerSettlesBeforeNextImportUsesFreshScope()
    {
        using var files = new TestDirectory();
        var path = files.File("usage.csv", "Timestamp,kWh\n2025-01-01 14:00,10\n");
        var picker = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var controller = CreateController(files);
        using var vm = new MainViewModel(() => ++calls == 1 ? picker.Task : Task.FromResult<string?>(path), controller);
        var pending = vm.ImportCommand.ExecuteAsync();
        try
        {
            vm.CancelCommand.Execute(null);
            vm.CancelCommand.Execute(null);
            TestAssert.True(vm.IsBusy, "The native picker owns its lifetime until it settles.");
            TestAssert.False(vm.ImportCommand.CanExecute(null));
            await vm.ImportCommand.ExecuteAsync();
            TestAssert.Equal(1, calls);
        }
        finally
        {
            picker.TrySetResult(path);
            await pending;
        }

        TestAssert.False(vm.HasData);
        TestAssert.False(File.Exists(controller.DatabasePath));
        TestAssert.False(vm.IsBusy);
        TestAssert.False(vm.IsStatusError);
        TestAssert.Equal("Operation cancelled.", vm.StatusMessage);
        await vm.ImportCommand.ExecuteAsync();
        TestAssert.Equal(2, calls);
        TestAssert.True(vm.HasData);
        TestAssert.Equal(10m, controller.CurrentData.Single().KWh);
        TestAssert.False(vm.IsStatusError, vm.StatusMessage);
    }

    [UnitTest]
    public static async Task CancelledBillPickerDoesNotPoisonTheNextBillImport()
    {
        using var files = new TestDirectory();
        var path = files.File("bills.csv", "Date,Description\n2025-01-15,Bill\n2025-02-15,Bill\n");
        var picker = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        using var vm = new MainViewModel(null, CreateController(files),
            () => ++calls == 1 ? picker.Task : Task.FromResult<string?>(path));
        var pending = vm.ImportBillHistoryCommand.ExecuteAsync();
        try { vm.CancelCommand.Execute(null); }
        finally
        {
            picker.TrySetResult(path);
            await pending;
        }

        TestAssert.Equal("", vm.BillingPeriodText);
        TestAssert.Equal("Operation cancelled.", vm.StatusMessage);
        await vm.ImportBillHistoryCommand.ExecuteAsync();
        TestAssert.False(vm.IsStatusError, vm.StatusMessage);
        TestAssert.Equal("2025-01-15,2025-02-15,2025-02", vm.BillingPeriodText);
        TestAssert.Equal(2, calls);
    }

    [UnitTest]
    public static async Task DisposingDuringUsagePickerCannotRestartTheControllerOrWriteStorage()
    {
        using var files = new TestDirectory();
        var path = files.File("usage.csv", "Timestamp,kWh\n2025-01-01 14:00,10\n");
        var picker = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var controller = CreateController(files);
        using var vm = new MainViewModel(() => picker.Task, controller);
        var pending = vm.ImportCommand.ExecuteAsync();
        try
        {
            vm.Dispose();
            vm.Dispose();
        }
        finally
        {
            picker.TrySetResult(path);
            await pending;
        }

        TestAssert.False(vm.HasData);
        TestAssert.False(vm.IsBusy);
        TestAssert.False(vm.ImportCommand.CanExecute(null));
        TestAssert.False(vm.LoadDemoCommand.CanExecute(null));
        TestAssert.False(File.Exists(controller.DatabasePath));
        await TestAssert.ThrowsAsync<ObjectDisposedException>(() => controller.LoadAsync());
        TestAssert.Throws<ObjectDisposedException>(() => vm.InitializeAsync());
    }

    [UnitTest]
    public static async Task DisposingDuringBillPickerPreservesTheDraft()
    {
        using var files = new TestDirectory();
        var path = files.File("bills.csv", "Date,Description\n2025-01-15,Bill\n2025-02-15,Bill\n");
        var picker = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var vm = new MainViewModel(null, CreateController(files), () => picker.Task);
        vm.BillingPeriodText = "draft";
        var pending = vm.ImportBillHistoryCommand.ExecuteAsync();
        try { vm.Dispose(); }
        finally
        {
            picker.TrySetResult(path);
            await pending;
        }

        TestAssert.Equal("draft", vm.BillingPeriodText);
        TestAssert.Equal("", vm.BillingImportMessage);
        TestAssert.False(vm.IsBusy);
        TestAssert.False(vm.ImportBillHistoryCommand.CanExecute(null));
    }

    [UnitTest]
    public static async Task FailedPickerDoesNotPreventTheNextImport()
    {
        using var files = new TestDirectory();
        var path = files.File("usage.csv", "Timestamp,kWh\n2025-01-01 14:00,10\n");
        var calls = 0;
        using var vm = new MainViewModel(() => ++calls == 1
            ? Task.FromException<string?>(new IOException("picker failed")) : Task.FromResult<string?>(path), CreateController(files));
        await vm.ImportCommand.ExecuteAsync();
        TestAssert.True(vm.IsStatusError);
        TestAssert.False(vm.IsBusy);
        await vm.ImportCommand.ExecuteAsync();
        TestAssert.False(vm.IsStatusError, vm.StatusMessage);
        TestAssert.True(vm.HasData);
    }

    [UnitTest]
    public static async Task ScenarioHistoryPreservesFullDecimalPrecisionAcrossCultures()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            foreach (var cultureName in new[] { "en-US", "de-DE" })
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
                using var files = new TestDirectory();
                var path = files.File("usage.csv", "Timestamp,kWh\n2025-01-01 14:00,10\n");
                using var vm = new MainViewModel(() => Task.FromResult<string?>(path), CreateController(files));
                await vm.ImportCommand.ExecuteAsync();
                vm.ReductionPercent = 12.345678901234567890123456789m;
                vm.ShiftPercent = 37.250000000000000000000000001m;
                await vm.RunScenarioCommand.ExecuteAsync();
                TestAssert.False(vm.IsStatusError, vm.StatusMessage);
                var settings = vm.ScenarioHistory.Single().Settings;
                TestAssert.True(settings.Contains("Reduce " + vm.ReductionPercent.ToString("G", CultureInfo.CurrentCulture) + "%", StringComparison.Ordinal));
                TestAssert.True(settings.Contains("shift " + vm.ShiftPercent.ToString("G", CultureInfo.CurrentCulture) + "%", StringComparison.Ordinal));
            }
        }
        finally { CultureInfo.CurrentCulture = originalCulture; }
    }

    private static AppController CreateController(TestDirectory files) => new(new DataManager(files.StorageDirectory), new RateCalculator());
}
