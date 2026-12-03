using WhatIfGa.Core.Models;

namespace WhatIfGa.Tests;

internal static class RateUnitTests
{
    private static RatePlan[] ImplementedPlans() => [new ResidentialServicePlan(), new SmartUsagePlan(), new OvernightUsagePlan(), new NightsAndWeekendsPlan()];

    [UnitTest]
    public static void Rates_ImplementedPlansHaveUniqueIdentityAndDescriptions()
    {
        var plans = ImplementedPlans();
        TestAssert.Equal(4, plans.Select(plan => plan.PlanId).Distinct().Count());
        foreach (var plan in plans)
        {
            TestAssert.True(plan.IsImplemented);
            TestAssert.False(string.IsNullOrWhiteSpace(plan.PlanId));
            TestAssert.False(string.IsNullOrWhiteSpace(plan.Name));
            TestAssert.False(string.IsNullOrWhiteSpace(plan.Description));
        }
    }

    [UnitTest]
    public static void Rates_EmptyHistoryCreatesNoMonthlyBills()
    {
        foreach (var plan in ImplementedPlans())
        {
            var bill = plan.CalculateCost([]);
            TestAssert.Equal(plan.PlanId, bill.PlanId);
            TestAssert.Equal(plan.Name, bill.PlanName);
            TestAssert.Equal(0, bill.Months.Count);
            TestAssert.Equal(0m, bill.TotalCost);
        }
    }

    [UnitTest]
    public static void Rates_ZeroEnergyIsValidAndNeverCreatesPositiveCharges()
    {
        foreach (var plan in ImplementedPlans())
        {
            var bill = plan.CalculateCost([new(new(2025, 7, 1, 17, 0, 0), 0m)]);
            TestAssert.Equal(1, bill.Months.Count);
            TestAssert.Equal(0m, bill.TotalCost);
            TestAssert.Equal(0m, bill.TotalKWh);
            TestAssert.True(bill.Months[0].LineItems.All(item => item.Amount == 0m));
        }
    }

    [UnitTest]
    public static void Rates_RejectNegativeUsageEvenOutsideBillingPeriods()
    {
        BillingPeriod[] periods = [new(new(2025, 2, 1), new(2025, 3, 1), new(2025, 2, 1))];
        foreach (var plan in ImplementedPlans())
            TestAssert.Throws<ArgumentException>(() => plan.CalculateCost([new(new(2025, 1, 1), -1m)], periods), plan.Name);
    }

    [UnitTest]
    public static void Rates_RejectNullDataAndNullPeriodCollections()
    {
        foreach (var plan in ImplementedPlans())
        {
            TestAssert.Throws<ArgumentNullException>(() => plan.CalculateCost(null!), plan.Name);
            TestAssert.Throws<ArgumentNullException>(() => plan.CalculateCost([], (IReadOnlyList<BillingPeriod>)null!), plan.Name);
        }
    }

    [UnitTest]
    public static void Rates_AllImplementedOverloadsHonorCancellationEvenWithoutUsage()
    {
        var token = new CancellationToken(true);
        foreach (var plan in ImplementedPlans())
        {
            TestAssert.Throws<OperationCanceledException>(() => plan.CalculateCost([], token), plan.Name);
            TestAssert.Throws<OperationCanceledException>(() => plan.CalculateCost([], Array.Empty<BillingPeriod>(), token), plan.Name);
        }
    }

    [UnitTest]
    public static void Rates_ValidateOverlappingActualPeriodsBeforeCalculating()
    {
        var period = new BillingPeriod(new(2025, 1, 1), new(2025, 2, 1), new(2025, 1, 1));
        foreach (var plan in ImplementedPlans())
            TestAssert.Throws<ArgumentException>(() => plan.CalculateCost([new(new(2025, 1, 1), 1m)], [period, period]), plan.Name);
    }

