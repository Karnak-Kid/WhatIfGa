using System.Collections.Specialized;
using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using WhatIfGa.Controls;
using WhatIfGa.Core.Models;
using WhatIfGa.Core.Services;
using WhatIfGa.Services;
using WhatIfGa.ViewModels;

namespace WhatIfGa.Tests;

internal static class DesktopUnitTests
{
    [UnitTest]
    public static void AvaloniaControlsExposeChartPropertiesAndMissingViewFallbackWithoutAWindow()
    {
        // Keep platform-free Control construction and mutation synchronous on the same thread.
        var chart = new UsageChart();
        TestAssert.True(chart.Points is null);
        TestAssert.Equal("kWh", chart.Unit);
        TestAssert.True(chart.Focusable);
        TestAssert.Equal(230d, chart.MinHeight);
        TestAssert.True(chart.ClipToBounds);
        TestAssert.True(AutomationProperties.GetName(chart)!.Contains("left and right arrows", StringComparison.Ordinal));

        var first = new ObservableTestPoints();
        var second = new ObservableTestPoints();
        chart.Points = first;
        TestAssert.Equal(1, first.SubscriberCount);
        first.Add(new ChartPoint("January", 10d));
        TestAssert.Equal("January", chart.Points!.Single().Label);

        chart.Points = second;
        TestAssert.Equal(0, first.SubscriberCount);
        TestAssert.Equal(1, second.SubscriberCount);
        first.Add(new ChartPoint("Detached", 30d));
        TestAssert.Equal(0, chart.Points!.Count());
        second.Add(new ChartPoint("February", 20d));
        TestAssert.Equal("February", chart.Points!.Single().Label);
        second.Clear();
        TestAssert.Equal(0, chart.Points!.Count());

        chart.Points = null;
        TestAssert.Equal(0, second.SubscriberCount);
        chart.Unit = "$";
        TestAssert.Equal("$", chart.GetValue(UsageChart.UnitProperty));

        var locator = new ViewLocator();
        var fallback = locator.Build(new PlanRowViewModel(new ResidentialServicePlan())) as TextBlock;
        TestAssert.True(fallback is not null);
        TestAssert.Equal("Not Found: WhatIfGa.Views.PlanRowView", fallback!.Text);
    }

    [UnitTest]
    public static void EmptyViewModelExposesUsefulInitialState()
    {
        using var files = new TestDirectory();
        using var vm = Create(files);
        TestAssert.False(vm.HasData);
        TestAssert.False(vm.HasScenario);
        TestAssert.False(vm.IsBusy);
        TestAssert.False(vm.IsStatusError);
        TestAssert.Equal(7, vm.Plans.Count);
        TestAssert.Equal("residential-service", vm.SelectedPlan!.PlanId);
        TestAssert.Equal("—", vm.TotalUsageText);
        TestAssert.Equal("—", vm.EstimatedCostText);
        TestAssert.Equal("—", vm.AverageMonthlyText);
        TestAssert.Equal("—", vm.ScenarioCostText);
        TestAssert.Equal("—", vm.ScenarioSavingsText);
        TestAssert.Equal("Import to estimate", vm.RecommendationText);
        TestAssert.Equal("No scenario run yet.", vm.ScenarioSummary);
        TestAssert.Equal(0, vm.MonthlyBills.Count);
        TestAssert.Equal(0, vm.ChartPoints.Count);
        TestAssert.False(vm.CompareCommand.CanExecute(null));
        TestAssert.False(vm.RunScenarioCommand.CanExecute(null));
        TestAssert.False(vm.CancelCommand.CanExecute(null));
        TestAssert.False(vm.ImportBillHistoryCommand.CanExecute(null));
        TestAssert.True(vm.ImportCommand.CanExecute(null));
    }

