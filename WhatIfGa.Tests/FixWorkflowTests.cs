using WhatIfGa.Core.Services;
using WhatIfGa.Services;
using WhatIfGa.ViewModels;

namespace WhatIfGa.Tests;

internal static class FixWorkflowTests
{
    [UnitTest]
    public static async Task IncompleteSavedReadingsShowAnErrorWithoutLoadingInventedUsage()
    {
        foreach (var incompleteRecord in new[]
                 { "{\"timestamp\":\"2025-01-01T00:00:00\"}", "{\"kWh\":1.25}" })
        {
            using var files = new TestDirectory();
            var manager = new DataManager(files.StorageDirectory);
            Directory.CreateDirectory(files.StorageDirectory);
            var json = "{\"schemaVersion\":1,\"records\":[" + incompleteRecord + "]}";
            await File.WriteAllTextAsync(manager.DatabasePath, json);
            using var vm = new MainViewModel(null, new AppController(manager, new RateCalculator()));

            await vm.InitializeAsync();

            TestAssert.True(vm.IsStatusError, "An incomplete saved record must produce a visible error.");
            TestAssert.True(vm.StatusMessage.Contains("incomplete", StringComparison.OrdinalIgnoreCase), vm.StatusMessage);
            TestAssert.False(vm.HasData, "Missing values must not load as zero energy or a year-one timestamp.");
            TestAssert.False(vm.IsBusy);
            TestAssert.Equal("—", vm.TotalUsageText);
            TestAssert.Equal(json, await File.ReadAllTextAsync(manager.DatabasePath));
        }
    }
}
