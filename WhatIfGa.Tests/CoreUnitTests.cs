using System.Globalization;
using WhatIfGa.Core.Models;
using WhatIfGa.Core.Services;

namespace WhatIfGa.Tests;

internal static class CoreUnitTests
{
    private static readonly DateTime January = new(2025, 1, 1);

    [UnitTest]
    public static void UsageData_ExposesTimestampComponentsAndValueEquality()
    {
        var row = new UsageData(new DateTime(2025, 8, 7, 18, 0, 0), 1.25m, 72m);
        TestAssert.Equal(2025, row.Year);
        TestAssert.Equal(8, row.Month);
        TestAssert.Equal(7, row.Day);
        TestAssert.Equal(18, row.Hour);
        TestAssert.Equal(row, new UsageData(row.Timestamp, 1.25m, 72m));
        TestAssert.Equal<decimal?>(null, new UsageData(January, 0m).Temp);
    }

    [UnitTest]
    public static void UsageValidation_AcceptsHourlyBoundsAndUnsortedHistory()
    {
        var rows = new UsageData[] { new(January.AddHours(1), 100000m, -100m), new(January, 0m) };
        TestAssert.Equal(0, UsageValidation.GetErrors(rows).Count);
    }

    [UnitTest]
    public static void UsageValidation_RejectsEmptyHistory()
        => TestAssert.True(UsageValidation.GetErrors([]).Any(error => error.Contains("no usage", StringComparison.OrdinalIgnoreCase)));

    [UnitTest]
    public static void UsageValidation_RejectsNullRecord()
        => TestAssert.True(UsageValidation.GetErrors([null!]).Any(error => error.Contains("null", StringComparison.OrdinalIgnoreCase)));

    [UnitTest]
    public static void UsageValidation_RejectsNegativeAndExcessiveEnergy()
    {
        foreach (var kwh in new[] { -0.0001m, 100000.0001m })
            TestAssert.True(UsageValidation.GetErrors([new(January, kwh)]).Count > 0, $"Accepted {kwh} kWh.");
    }

    [UnitTest]
    public static void UsageValidation_RejectsMinuteSecondAndFractionalHourTimestamps()
    {
        foreach (var timestamp in new[] { January.AddMinutes(1), January.AddSeconds(1), January.AddTicks(1) })
            TestAssert.True(UsageValidation.GetErrors([new(timestamp, 1m)]).Count > 0);
    }

    [UnitTest]
    public static void UsageValidation_RejectsUtcAndLocalTimestampKinds()
    {
        foreach (var kind in new[] { DateTimeKind.Utc, DateTimeKind.Local })
            TestAssert.True(UsageValidation.GetErrors([new(DateTime.SpecifyKind(January, kind), 1m)]).Count > 0);
    }

    [UnitTest]
    public static void UsageValidation_RejectsDuplicateHourWithDifferentEnergy()
        => TestAssert.True(UsageValidation.GetErrors([new(January, 1m), new(January, 2m)])
            .Any(error => error.Contains("Duplicate", StringComparison.Ordinal)));

    [UnitTest]
    public static void UsageValidation_AcceptsExactlyOneLeapYearOfHourlyRecords()
    {
        var start = new DateTime(2024, 1, 1);
        var rows = Enumerable.Range(0, 8784).Select(hour => new UsageData(start.AddHours(hour), 1m)).ToArray();
        TestAssert.Equal(0, UsageValidation.GetErrors(rows).Count);
    }

    [UnitTest]
    public static void UsageValidation_RejectsRecordCountAboveLeapYearLimit()
    {
        var rows = Enumerable.Range(0, 8785).Select(hour => new UsageData(January.AddHours(hour), 1m)).ToArray();
        TestAssert.True(UsageValidation.GetErrors(rows).Any(error => error.Contains("At most", StringComparison.Ordinal)));
    }

    [UnitTest]
    public static void UsageValidation_RejectsExactly366DaySpan()
    {
        TestAssert.Equal(0, UsageValidation.GetErrors([new(January, 1m), new(January.AddDays(366).AddHours(-1), 1m)]).Count);
        TestAssert.True(UsageValidation.GetErrors([new(January, 1m), new(January.AddDays(366), 1m)]).Count > 0);
    }