    [UnitTest]
    public static async Task ImportWithoutPickerReportsRequirementAndReturnsToIdle()
    {
        using var files = new TestDirectory();
        using var vm = Create(files);
        await vm.ImportCommand.ExecuteAsync();
        TestAssert.True(vm.StatusMessage.Contains("file picker", StringComparison.OrdinalIgnoreCase));
        TestAssert.False(vm.IsStatusError);
        TestAssert.False(vm.IsBusy);
        TestAssert.False(vm.HasData);
    }

    [UnitTest]
    public static async Task CancelledFilePickerPreservesEmptyState()
    {
        using var files = new TestDirectory();
        using var vm = Create(files, () => Task.FromResult<string?>(null));
        await vm.ImportCommand.ExecuteAsync();
        TestAssert.Equal("Import cancelled.", vm.StatusMessage);
        TestAssert.False(vm.IsBusy);
        TestAssert.False(vm.IsStatusError);
        TestAssert.False(vm.HasData);
        TestAssert.Equal("No usage loaded", vm.DataSource);
    }

    [UnitTest]
    public static async Task PickerAccessErrorGetsReadableMessage()
    {
        using var files = new TestDirectory();
        using var vm = Create(files, () => Task.FromException<string?>(new UnauthorizedAccessException("private details")));
        await vm.ImportCommand.ExecuteAsync();
        TestAssert.True(vm.IsStatusError);
        TestAssert.True(vm.StatusMessage.StartsWith("Access was denied.", StringComparison.Ordinal));
        TestAssert.False(vm.StatusMessage.Contains("private details", StringComparison.Ordinal));
        TestAssert.False(vm.IsBusy);
    }

    [UnitTest]
    public static async Task PickerIoErrorGetsReadableMessage()
    {
        using var files = new TestDirectory();
        using var vm = Create(files, () => Task.FromException<string?>(new IOException("private details")));
        await vm.ImportCommand.ExecuteAsync();
        TestAssert.True(vm.IsStatusError);
        TestAssert.True(vm.StatusMessage.StartsWith("The file could not be read or saved.", StringComparison.Ordinal));
        TestAssert.False(vm.IsBusy);
    }

    [UnitTest]
    public static async Task PickerCancellationIsHandledWithoutError()
    {
        using var files = new TestDirectory();
        using var vm = Create(files, () => Task.FromCanceled<string?>(new CancellationToken(true)));
        await vm.ImportCommand.ExecuteAsync();
        TestAssert.Equal("Operation cancelled.", vm.StatusMessage);
        TestAssert.False(vm.IsStatusError);
        TestAssert.False(vm.IsBusy);
    }

    [UnitTest]
    public static async Task BusyImportDisablesCompetingCommandsAndPublishesTransitions()
    {
        using var files = new TestDirectory();
        var picker = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var vm = Create(files, () => picker.Task);
        var states = new List<bool>();
        vm.CancelCommand.CanExecuteChanged += (_, _) => states.Add(vm.CancelCommand.CanExecute(null));
        var running = vm.ImportCommand.ExecuteAsync();
        try
        {
            TestAssert.True(vm.IsBusy);
            TestAssert.True(vm.CancelCommand.CanExecute(null));
            TestAssert.False(vm.LoadDemoCommand.CanExecute(null));
            TestAssert.False(vm.ApplyBillingScheduleCommand.CanExecute(null));
            TestAssert.False(vm.ResetScenarioCommand.CanExecute(null));
            await vm.LoadDemoCommand.ExecuteAsync();
            TestAssert.False(vm.HasData);
        }
        finally
        {
            picker.TrySetResult(null);
            await running;
        }
        TestAssert.SequenceEqual(new[] { true, false }, states);
        TestAssert.True(vm.LoadDemoCommand.CanExecute(null));
    }