    [UnitTest]
    public static void Rates_ActualSchedulesExcludeUnassignedReadingsAndSkipEmptyPeriods()
    {
        var january = new BillingPeriod(new(2025, 1, 1), new(2025, 2, 1), new(2025, 1, 1));
        var march = new BillingPeriod(new(2025, 3, 1), new(2025, 4, 1), new(2025, 3, 1));
        foreach (var plan in ImplementedPlans())
        {
            var estimate = plan.CalculateCost([new(new(2025, 1, 1), 2m), new(new(2025, 2, 1), 1000m)], [march, january]);
            TestAssert.Equal(1, estimate.Months.Count);
            TestAssert.Equal(1, estimate.UnassignedHours);
            TestAssert.Equal(2m, estimate.TotalKWh);
            TestAssert.Equal(january, estimate.Months[0].Period);
        }
    }

    [UnitTest]
    public static void Rates_UpperDateRangeProducesCompleteDecemberCoverageCount()
    {
        foreach (var plan in ImplementedPlans())
        {
            var estimate = plan.CalculateCost([new(new(9999, 12, 31, 23, 0, 0), 1m)]);
            TestAssert.Equal(744, estimate.Months.Single().ExpectedHours);
            TestAssert.Equal(1, estimate.Months[0].RecordedHours);
            TestAssert.Equal(31, estimate.Months[0].Days);
        }
    }

    [UnitTest]
    public static void Residential_EachCalendarMonthUsesItsSpecifiedSeason()
    {
        var plan = new ResidentialServicePlan();
        for (var month = 1; month <= 12; month++)
        {
            var bill = plan.CalculateCost([new(new(2025, month, 1), 100m)]);
            TestAssert.Equal(month is >= 6 and <= 9 ? 8.80m : 8.20m, bill.TotalCost, $"Month {month}");
        }
    }

    [UnitTest]
    public static void Residential_PartialPeriodRetainsFullTierThresholds()
    {
        var period = new BillingPeriod(new(2025, 7, 1), new(2025, 7, 2), new(2025, 7, 1));
        var bill = new ResidentialServicePlan().CalculateCost([new(new(2025, 7, 1), 650m)], [period]).Months.Single();
        TestAssert.Equal(57.20m, bill.TotalCost);
        TestAssert.Equal(1, bill.LineItems.Count);
        TestAssert.True(bill.IsPartial);
    }

    [UnitTest]
    public static void Residential_FractionalTierBoundariesAllocateEveryKWhOnce()
    {
        var bill = new ResidentialServicePlan().CalculateCost([new(new(2025, 7, 1), 1000.25m)]).Months.Single();
        TestAssert.SequenceEqual(new[] { 650m, 350m, 0.25m }, bill.LineItems.Select(line => line.KWh));
        TestAssert.Equal(108.34m, bill.TotalCost);
        TestAssert.Equal(1000.25m, bill.LineItems.Sum(line => line.KWh));
    }

    [UnitTest]
    public static void SmartUsage_FullSummerWeekdayHasFivePeakHoursAndOneDemandCharge()
    {
        var bill = new SmartUsagePlan().CalculateCost(WholeDay(new(2025, 6, 3))).Months.Single();
        TestAssert.Equal(19m, bill.LineItems.Single(line => line.Rate == 0.016m).KWh);
        TestAssert.Equal(5m, bill.LineItems.Single(line => line.Rate == 0.146m).KWh);
        TestAssert.Equal<decimal?>(1m, bill.LineItems.Single(line => line.DemandKW.HasValue).DemandKW);
        TestAssert.Equal(13.47m, bill.TotalCost);
    }

    [UnitTest]
    public static void SmartUsage_HolidaysUseOffPeakEnergyButStillChargeDemand()
    {
        foreach (var day in new[] { new DateTime(2025, 7, 4), new DateTime(2025, 9, 1), new DateTime(2026, 9, 7) })
        {
            var bill = new SmartUsagePlan().CalculateCost([new(day.AddHours(16), 2m)]).Months.Single();
            TestAssert.Equal(2m, bill.LineItems.Single(line => line.Rate == 0.016m).KWh);
            TestAssert.Equal(0m, bill.LineItems.Single(line => line.Rate == 0.146m).KWh);
            TestAssert.Equal(24.91m, bill.TotalCost);
        }
    }