    [UnitTest]
    public static void BillingPeriod_UsesInclusiveStartExclusiveEndAndLeapDays()
    {
        var period = new BillingPeriod(new DateOnly(2024, 2, 1), new DateOnly(2024, 3, 1), new DateOnly(2024, 3, 1));
        TestAssert.Equal(29, period.Days);
        TestAssert.True(period.Contains(new DateOnly(2024, 2, 1)));
        TestAssert.True(period.Contains(new DateOnly(2024, 2, 29)));
        TestAssert.False(period.Contains(new DateOnly(2024, 1, 31)));
        TestAssert.False(period.Contains(new DateOnly(2024, 3, 1)));
    }

    [UnitTest]
    public static void BillingSchedule_DefaultUsesCalendarMonths()
    {
        TestAssert.Equal(BillingMode.CalendarMonths, BillingSchedule.Default.Mode);
        TestAssert.Equal(1, BillingSchedule.Default.ClosingDay);
        TestAssert.Equal(0, BillingSchedule.Default.Periods.Count);
    }

    [UnitTest]
    public static void BillingCalendar_RejectsNullDataAndSchedule()
    {
        TestAssert.Throws<ArgumentNullException>(() => BillingCalendar.Validate(null!));
        TestAssert.Throws<ArgumentNullException>(() => BillingCalendar.Build(null!, BillingSchedule.Default));
    }

    [UnitTest]
    public static void BillingCalendar_RejectsUndefinedModeAndInvalidEstimatedClosingDay()
    {
        TestAssert.Throws<ArgumentException>(() => BillingCalendar.Validate(new((BillingMode)99, 1, [])));
        foreach (var day in new[] { 0, 32, -1 })
            TestAssert.Throws<ArgumentException>(() => BillingCalendar.Validate(new(BillingMode.Estimated, day, [])));
        TestAssert.Equal(31, BillingCalendar.Validate(new(BillingMode.Estimated, 31, [])).ClosingDay);
    }

    [UnitTest]
    public static void BillingCalendar_RejectsActualScheduleWithoutPeriods()
    {
        TestAssert.Throws<ArgumentException>(() => BillingCalendar.Validate(new(BillingMode.Actual, 1, [])));
        TestAssert.Throws<ArgumentException>(() => BillingCalendar.Validate(new(BillingMode.Actual, 1, null!)));
    }

    [UnitTest]
    public static void BillingCalendar_NormalizesNullPeriodsForCalendarMode()
        => TestAssert.Equal(0, BillingCalendar.Validate(new(BillingMode.CalendarMonths, 1, null!)).Periods.Count);

    [UnitTest]
    public static void BillingCalendar_RejectsNullZeroLengthAndReversedPeriods()
    {
        var start = new DateOnly(2025, 1, 1);
        foreach (var period in new BillingPeriod?[] { null, new(start, start, start), new(start.AddDays(1), start, start) })
            TestAssert.Throws<ArgumentException>(() => BillingCalendar.Validate(new(BillingMode.Actual, 1, [period!])));
    }

    [UnitTest]
    public static void BillingCalendar_RejectsPeriodLongerThan366Days()
    {
        var start = new DateOnly(2025, 1, 1);
        TestAssert.Equal(366, BillingCalendar.Validate(new(BillingMode.Actual, 1, [new(start, start.AddDays(366), start)])).Periods[0].Days);
        TestAssert.Throws<ArgumentException>(() => BillingCalendar.Validate(new(BillingMode.Actual, 1, [new(start, start.AddDays(367), start)])));
    }

    [UnitTest]
    public static void BillingCalendar_RejectsBillingMonthThatIsNotFirstDay()
        => TestAssert.Throws<ArgumentException>(() => BillingCalendar.Validate(new(BillingMode.Actual, 1,
            [new(new(2025, 1, 1), new(2025, 2, 1), new(2025, 2, 2))])));