    [UnitTest]
    public static async Task NullPlanClearsDetailsAndCostCharts()
    {
        using var files = new TestDirectory();
        using var vm = await Import(files, "Timestamp,kWh\n2025-01-01 00:00,10\n");
        vm.ChartModeIndex = 2;
        TestAssert.Equal(1, vm.ChartPoints.Count);
        vm.SelectedPlan = null;
        TestAssert.Equal("—", vm.EstimatedCostText);
        TestAssert.Equal("—", vm.AverageMonthlyText);
        TestAssert.Equal(0, vm.MonthlyBills.Count);
        TestAssert.Equal<MonthlyBillRowViewModel?>(null, vm.SelectedMonth);
        TestAssert.Equal(0, vm.ChartPoints.Count);
        TestAssert.Equal("Select a rate plan.", vm.SelectedBillBreakdown);
        TestAssert.Equal("Select a rate plan.", vm.ChartSubtitle);
    }

    [UnitTest]
    public static async Task MonthlyChartsRepresentUnrecordedMonthsAsGaps()
    {
        using var files = new TestDirectory();
        using var vm = await Import(files, "Timestamp,kWh\n2025-01-01 00:00,10\n2025-03-01 00:00,20\n");
        TestAssert.Equal(3, vm.ChartPoints.Count);
        TestAssert.Equal("Jan 25", vm.ChartPoints[0].Label);
        TestAssert.Equal(10d, vm.ChartPoints[0].Original);
        TestAssert.Equal("Feb 25", vm.ChartPoints[1].Label);
        TestAssert.False(vm.ChartPoints[1].OriginalAvailable);
        TestAssert.Equal(0d, vm.ChartPoints[1].Original);
        TestAssert.True(vm.ChartPoints[2].OriginalAvailable);
        TestAssert.Equal(20d, vm.ChartPoints[2].Original);
    }

    [UnitTest]
    public static async Task HourlyChartAveragesOnlyRecordedHours()
    {
        using var files = new TestDirectory();
        using var vm = await Import(files, "Timestamp,kWh\n2025-01-01 05:00,2\n2025-01-02 05:00,6\n2025-01-02 06:00,9\n");
        vm.ChartModeIndex = 1;
        TestAssert.Equal(24, vm.ChartPoints.Count);
        TestAssert.Equal(4d, vm.ChartPoints[5].Original);
        TestAssert.Equal(9d, vm.ChartPoints[6].Original);
        TestAssert.False(vm.ChartPoints[4].OriginalAvailable);
        TestAssert.True(vm.ChartPoints[5].OriginalAvailable);
        TestAssert.Equal("05:00", vm.ChartPoints[5].Label);
        TestAssert.Equal("kWh", vm.ChartUnit);
    }

    [UnitTest]
    public static async Task CostChartAndReplayUseSelectedPlanTotals()
    {
        using var files = new TestDirectory();
        using var vm = await Import(files, "Timestamp,kWh\n2025-01-01 00:00,10\n");
        vm.ChartModeIndex = 2;
        TestAssert.Equal("$", vm.ChartUnit);
        TestAssert.Equal("Jan 25", vm.ChartPoints.Single().Label);
        TestAssert.Equal(0.82d, vm.ChartPoints.Single().Original);
        vm.ChartModeIndex = 3;
        TestAssert.Equal("Jan 26", vm.ChartPoints.Single().Label);
        TestAssert.Equal(0.82d, vm.ChartPoints.Single().Original);
        TestAssert.True(vm.ChartSubtitle.Contains("one year later", StringComparison.Ordinal));
    }

    [UnitTest]
    public static async Task CostChartsIncludeScenarioValues()
    {
        using var files = new TestDirectory();
        using var vm = await Import(files, "Timestamp,kWh\n2025-01-01 00:00,10\n");
        vm.ReductionPercent = 50m;
        vm.ShiftPercent = 0m;
        await vm.RunScenarioCommand.ExecuteAsync();
        vm.ChartModeIndex = 2;
        TestAssert.Equal<double?>(0.41d, vm.ChartPoints.Single().Modified);
        TestAssert.Equal(0.82d, vm.ChartPoints.Single().Original);
    }

