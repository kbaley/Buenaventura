using Buenaventura.Client.Services;
using Buenaventura.Shared;
using FluentAssertions;
using Xunit;

namespace Buenaventura.Tests.Services;

public class ExpenseCategoryMonthlyReportTests
{
    [Fact]
    public void GetSpendingTotals_ExcludesDepreciationWithoutChangingTableAndPdfData()
    {
        var report = new CategoryTotals
        {
            Expenses =
            [
                Category("Groceries", new MonthlyAmount(2026, 1, 100), new MonthlyAmount(2026, 2, -20)),
                Category("Depreciation", new MonthlyAmount(2026, 1, 500), new MonthlyAmount(2026, 3, 500))
            ],
            MonthTotals = [new MonthlyAmount(2026, 1, 600), new MonthlyAmount(2026, 2, -20), new MonthlyAmount(2026, 3, 500)],
            Total = 1080m
        };

        var spending = ExpenseCategoryMonthlyReport.GetSpendingTotals(report);

        spending.MonthTotals!.Select(month => month.Amount).Should().Equal(100m, -20m, 0m);
        spending.Total.Should().Be(80m);
        spending.Expenses.Should().ContainSingle().Which.CategoryName.Should().Be("Groceries");
        report.MonthTotals!.Select(month => month.Amount).Should().Equal(600m, -20m, 500m);
        report.Total.Should().Be(1080m);
        var visible = ExpenseCategoryMonthlyReport.GetVisibleCategories(report.Expenses,
            [new DateTime(2026, 1, 1), new DateTime(2026, 2, 1), new DateTime(2026, 3, 1)]);
        visible.Single(category => category.CategoryName == "Depreciation").Total.Should().Be(1000m);
        visible.Sum(category => category.Total).Should().Be(1080m);
    }

    [Fact]
    public void GetVisibleCategories_UsesOnlyShownMonthsAndOmitsNetZeroCategories()
    {
        var categories = new[]
        {
            Category("Empty"),
            Category("Zero", new MonthlyAmount(2026, 1, 0)),
            Category("Refunded", new MonthlyAmount(2026, 1, 100), new MonthlyAmount(2026, 2, -100)),
            Category("Outside period", new MonthlyAmount(2025, 1, 200)),
            Category("Expense", new MonthlyAmount(2026, 1, 50), new MonthlyAmount(2025, 1, 300)),
            Category("Net refund", new MonthlyAmount(2026, 2, -25))
        };

        var result = ExpenseCategoryMonthlyReport.GetVisibleCategories(categories,
            [new DateTime(2026, 1, 24), new DateTime(2026, 2, 24)]);

        result.Select(c => c.CategoryName).Should().Equal("Expense", "Net refund");
        result.Select(c => c.Total).Should().Equal(50m, -25m);
        result[0].Amounts.Should().ContainSingle().Which.Amount.Should().Be(50m);
        categories[4].Amounts.Should().HaveCount(2);
        categories[4].Total.Should().Be(350m);
    }

    [Fact]
    public void GetVisibleCategories_AllTimePeriodIncludesOlderActivity()
    {
        var category = Category("Project", new MonthlyAmount(2020, 1, 100), new MonthlyAmount(2026, 2, 50));

        var result = ExpenseCategoryMonthlyReport.GetVisibleCategories([category],
            [new DateTime(2020, 1, 1), new DateTime(2026, 2, 1)]);

        result.Should().ContainSingle().Which.Total.Should().Be(150m);
    }

    [Theory]
    [InlineData(false, false, "Services,Travel,Refund")]
    [InlineData(false, true, "Refund,Travel,Services")]
    [InlineData(true, false, "Travel,Services,Refund")]
    [InlineData(true, true, "Refund,Services,Travel")]
    public void SortCategories_UsesSelectedColumnAndDirection(bool sortByMonth, bool ascending, string expectedOrder)
    {
        var categories = new[]
        {
            Category("Travel", new MonthlyAmount(2026, 1, 5.40m)),
            Category("Refund", new MonthlyAmount(2026, 1, -10m)),
            Category("Services", new MonthlyAmount(2025, 1, 100m))
        };
        DateTime? month = sortByMonth ? new DateTime(2026, 1, 24) : null;

        var sorted = ExpenseCategoryMonthlyReport.SortCategories(categories, month, ascending);

        sorted.Select(category => category.CategoryName).Should().Equal(expectedOrder.Split(','));
    }

    private static CategoryTotal Category(string name, params MonthlyAmount[] amounts) => new()
    {
        CategoryId = Guid.NewGuid(),
        CategoryName = name,
        Amounts = amounts,
        Total = amounts.Sum(a => a.Amount)
    };
}