    [UnitTest]
    public static void BillingCalendar_RejectsMoreThan366Periods()
    {
        var start = new DateOnly(2025, 1, 1);
        var periods = Enumerable.Range(0, 367).Select(day => new BillingPeriod(start.AddDays(day), start.AddDays(day + 1), start)).ToArray();
        TestAssert.Throws<ArgumentException>(() => BillingCalendar.Validate(new(BillingMode.Actual, 1, periods)));
        TestAssert.Equal(366, BillingCalendar.Validate(new(BillingMode.Actual, 1, periods.Take(366).ToArray())).Periods.Count);
    }

    [UnitTest]
    public static void BillingCalendar_SortsWithoutMutatingCallerAndAllowsAdjacentPeriods()
    {
        var first = new BillingPeriod(new(2025, 1, 1), new(2025, 2, 1), new(2025, 1, 1));
        var second = new BillingPeriod(first.End, new(2025, 3, 1), new(2025, 2, 1));
        BillingPeriod[] input = [second, first];
        var result = BillingCalendar.Validate(new(BillingMode.Actual, 1, input));
        TestAssert.SequenceEqual(new[] { first, second }, result.Periods);
        TestAssert.Equal(second, input[0]);
        input[1] = second;
        TestAssert.Equal(first, result.Periods[0]);
    }

    [UnitTest]
    public static void BillingCalendar_RejectsOverlappingPeriodsRegardlessOfInputOrder()
    {
        var first = new BillingPeriod(new(2025, 1, 1), new(2025, 2, 1), new(2025, 1, 1));
        var overlap = new BillingPeriod(new(2025, 1, 31), new(2025, 3, 1), new(2025, 2, 1));
        TestAssert.Throws<ArgumentException>(() => BillingCalendar.Validate(new(BillingMode.Actual, 1, [overlap, first])));
        TestAssert.Throws<ArgumentException>(() => BillingCalendar.Validate(new(BillingMode.Actual, 1, [first, first])));
    }

    [UnitTest]
    public static void BillingCalendar_EmptyHistoryCreatesNoCalendarOrEstimatedPeriods()
    {
        TestAssert.Equal(0, BillingCalendar.Build([], BillingSchedule.Default).Count);
        TestAssert.Equal(0, BillingCalendar.Build([], new(BillingMode.Estimated, 15, [])).Count);
    }

    [UnitTest]
    public static void BillingCalendar_ActualPeriodsRemainAvailableWithoutUsage()
    {
        var period = new BillingPeriod(new(2025, 1, 1), new(2025, 2, 1), new(2025, 1, 1));
        TestAssert.SequenceEqual(new[] { period }, BillingCalendar.Build([], new(BillingMode.Actual, 1, [period])));
    }

    [UnitTest]
    public static void BillingCalendar_CalendarPeriodsAreUniqueAndSortedAcrossYears()
    {
        var periods = BillingCalendar.Build([new(new(2025, 1, 5), 1m), new(new(2024, 12, 31), 2m), new(new(2025, 1, 6), 3m)], BillingSchedule.Default);
        TestAssert.Equal(2, periods.Count);
        TestAssert.Equal(new DateOnly(2024, 12, 1), periods[0].Start);
        TestAssert.Equal(new DateOnly(2025, 1, 1), periods[0].End);
        TestAssert.Equal(new DateOnly(2025, 2, 1), periods[1].End);
    }

    [UnitTest]
    public static void BillingCalendar_EstimatedPeriodsHandleLeapFebruaryAndBoundaryDay()
    {
        var periods = BillingCalendar.Build([new(new(2024, 2, 28), 1m), new(new(2024, 2, 29), 1m)], new(BillingMode.Estimated, 31, []));
        TestAssert.Equal(2, periods.Count);
        TestAssert.Equal(new DateOnly(2024, 1, 31), periods[0].Start);
        TestAssert.Equal(new DateOnly(2024, 2, 29), periods[0].End);
        TestAssert.Equal(new DateOnly(2024, 3, 31), periods[1].End);
        TestAssert.Equal(new DateOnly(2024, 3, 1), periods[1].BillingMonth);
    }

    [UnitTest]
    public static void BillingCalendar_EstimatedPeriodsHandleMinimumDate()
    {
        var period = BillingCalendar.Build([new(DateTime.MinValue, 1m)], new(BillingMode.Estimated, 15, [])).Single();
        TestAssert.Equal(DateOnly.MinValue, period.Start);
        TestAssert.Equal(new DateOnly(1, 1, 15), period.End);
        TestAssert.Equal(14, period.Days);
    }