    [UnitTest]
    public static async Task WhitespaceScenarioNamesAreRejected()
    {
        using var files = new TestDirectory();
        using var vm = await Import(files, "Timestamp,kWh\n2025-01-01 00:00,10\n");
        vm.ScenarioName = "   ";
        await vm.RunScenarioCommand.ExecuteAsync();
        TestAssert.True(vm.IsStatusError);
        TestAssert.False(vm.HasScenario);
        TestAssert.Equal(0, vm.ScenarioHistory.Count);
        TestAssert.True(vm.StatusMessage.Contains("between 1 and 80", StringComparison.Ordinal));
    }

    [UnitTest]
    public static async Task ScenarioNamesLongerThanEightyCharactersAreRejected()
    {
        using var files = new TestDirectory();
        using var vm = await Import(files, "Timestamp,kWh\n2025-01-01 00:00,10\n");
        vm.ScenarioName = new string('x', 81);
        await vm.RunScenarioCommand.ExecuteAsync();
        TestAssert.True(vm.IsStatusError);
        TestAssert.False(vm.HasScenario);
    }

    [UnitTest]
    public static async Task ScenarioNamesAreTrimmedAndHistoryCapturesSelectedPlan()
    {
        using var files = new TestDirectory();
        using var vm = await Import(files, "Timestamp,kWh\n2025-01-01 00:00,10\n");
        vm.ScenarioName = "  My strategy  ";
        await vm.RunScenarioCommand.ExecuteAsync();
        TestAssert.False(vm.IsStatusError);
        TestAssert.Equal("My strategy", vm.ScenarioHistory.Single().Name);
        TestAssert.Equal(vm.SelectedPlan!.Name, vm.ScenarioHistory.Single().PlanName);
        TestAssert.True(vm.ScenarioSummary.StartsWith("My strategy", StringComparison.Ordinal));
    }

    [UnitTest]
    public static async Task ScenarioHistoryRetainsOnlyTheNewestTwentyEntries()
    {
        using var files = new TestDirectory();
        using var vm = await Import(files, "Timestamp,kWh\n2025-01-01 00:00,10\n");
        for (var index = 0; index < 21; index++)
        {
            vm.ScenarioName = "Scenario " + index;
            await vm.RunScenarioCommand.ExecuteAsync();
        }
        TestAssert.Equal(20, vm.ScenarioHistory.Count);
        TestAssert.Equal("Scenario 20", vm.ScenarioHistory[0].Name);
        TestAssert.Equal("Scenario 1", vm.ScenarioHistory[^1].Name);
    }

    [UnitTest]
    public static async Task ResetScenarioRestoresDefaultsAndRetainsHistory()
    {
        using var files = new TestDirectory();
        using var vm = await Import(files, "Timestamp,kWh\n2025-01-01 00:00,10\n");
        vm.ScenarioName = "Custom";
        vm.ReductionPercent = 30;
        vm.ShiftPercent = 80;
        vm.ShiftHours = -3;
        vm.SourceStartHour = 1;
        vm.SourceEndHour = 7;
        await vm.RunScenarioCommand.ExecuteAsync();
        vm.ResetScenarioCommand.Execute(null);
        TestAssert.False(vm.HasScenario);
        TestAssert.Equal(1, vm.ScenarioHistory.Count);
        TestAssert.Equal("My energy strategy", vm.ScenarioName);
        TestAssert.Equal(10m, vm.ReductionPercent);
        TestAssert.Equal(50m, vm.ShiftPercent);
        TestAssert.Equal(5, vm.ShiftHours);
        TestAssert.Equal(14, vm.SourceStartHour);
        TestAssert.Equal(19, vm.SourceEndHour);
        TestAssert.True(vm.ChartPoints.All(point => point.Modified is null));
        TestAssert.Equal("—", vm.ScenarioSavingsText);
    }

