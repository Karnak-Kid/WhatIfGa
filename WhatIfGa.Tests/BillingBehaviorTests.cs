using WhatIfGa.Core.Models;
using WhatIfGa.Core.Services;

namespace WhatIfGa.Tests;

internal static class BillingBehaviorTests
{
    [UnitTest]
    public static void RejectedScenarioRecalculationPreservesLastSuccessfulCostPair()
    {
        var calculator = new RateCalculator();
        var scenario = new UsageScenario { ReductionPercent = 50m };
        calculator.CompareScenario([new(new DateTime(2025, 1, 1), 10m)], scenario);
        var successfulOriginal = scenario.OriginalCosts;
        var successfulModified = scenario.ModifiedCosts;
        var successfulSavings = scenario.GetCostDifference("residential-service");
        TestAssert.Equal<decimal?>(0.41m, successfulSavings);

        // A rejected recalculation must not pair the new baseline with results from the old data.
        scenario.ReductionPercent = 101m;
        TestAssert.Throws<ArgumentOutOfRangeException>(() => calculator.CompareScenario(
            [new(new DateTime(2025, 1, 1), 100m)], scenario));

        TestAssert.Equal(successfulSavings, scenario.GetCostDifference("residential-service"),
            "Rejected recalculation changed the previously successful savings from $0.41 to $7.79.");
        TestAssert.True(ReferenceEquals(successfulOriginal, scenario.OriginalCosts),
            "Rejected recalculation replaced OriginalCosts before validating the scenario.");
        TestAssert.True(ReferenceEquals(successfulModified, scenario.ModifiedCosts));
    }

    [UnitTest]
    public static void SeparateActualPeriodsWithSameBillingMonthKeepIndependentTiersAndDemand()
    {
        BillingPeriod[] periods =
        [
            new(new DateOnly(2025, 6, 1), new DateOnly(2025, 6, 15), new DateOnly(2025, 7, 1)),
            new(new DateOnly(2025, 6, 15), new DateOnly(2025, 7, 1), new DateOnly(2025, 7, 1))
        ];
        UsageData[] data = [new(new DateTime(2025, 6, 2), 600m), new(new DateTime(2025, 6, 16), 600m)];
        var residential = new ResidentialServicePlan().CalculateCost(data, periods);
        TestAssert.Equal(2, residential.Months.Count);
        TestAssert.Equal(105.60m, residential.TotalCost);
        TestAssert.True(residential.Months.All(month => month.KWh == 600m));

        var demand = new SmartUsagePlan().CalculateCost(data, periods);
        TestAssert.Equal(2, demand.Months.Count);
        TestAssert.True(demand.Months.All(month => month.LineItems.Single(line => line.DemandKW.HasValue).DemandKW == 600m));
        TestAssert.Equal(14947.20m, demand.TotalCost);
    }

    [UnitTest]
    public static void EstimatedCrossYearBillingWindowAssignsEveryReadingExactlyOnce()
    {
        UsageData[] data =
        [
            new(new DateTime(2024, 12, 19, 23, 0, 0), 1m),
            new(new DateTime(2024, 12, 20), 2m),
            new(new DateTime(2025, 1, 19, 23, 0, 0), 3m),
            new(new DateTime(2025, 1, 20), 4m)
        ];
        var periods = BillingCalendar.Build(data, new BillingSchedule(BillingMode.Estimated, 20, []));
        TestAssert.Equal(3, periods.Count);
        var crossing = periods.Single(period => period.Start == new DateOnly(2024, 12, 20));
        TestAssert.Equal(new DateOnly(2025, 1, 20), crossing.End);
        TestAssert.Equal(new DateOnly(2025, 1, 1), crossing.BillingMonth);
        var estimate = new ResidentialServicePlan().CalculateCost(data, periods);
        TestAssert.Equal(0, estimate.UnassignedHours);
        TestAssert.Equal(10m, estimate.TotalKWh);
        TestAssert.Equal(5m, estimate.Months.Single(month => month.Period == crossing).KWh);
    }

    [UnitTest]
    public static void BillingMonthControlsResidentialSeasonButRecordedDateControlsTimeOfUse()
    {
        var period = new BillingPeriod(new DateOnly(2025, 9, 30), new DateOnly(2025, 10, 2), new DateOnly(2025, 10, 1));
        UsageData[] data = [new(new DateTime(2025, 9, 30, 16, 0, 0), 10m), new(new DateTime(2025, 10, 1, 16, 0, 0), 10m)];
        TestAssert.Equal(1.64m, new ResidentialServicePlan().CalculateCost(data, [period]).TotalCost);
        TestAssert.Equal(4.07m, new OvernightUsagePlan().CalculateCost(data, [period]).TotalCost);
        TestAssert.Equal(3.81m, new NightsAndWeekendsPlan().CalculateCost(data, [period]).TotalCost);
        TestAssert.Equal(126.02m, new SmartUsagePlan().CalculateCost(data, [period]).TotalCost);
    }
}