    [UnitTest]
    public static void BillingCalendar_FinalCalendarMonthIncludesDecember31Year9999()
    {
        var period = BillingCalendar.Build([new(new(9999, 12, 31, 23, 0, 0), 1m)], BillingSchedule.Default).Single();
        TestAssert.Equal(31, period.Days);
        TestAssert.True(period.Contains(DateOnly.MaxValue));
        TestAssert.Equal(new DateOnly(9999, 12, 1), period.Start);
    }

    [UnitTest]
    public static void BillingCalendar_FinalEstimatedDayIncludesMaximumDate()
    {
        var period = BillingCalendar.Build([new(new(9999, 12, 31, 23, 0, 0), 1m)], new(BillingMode.Estimated, 31, [])).Single();
        TestAssert.Equal(1, period.Days);
        TestAssert.True(period.Contains(DateOnly.MaxValue));
    }

    [UnitTest]
    public static void Scenario_EmptyInputProducesEmptyOutput()
        => TestAssert.Equal(0, new UsageScenario().Apply([]).Count);

    [UnitTest]
    public static void Scenario_RejectsNullInputAndNegativeUsage()
    {
        TestAssert.Throws<ArgumentNullException>(() => new UsageScenario().Apply(null!));
        TestAssert.Throws<ArgumentException>(() => new UsageScenario().Apply([new(January, -0.01m)]));
    }

    [UnitTest]
    public static void Scenario_RejectsAllInvalidSettings()
    {
        UsageScenario[] scenarios =
        [
            new() { ReductionPercent = -0.01m }, new() { ReductionPercent = 100.01m },
            new() { ShiftPercent = -0.01m }, new() { ShiftPercent = 100.01m },
            new() { ShiftHours = -24 }, new() { ShiftHours = 24 },
            new() { SourceStartHour = -1 }, new() { SourceStartHour = 24 },
            new() { SourceEndHour = -1 }, new() { SourceEndHour = 25 }
        ];
        foreach (var scenario in scenarios)
            TestAssert.Throws<ArgumentOutOfRangeException>(() => scenario.Apply([new(January, 1m)]));
    }

    [UnitTest]
    public static void Scenario_EqualWindowEndpointsMeanEntireDay()
    {
        var result = new UsageScenario { SourceStartHour = 6, SourceEndHour = 6, ShiftHours = 1, ShiftPercent = 100m }
            .Apply([new(January, 1m), new(January.AddHours(12), 2m)]);
        TestAssert.Equal(1m, result.Single(row => row.Hour == 1).KWh);
        TestAssert.Equal(2m, result.Single(row => row.Hour == 13).KWh);
        TestAssert.Equal(0m, result.Single(row => row.Hour == 0).KWh);
    }

    [UnitTest]
    public static void Scenario_WrappingWindowIncludesLateAndEarlyHoursOnly()
    {
        var scenario = new UsageScenario { SourceStartHour = 22, SourceEndHour = 2, ShiftHours = 4, ShiftPercent = 100m };
        var result = scenario.Apply([new(January.AddHours(22), 1m), new(January.AddHours(1), 2m), new(January.AddHours(2), 3m)]);
        TestAssert.Equal(4m, result.Single(row => row.Hour == 2).KWh);
        TestAssert.Equal(2m, result.Single(row => row.Hour == 5).KWh);
        TestAssert.Equal(6m, result.Sum(row => row.KWh));
    }

    [UnitTest]
    public static void Scenario_NegativeShiftWrapsWithinOriginalDay()
    {
        var timestamp = new DateTime(2025, 1, 1, 1, 0, 0);
        var result = new UsageScenario { SourceStartHour = 0, SourceEndHour = 24, ShiftHours = -3, ShiftPercent = 100m }.Apply([new(timestamp, 5m)]);
        TestAssert.Equal(5m, result.Single(row => row.Hour == 22).KWh);
        TestAssert.True(result.All(row => row.Timestamp.Date == timestamp.Date));
    }