    [UnitTest]
    public static async Task ZeroCostScenarioSummaryAvoidsDivisionByZero()
    {
        using var files = new TestDirectory();
        using var vm = await Import(files, "Timestamp,kWh\n2025-01-01 00:00,0\n");
        await vm.RunScenarioCommand.ExecuteAsync();
        TestAssert.False(vm.IsStatusError);
        TestAssert.Equal("$0.00", vm.ScenarioCostText);
        TestAssert.Equal("$0.00", vm.ScenarioSavingsText);
        TestAssert.True(vm.ScenarioSummary.Contains(0m.ToString("0.0", CultureInfo.CurrentCulture) + "%", StringComparison.Ordinal));
    }

    [UnitTest]
    public static async Task BillingEditorAcceptsHeaderBlankLinesAndTrimmedFields()
    {
        using var files = new TestDirectory();
        using var vm = Create(files);
        vm.BillingModeIndex = (int)BillingMode.Actual;
        vm.BillingPeriodText = "\nBillingStart,BillingEnd,BillingMonth\n 2025-01-01 , 2025-02-01 , 2025-01 \n\n";
        await vm.ApplyBillingScheduleCommand.ExecuteAsync();
        TestAssert.False(vm.IsStatusError, vm.StatusMessage);
        TestAssert.Equal("2025-01-01,2025-02-01,2025-01", vm.BillingPeriodText);
        TestAssert.Equal("Actual billing dates · 1 saved period", vm.BillingScheduleSummary);
        TestAssert.True(vm.IsActualBilling);
        TestAssert.False(vm.IsEstimatedBilling);
    }

    [UnitTest]
    public static async Task BillingEditorReportsPhysicalRowOfMalformedInput()
    {
        using var files = new TestDirectory();
        using var vm = Create(files);
        vm.BillingModeIndex = (int)BillingMode.Actual;
        vm.BillingPeriodText = "BillingStart,BillingEnd,BillingMonth\n\n2025-01-01,invalid,2025-01";
        await vm.ApplyBillingScheduleCommand.ExecuteAsync();
        TestAssert.True(vm.IsStatusError);
        TestAssert.True(vm.StatusMessage.Contains("row 3", StringComparison.Ordinal));
        TestAssert.Equal("Calendar-month estimate", vm.BillingScheduleSummary);
        TestAssert.False(System.IO.File.Exists(Path.Combine(files.StorageDirectory, "billing-schedule.json")));
    }

    [UnitTest]
    public static async Task BillingEditorRejectsOverlongInputBeforeParsing()
    {
        using var files = new TestDirectory();
        using var vm = Create(files);
        vm.BillingModeIndex = (int)BillingMode.Actual;
        vm.BillingPeriodText = new string(' ', 16385);
        await vm.ApplyBillingScheduleCommand.ExecuteAsync();
        TestAssert.True(vm.IsStatusError);
        TestAssert.True(vm.StatusMessage.Contains("16,384", StringComparison.Ordinal));
    }

    [UnitTest]
    public static void BillingEditorNormalizesNullTextAndRaisesModeProperties()
    {
        using var files = new TestDirectory();
        using var vm = Create(files);
        var names = new List<string?>();
        vm.PropertyChanged += (_, args) => names.Add(args.PropertyName);
        vm.BillingPeriodText = null!;
        TestAssert.Equal("", vm.BillingPeriodText);
        vm.BillingModeIndex = (int)BillingMode.Estimated;
        TestAssert.True(vm.IsEstimatedBilling);
        TestAssert.False(vm.IsActualBilling);
        TestAssert.True(names.Contains(nameof(vm.IsEstimatedBilling)));
        TestAssert.True(names.Contains(nameof(vm.IsActualBilling)));
    }