    [UnitTest]
    public static void SmartUsage_SummerWeekendsAndWinterWeekdaysUseOffPeakEnergy()
    {
        foreach (var day in new[] { new DateTime(2025, 6, 7), new DateTime(2025, 6, 8), new DateTime(2025, 1, 7) })
        {
            var bill = new SmartUsagePlan().CalculateCost([new(day.AddHours(16), 1m)]).Months.Single();
            TestAssert.Equal(0m, bill.LineItems.Single(line => line.Rate == 0.146m).KWh);
            TestAssert.Equal(12.46m, bill.TotalCost);
        }
    }

    [UnitTest]
    public static void SmartUsage_UsesRecordedDateForEnergyAndActualPeriodForDemand()
    {
        var period = new BillingPeriod(new(2025, 9, 30), new(2025, 10, 2), new(2025, 10, 1));
        var bill = new SmartUsagePlan().CalculateCost([new(new(2025, 9, 30, 16, 0, 0), 1m), new(new(2025, 10, 1, 16, 0, 0), 3m)], [period]).Months.Single();
        TestAssert.Equal(1m, bill.LineItems.Single(line => line.Rate == 0.146m).KWh);
        TestAssert.Equal(3m, bill.LineItems.Single(line => line.Rate == 0.016m).KWh);
        TestAssert.Equal<decimal?>(3m, bill.LineItems.Single(line => line.DemandKW.HasValue).DemandKW);
    }

    [UnitTest]
    public static void Overnight_FullSummerWeekdaySeparatesEightOvernightAndFivePeakHours()
    {
        var bill = new OvernightUsagePlan().CalculateCost(WholeDay(new(2025, 6, 3))).Months.Single();
        TestAssert.Equal(8m, bill.LineItems.Single(line => line.Rate == 0.023m).KWh);
        TestAssert.Equal(11m, bill.LineItems.Single(line => line.Rate == 0.104m).KWh);
        TestAssert.Equal(5m, bill.LineItems.Single(line => line.Rate == 0.303m).KWh);
        TestAssert.Equal(2.84m, bill.TotalCost);
    }

    [UnitTest]
    public static void Overnight_WinterAndSummerWeekendsKeepDailyOvernightDiscount()
    {
        foreach (var day in new[] { new DateTime(2025, 1, 7), new DateTime(2025, 6, 7), new DateTime(2025, 6, 8) })
        {
            var bill = new OvernightUsagePlan().CalculateCost(WholeDay(day)).Months.Single();
            TestAssert.Equal(8m, bill.LineItems.Single(line => line.Rate == 0.023m).KWh);
            TestAssert.Equal(16m, bill.LineItems.Single(line => line.Rate == 0.104m).KWh);
            TestAssert.Equal(0m, bill.LineItems.Single(line => line.Rate == 0.303m).KWh);
            TestAssert.Equal(1.85m, bill.TotalCost);
        }
    }

    [UnitTest]
    public static void NightsAndWeekends_FullSummerWeekdayHasFivePeakHours()
    {
        var bill = new NightsAndWeekendsPlan().CalculateCost(WholeDay(new(2025, 6, 3))).Months.Single();
        TestAssert.Equal(19m, bill.LineItems.Single(line => line.Rate == 0.078m).KWh);
        TestAssert.Equal(5m, bill.LineItems.Single(line => line.Rate == 0.303m).KWh);
        TestAssert.Equal(3.00m, bill.TotalCost);
    }

    [UnitTest]
    public static void NightsAndWeekends_PeakWindowIncludes14Through18AndExcludes19()
    {
        foreach (var hour in new[] { 0, 13, 14, 18, 19, 23 })
        {
            var bill = new NightsAndWeekendsPlan().CalculateCost([new(new(2025, 6, 3, hour, 0, 0), 10m)]).Months.Single();
            TestAssert.Equal(hour is 14 or 18 ? 3.03m : 0.78m, bill.TotalCost, $"Hour {hour}");
        }
    }