    [UnitTest]
    public static void Scenario_FullReductionLeavesZeroEnergyAndPreservesOriginalData()
    {
        UsageData[] original = [new(January, 5m, 63m), new(January.AddHours(1), 7m)];
        var result = new UsageScenario { ReductionPercent = 100m, ShiftPercent = 100m, ShiftHours = 1, SourceStartHour = 0, SourceEndHour = 24 }.Apply(original);
        TestAssert.Equal(0m, result.Sum(row => row.KWh));
        TestAssert.Equal(12m, original.Sum(row => row.KWh));
        TestAssert.Equal(2, result.Count);
    }

    [UnitTest]
    public static void Scenario_ZeroShiftHoursDoesNotDuplicateEnergyOrDropTemperature()
    {
        var result = new UsageScenario { ShiftPercent = 75m, ShiftHours = 0, SourceStartHour = 0, SourceEndHour = 24 }
            .Apply([new(January, 4m, 71m)]);
        TestAssert.Equal(1, result.Count);
        TestAssert.Equal(4m, result[0].KWh);
        TestAssert.Equal<decimal?>(71m, result[0].Temp);
    }

    [UnitTest]
    public static void Scenario_ShiftedEnergyPreservesExistingTargetTemperature()
    {
        var result = new UsageScenario { ShiftPercent = 50m, ShiftHours = 2, SourceStartHour = 0, SourceEndHour = 1 }
            .Apply([new(January, 4m, 61m), new(January.AddHours(2), 3m, 75m)]);
        TestAssert.Equal(5m, result.Single(row => row.Hour == 2).KWh);
        TestAssert.Equal<decimal?>(75m, result.Single(row => row.Hour == 2).Temp);
        TestAssert.Equal<decimal?>(61m, result.Single(row => row.Hour == 0).Temp);
    }

    [UnitTest]
    public static void Scenario_NewTargetHasNoInventedTemperature()
    {
        var result = new UsageScenario { ShiftPercent = 100m, ShiftHours = 1, SourceStartHour = 0, SourceEndHour = 1 }.Apply([new(January, 4m, 61m)]);
        TestAssert.Equal<decimal?>(null, result.Single(row => row.Hour == 1).Temp);
    }

    [UnitTest]
    public static void Scenario_CancellationIsHonoredForNonemptyInput()
        => TestAssert.Throws<OperationCanceledException>(() => new UsageScenario().Apply([new(January, 1m)], new CancellationToken(true)));

    [UnitTest]
    public static void Scenario_CancelledEmptyInputStillHonorsCancellation()
        => TestAssert.Throws<OperationCanceledException>(() => new UsageScenario().Apply([], new CancellationToken(true)));

    [UnitTest]
    public static void Scenario_CostDifferenceUsesMatchingPlanAndCanBeNegative()
    {
        var scenario = new UsageScenario
        {
            OriginalCosts = [Estimate("a", 10m), Estimate("b", 20m)],
            ModifiedCosts = [Estimate("b", 25m), Estimate("a", 8m)]
        };
        TestAssert.Equal<decimal?>(2m, scenario.GetCostDifference("a"));
        TestAssert.Equal<decimal?>(-5m, scenario.GetCostDifference("b"));
        TestAssert.Equal<decimal?>(null, scenario.GetCostDifference("missing"));
        scenario.ModifiedCosts = [];
        TestAssert.Equal<decimal?>(null, scenario.GetCostDifference("a"));
    }

    [UnitTest]
    public static void BillLineItem_DemandHasPowerQuantityAndEnergyHasEnergyQuantity()
    {
        var demand = BillLineItem.ForDemand("Demand", 2.5m, 12.44m);
        TestAssert.Equal(2.5m, demand.Quantity);
        TestAssert.Equal(31.10m, demand.Amount);
        TestAssert.Equal(0m, demand.KWh);
        TestAssert.Equal("kW", demand.Unit);
        var energy = new BillLineItem("Energy", 3m, 0.078m, 0.234m);
        TestAssert.Equal(3m, energy.Quantity);
        TestAssert.Equal<decimal?>(null, energy.DemandKW);
        TestAssert.Equal("kWh", energy.Unit);
    }