    [UnitTest]
    public static async Task InvalidEstimatedClosingDayKeepsAppliedSchedule()
    {
        using var files = new TestDirectory();
        using var vm = Create(files);
        vm.BillingModeIndex = (int)BillingMode.Estimated;
        vm.BillingClosingDay = 32;
        await vm.ApplyBillingScheduleCommand.ExecuteAsync();
        TestAssert.True(vm.IsStatusError);
        TestAssert.Equal("Calendar-month estimate", vm.BillingScheduleSummary);
        TestAssert.False(vm.IsBusy);
    }

    [UnitTest]
    public static async Task ActualPeriodsOutsideUsageGiveExclusionNoticeAndNoEstimates()
    {
        using var files = new TestDirectory();
        using var vm = await Import(files, "Timestamp,kWh\n2025-01-01 00:00,10\n");
        vm.BillingModeIndex = (int)BillingMode.Actual;
        vm.BillingPeriodText = "2025-02-01,2025-03-01,2025-02";
        await vm.ApplyBillingScheduleCommand.ExecuteAsync();
        TestAssert.False(vm.IsStatusError, vm.StatusMessage);
        TestAssert.Equal("No estimate available", vm.RecommendationText);
        TestAssert.Equal("—", vm.EstimatedCostText);
        TestAssert.Equal(0, vm.MonthlyBills.Count);
        TestAssert.True(vm.HasBillingNotice);
        TestAssert.True(vm.BillingNotice.Contains("1 recorded hours fall outside", StringComparison.Ordinal));
        TestAssert.True(vm.BillingNotice.Contains("One saved billing period has no recorded readings.", StringComparison.Ordinal));
    }

    [UnitTest]
    public static async Task CorruptBillingSettingsFallBackToCalendarMonthsWithNotice()
    {
        using var files = new TestDirectory();
        await new DataManager(files.StorageDirectory).SaveAsync([new UsageData(new DateTime(2025, 1, 1), 10m)]);
        await System.IO.File.WriteAllTextAsync(Path.Combine(files.StorageDirectory, "billing-schedule.json"), "{broken");
        using var vm = Create(files);
        await vm.InitializeAsync();
        TestAssert.False(vm.IsStatusError, vm.StatusMessage);
        TestAssert.Equal("$0.82", vm.EstimatedCostText);
        TestAssert.Equal("Calendar-month estimate", vm.BillingScheduleSummary);
        TestAssert.True(vm.BillingNotice.Contains("Saved billing settings could not be loaded.", StringComparison.Ordinal));
        await vm.ApplyBillingScheduleCommand.ExecuteAsync();
        TestAssert.False(vm.BillingNotice.Contains("Saved billing settings could not be loaded.", StringComparison.Ordinal));
    }

    [UnitTest]
    public static async Task CorruptUsageStorageReportsFailureWithoutReplacingItWithDemo()
    {
        using var files = new TestDirectory();
        Directory.CreateDirectory(files.StorageDirectory);
        var path = Path.Combine(files.StorageDirectory, "usage-data.json");
        await System.IO.File.WriteAllTextAsync(path, "{broken");
        using var vm = Create(files);
        await vm.InitializeAsync();
        TestAssert.True(vm.IsStatusError);
        TestAssert.False(vm.HasData);
        TestAssert.False(vm.IsBusy);
        TestAssert.Equal("{broken", await System.IO.File.ReadAllTextAsync(path));
    }

    [UnitTest]
    public static async Task BillHistoryPickerCancellationPreservesEditor()
    {
        using var files = new TestDirectory();
        using var vm = Create(files, billPicker: () => Task.FromResult<string?>(null));
        vm.BillingPeriodText = "draft";
        TestAssert.True(vm.ImportBillHistoryCommand.CanExecute(null));
        await vm.ImportBillHistoryCommand.ExecuteAsync();
        TestAssert.Equal("draft", vm.BillingPeriodText);
        TestAssert.Equal("", vm.BillingImportMessage);
        TestAssert.False(vm.IsBusy);
        TestAssert.False(vm.IsStatusError);
    }