    [UnitTest]
    public static void NightsAndWeekends_SummerSeasonIncludesJuneThroughSeptemberOnly()
    {
        foreach (var day in new[] { new DateTime(2025, 5, 30), new DateTime(2025, 6, 2), new DateTime(2025, 9, 30), new DateTime(2025, 10, 1) })
        {
            var bill = new NightsAndWeekendsPlan().CalculateCost([new(day.AddHours(16), 10m)]);
            TestAssert.Equal(day.Month is >= 6 and <= 9 ? 3.03m : 0.78m, bill.TotalCost, day.ToString("yyyy-MM-dd"));
        }
    }

    [UnitTest]
    public static void NightsAndWeekends_ObservedSaturdayAndSundayHolidaysAreOffPeak()
    {
        // Juneteenth 2021 falls Saturday; Independence Day 2026 falls Saturday and 2027 falls Sunday.
        foreach (var day in new[] { new DateTime(2021, 6, 18), new DateTime(2026, 7, 3), new DateTime(2027, 7, 5) })
            TestAssert.Equal(0.78m, new NightsAndWeekendsPlan().CalculateCost([new(day.AddHours(16), 10m)]).TotalCost, day.ToString("yyyy-MM-dd"));
    }

    [UnitTest]
    public static void NightsAndWeekends_ActualFederalHolidaysAndLaborDayAreOffPeak()
    {
        foreach (var day in new[] { new DateTime(2025, 6, 19), new DateTime(2025, 7, 4), new DateTime(2025, 9, 1), new DateTime(2026, 9, 7) })
            TestAssert.Equal(0.78m, new NightsAndWeekendsPlan().CalculateCost([new(day.AddHours(16), 10m)]).TotalCost, day.ToString("yyyy-MM-dd"));
    }

    [UnitTest]
    public static void NightsAndWeekends_DayAfterLaborDayResumesWeekdayPeakRate()
        => TestAssert.Equal(3.03m, new NightsAndWeekendsPlan().CalculateCost([new(new(2025, 9, 2, 16, 0, 0), 10m)]).TotalCost);

    [UnitTest]
    public static void NightsAndWeekends_WeekendsNeverChargePeakEnergy()
    {
        foreach (var day in new[] { new DateTime(2025, 6, 7), new DateTime(2025, 6, 8) })
            TestAssert.Equal(1.87m, new NightsAndWeekendsPlan().CalculateCost(WholeDay(day)).TotalCost);
    }

    [UnitTest]
    public static void Placeholder_RetainsCatalogMetadataAndRejectsBothCalculationOverloads()
    {
        var plan = new PlaceholderRatePlan("custom", "Custom", "Unavailable");
        TestAssert.Equal("custom", plan.PlanId);
        TestAssert.Equal("Custom", plan.Name);
        TestAssert.Equal("Unavailable", plan.Description);
        TestAssert.False(plan.IsImplemented);
        TestAssert.Throws<NotSupportedException>(() => plan.CalculateCost([]));
        TestAssert.Throws<NotSupportedException>(() => plan.CalculateCost([], Array.Empty<BillingPeriod>()));
    }

    [UnitTest]
    public static void Placeholder_HonorsCancellationBeforeUnsupportedCalculation()
    {
        var plan = new PlaceholderRatePlan("custom", "Custom", "Unavailable");
        var token = new CancellationToken(true);
        TestAssert.Throws<OperationCanceledException>(() => plan.CalculateCost([], token));
        TestAssert.Throws<OperationCanceledException>(() => plan.CalculateCost([], Array.Empty<BillingPeriod>(), token));
    }

    private static UsageData[] WholeDay(DateTime date)
        => Enumerable.Range(0, 24).Select(hour => new UsageData(date.AddHours(hour), 1m)).ToArray();
}