    [UnitTest]
    public static void MonthlyBill_RoundsAggregateAwayFromZero()
    {
        var positive = new MonthlyBill(January, 1m, [new("A", 1m, 1m, 0.0025m), new("B", 1m, 1m, 0.0025m)]);
        TestAssert.Equal(0.01m, positive.TotalCost);
        var negative = new MonthlyBill(January, 0m, [new("Credit", 0m, 0m, -0.005m)]);
        TestAssert.Equal(-0.01m, negative.TotalCost);
    }

    [UnitTest]
    public static void MonthlyBill_UsesPeriodDaysAndMarksOnlyMissingCoveragePartial()
    {
        var bill = new MonthlyBill(new DateTime(2024, 2, 1), 1m, []) { ExpectedHours = 24, RecordedHours = 23 };
        TestAssert.Equal(29, bill.Days);
        TestAssert.True(bill.IsPartial);
        TestAssert.False((bill with { RecordedHours = 24 }).IsPartial);
        TestAssert.False((bill with { RecordedHours = 25 }).IsPartial);
        TestAssert.Equal(10, (bill with { Period = new(new(2024, 2, 5), new(2024, 2, 15), new(2024, 2, 1)) }).Days);
    }

    [UnitTest]
    public static void BillEstimate_SumsRoundedMonthsAndEnergy()
    {
        var estimate = new BillEstimate("plan", "Example", [
            new(January, 1m, [new("Energy", 1m, 0.005m, 0.005m)]),
            new(January.AddMonths(1), 2m, [new("Energy", 2m, 0.0025m, 0.005m)])]);
        TestAssert.Equal(0.02m, estimate.TotalCost);
        TestAssert.Equal(3m, estimate.TotalKWh);
        var empty = new BillEstimate("plan", "Example", []);
        TestAssert.Equal(0m, empty.TotalCost);
        TestAssert.Equal(0m, empty.TotalKWh);
    }

    [UnitTest]
    public static void BillEstimate_BreakdownExplainsEmptyAndUnassignedReadings()
    {
        var text = new BillEstimate("plan", "Example", []) { UnassignedHours = 2 }.GetBreakdown();
        TestAssert.True(text.Contains("No hourly readings fall", StringComparison.Ordinal));
        TestAssert.True(text.Contains("2 hourly readings fall outside", StringComparison.Ordinal));
        TestAssert.True(text.Contains("Taxes", StringComparison.Ordinal));
    }

    [UnitTest]
    public static void BillEstimate_BreakdownIncludesActualPeriodDemandAndCoverage()
    {
        var month = new MonthlyBill(January, 2m, [BillLineItem.ForDemand("Demand", 2m, 12.44m)])
        {
            Period = new(new(2025, 1, 10), new(2025, 1, 20), new(2025, 1, 1)), RecordedHours = 1, ExpectedHours = 240
        };
        var text = new BillEstimate("plan", "Example", [month]).GetBreakdown();
        TestAssert.True(text.Contains("10 days", StringComparison.Ordinal));
        TestAssert.True(text.Contains("kW", StringComparison.Ordinal));
        TestAssert.True(text.Contains("Partial coverage", StringComparison.Ordinal));
        TestAssert.True(text.Contains("$24.88", StringComparison.Ordinal));
    }