    [UnitTest]
    public static void PlanRowsExposeImplementedAndUnavailableMetadata()
    {
        var implemented = new ResidentialServicePlan();
        var row = new PlanRowViewModel(implemented);
        TestAssert.Equal(implemented.PlanId, row.PlanId);
        TestAssert.Equal(implemented.Name, row.Name);
        TestAssert.Equal(implemented.Description, row.Description);
        TestAssert.True(row.IsImplemented);
        TestAssert.Equal("—", row.CostText);
        var unavailable = new PlanRowViewModel(new PlaceholderRatePlan("quote", "Quote", "Requires quote"));
        TestAssert.False(unavailable.IsImplemented);
        TestAssert.Equal("Requires quote", unavailable.Description);
    }

    [UnitTest]
    public static void CalendarMonthRowsFormatCostsAndCharges()
    {
        var bill = new MonthlyBill(new DateTime(2025, 1, 1), 10m, [new BillLineItem("Energy", 10m, 0.082m, 0.82m)]);
        var row = new MonthlyBillRowViewModel(bill);
        TestAssert.Equal(bill.Month, row.Month);
        TestAssert.Equal<BillingPeriod?>(null, row.Period);
        TestAssert.Equal("January 2025", row.MonthLabel);
        TestAssert.Equal("$0.82", row.CostText);
        TestAssert.Equal("", row.CoverageText);
        TestAssert.True(row.Breakdown.Contains("10.000 kWh × $0.082/kWh = $0.82", StringComparison.Ordinal));
        TestAssert.True(row.Breakdown.Contains("Service charges, fuel adjustments, riders and taxes are excluded.", StringComparison.Ordinal));
    }

    [UnitTest]
    public static void CompletePeriodRowsIncludeDailyAverages()
    {
        var period = new BillingPeriod(new DateOnly(2025, 1, 1), new DateOnly(2025, 1, 3), new DateOnly(2025, 1, 1));
        var bill = new MonthlyBill(new DateTime(2025, 1, 1), 20m, [new BillLineItem("Energy", 20m, 0.1m, 2m)])
        { Period = period, RecordedHours = 48, ExpectedHours = 48 };
        var row = new MonthlyBillRowViewModel(bill);
        TestAssert.Equal(period, row.Period);
        TestAssert.Equal("Jan 1 – Jan 3, 2025", row.MonthLabel);
        TestAssert.Equal("2 days · 48/48 recorded hours", row.CoverageText);
        TestAssert.True(row.Breakdown.Contains("kWh/day", StringComparison.Ordinal));
        TestAssert.True(row.Breakdown.Contains("$1.00/day estimated cost", StringComparison.Ordinal));
    }

    [UnitTest]
    public static void PartialPeriodRowsSuppressDailyAverages()
    {
        var bill = new MonthlyBill(new DateTime(2025, 1, 1), 20m, [])
        {
            Period = new BillingPeriod(new DateOnly(2025, 1, 1), new DateOnly(2025, 1, 3), new DateOnly(2025, 1, 1)),
            RecordedHours = 1, ExpectedHours = 48
        };
        var row = new MonthlyBillRowViewModel(bill);
        TestAssert.True(row.CoverageText.EndsWith(" · partial", StringComparison.Ordinal));
        TestAssert.False(row.Breakdown.Contains("kWh/day", StringComparison.Ordinal));
    }

    [UnitTest]
    public static void CrossYearPeriodLabelsShowBothYears()
    {
        var row = new MonthlyBillRowViewModel(new MonthlyBill(new DateTime(2025, 1, 1), 0, [])
        { Period = new BillingPeriod(new DateOnly(2024, 12, 20), new DateOnly(2025, 1, 20), new DateOnly(2025, 1, 1)) });
        TestAssert.Equal("Dec 20, 2024 – Jan 20, 2025", row.MonthLabel);
    }

    [UnitTest]
    public static void DemandChargesUseKilowattsInBillRows()
    {
        var row = new MonthlyBillRowViewModel(new MonthlyBill(new DateTime(2025, 1, 1), 10m,
            [BillLineItem.ForDemand("Demand", 3m, 12.44m)]));
        TestAssert.True(row.Breakdown.Contains("3.000 kW × $12.44/kW = $37.32", StringComparison.Ordinal));
        TestAssert.Equal("$37.32", row.CostText);
    }

    [UnitTest]
    public static void BillRowCurrencyRemainsUsDollarsUnderOtherCultures()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            var row = new MonthlyBillRowViewModel(new MonthlyBill(new DateTime(2025, 1, 1), 10m,
                [new BillLineItem("Energy", 10m, 0.125m, 1.25m)]));
            TestAssert.Equal("$1.25", row.CostText);
            TestAssert.Equal("January 2025", row.MonthLabel);
            TestAssert.True(row.Breakdown.Contains("10.000 kWh × $0.125/kWh = $1.25", StringComparison.Ordinal));
        }
        finally { CultureInfo.CurrentCulture = originalCulture; }
    }

    [UnitTest]
    public static void ScenarioHistoryRowsHaveValueSemanticsAndPlanName()
    {
        var row = new ScenarioHistoryRowViewModel("Name", "Settings", "$1.00", "$0.50") { PlanName = "Plan" };
        TestAssert.Equal(row, row with { });
        TestAssert.Equal("Plan", row.PlanName);
        TestAssert.Equal("$0.50", row.SavingsText);
    }

    [UnitTest]
    public static void ChartPointDefaultsPreserveMissingScenarioDistinction()
    {
        var point = new ChartPoint("January", 0d);
        TestAssert.True(point.OriginalAvailable);
        TestAssert.Equal<double?>(null, point.Modified);
        var missingOriginal = point with { OriginalAvailable = false, Modified = 0d };
        TestAssert.False(missingOriginal.OriginalAvailable);
        TestAssert.Equal<double?>(0d, missingOriginal.Modified);
        TestAssert.Equal("January", missingOriginal.Label);
    }

    [UnitTest]
    public static void ViewLocatorMatchesOnlyViewModelsAndHandlesNullBuild()
    {
        var locator = new ViewLocator();
        TestAssert.False(locator.Match(null));
        TestAssert.False(locator.Match(new object()));
        TestAssert.True(locator.Match(new PlanRowViewModel(new ResidentialServicePlan())));
        TestAssert.True(locator.Build(null) is null);
    }

    private static MainViewModel Create(TestDirectory files, Func<Task<string?>>? picker = null,
        Func<Task<string?>>? billPicker = null) => new(picker,
        new AppController(new DataManager(files.StorageDirectory), new RateCalculator()), billPicker);

    private static async Task<MainViewModel> Import(TestDirectory files, string csv)
    {
        var path = files.File("desktop-usage.csv", csv);
        var vm = Create(files, () => Task.FromResult<string?>(path));
        await vm.ImportCommand.ExecuteAsync();
        TestAssert.False(vm.IsStatusError, vm.StatusMessage);
        return vm;
    }

    private sealed class ObservableTestPoints : IEnumerable<ChartPoint>, INotifyCollectionChanged
    {
        private readonly List<ChartPoint> _points = [];
        private NotifyCollectionChangedEventHandler? _changed;
        public int SubscriberCount => _changed?.GetInvocationList().Length ?? 0;
        public event NotifyCollectionChangedEventHandler? CollectionChanged
        {
            add => _changed += value;
            remove => _changed -= value;
        }

        public void Add(ChartPoint point)
        {
            _points.Add(point);
            _changed?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, point));
        }

        public void Clear()
        {
            _points.Clear();
            _changed?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }

        public IEnumerator<ChartPoint> GetEnumerator() => _points.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