    [UnitTest]
    public static void CsvValidationResult_SummaryShowsUsageWarningsAndRejection()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            var valid = new CsvValidationResult(true, [], [], [new(January, 1.25m), new(January.AddHours(1), 0.75m)]);
            TestAssert.Equal("Validated 2 hourly records • 2.00 kWh.", valid.Summary);
            TestAssert.True((valid with { Warnings = ["gap"] }).Summary.EndsWith("1 data warning(s).", StringComparison.Ordinal));
            TestAssert.Equal("Import rejected: 2 validation error(s). Existing history was kept.", new CsvValidationResult(false, ["a", "b"], [], []).Summary);
        }
        finally { CultureInfo.CurrentCulture = original; }
    }

    [UnitTest]
    public static void RateCalculator_EmptyAndOutOfPeriodUsageHaveNoRecommendation()
    {
        var calculator = new RateCalculator();
        TestAssert.Equal(0, calculator.Compare([]).Count);
        TestAssert.Equal<BillEstimate?>(null, calculator.Recommend(calculator.Compare([])));
        BillingPeriod[] periods = [new(new(2025, 2, 1), new(2025, 3, 1), new(2025, 2, 1))];
        TestAssert.Equal(0, calculator.Compare([new(January, 1m)], periods).Count);
    }

    [UnitTest]
    public static void RateCalculator_CompareSortsAvailablePlansByPrice()
    {
        var estimates = new RateCalculator().Compare([new(January, 10m)]);
        TestAssert.Equal(4, estimates.Count);
        TestAssert.SequenceEqual(estimates.Select(estimate => estimate.TotalCost).Order(), estimates.Select(estimate => estimate.TotalCost));
        TestAssert.Equal("overnight-advantage", estimates[0].PlanId);
    }

    [UnitTest]
    public static void RateCalculator_RecommendationIgnoresEmptyBillsAndUsesStableTieOrder()
    {
        var calculator = new RateCalculator();
        var first = Estimate("first", 2m);
        var second = Estimate("second", 2m);
        TestAssert.Equal(first, calculator.Recommend([new("empty", "Empty", []), first, second]));
        var cheaperSecond = Estimate("second", 1m);
        TestAssert.Equal(cheaperSecond, calculator.Recommend([first, Estimate("high", 3m), cheaperSecond]));
    }

    [UnitTest]
    public static void RateCalculator_ForecastReplaysHistoryWithoutExtendingMonths()
    {
        var calculator = new RateCalculator();
        UsageData[] rows = [new(January, 2m), new(January.AddHours(1), 3m)];
        var actual = calculator.Compare(rows);
        var forecast = calculator.ForecastCosts(rows);
        TestAssert.SequenceEqual(actual.Select(bill => (bill.PlanId, bill.TotalCost, bill.TotalKWh)), forecast.Select(bill => (bill.PlanId, bill.TotalCost, bill.TotalKWh)));
        TestAssert.True(forecast.All(bill => bill.Months.Count == 1));
    }

    [UnitTest]
    public static void RateCalculator_CompareScenarioStoresIndependentOriginalAndModifiedResults()
    {
        var scenario = new UsageScenario { ReductionPercent = 50m };
        UsageData[] input = [new(January, 10m)];
        var changed = new RateCalculator().CompareScenario(input, scenario);
        TestAssert.True(ReferenceEquals(changed, scenario.ModifiedCosts));
        TestAssert.True(scenario.OriginalCosts.All(bill => bill.TotalKWh == 10m));
        TestAssert.True(scenario.ModifiedCosts.All(bill => bill.TotalKWh == 5m));
        TestAssert.Equal(10m, input[0].KWh);
    }

    [UnitTest]
    public static void RateCalculator_RejectsNullDataPeriodsAndRecommendationInput()
    {
        var calculator = new RateCalculator();
        TestAssert.Throws<ArgumentNullException>(() => calculator.Compare(null!));
        TestAssert.Throws<ArgumentNullException>(() => calculator.Compare([], (IReadOnlyList<BillingPeriod>)null!));
        TestAssert.Throws<ArgumentNullException>(() => calculator.Recommend(null!));
    }

    [UnitTest]
    public static void RateCalculator_AllEntryPointsHonorCancellation()
    {
        var calculator = new RateCalculator();
        var token = new CancellationToken(true);
        TestAssert.Throws<OperationCanceledException>(() => calculator.Compare([], token));
        TestAssert.Throws<OperationCanceledException>(() => calculator.Compare([], BillingSchedule.Default, token));
        TestAssert.Throws<OperationCanceledException>(() => calculator.Compare([], Array.Empty<BillingPeriod>(), token));
        TestAssert.Throws<OperationCanceledException>(() => calculator.ForecastCosts([], token));
        TestAssert.Throws<OperationCanceledException>(() => calculator.CompareScenario([], new UsageScenario(), token));
    }

    private static BillEstimate Estimate(string id, decimal amount)
        => new(id, id, [new(January, 1m, [new("Energy", 1m, amount, amount)])]);
}
