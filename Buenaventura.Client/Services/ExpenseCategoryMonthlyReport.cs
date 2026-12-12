using Buenaventura.Shared;

namespace Buenaventura.Client.Services;

public static class ExpenseCategoryMonthlyReport
{
    public static CategoryTotals GetSpendingTotals(CategoryTotals report)
    {
        var categories = report.Expenses.Where(category => category.CategoryName != "Depreciation").ToList();
        return new CategoryTotals
        {
            Expenses = categories,
            MonthTotals = report.MonthTotals?.Select(month => new MonthlyAmount(month.Year, month.Month,
                categories.SelectMany(category => category.Amounts)
                    .Where(amount => amount.Year == month.Year && amount.Month == month.Month)
                    .Sum(amount => amount.Amount))).ToList(),
            Total = categories.Sum(category => category.Total),
            StartDate = report.StartDate,
            EndDate = report.EndDate
        };
    }

    public static List<CategoryTotal> GetVisibleCategories(IEnumerable<CategoryTotal> categories, IEnumerable<DateTime> months)
    {
        var visibleMonths = months.Select(m => (m.Year, m.Month)).ToHashSet();
        return categories.Select(category =>
            {
                var amounts = category.Amounts.Where(a => visibleMonths.Contains((a.Date.Year, a.Date.Month))).ToList();
                return new CategoryTotal
                {
                    CategoryId = category.CategoryId,
                    CategoryName = category.CategoryName,
                    Amounts = amounts,
                    Total = amounts.Sum(a => a.Amount)
                };
            })
            .Where(category => category.Total != 0m)
            .ToList();
    }

    public static IEnumerable<CategoryTotal> SortCategories(IEnumerable<CategoryTotal> categories, DateTime? month, bool ascending)
    {
        decimal SortValue(CategoryTotal category) => month is { } selectedMonth
            ? GetMonthAmount(category, selectedMonth)?.Amount ?? 0m
            : category.Total;

        return ascending ? categories.OrderBy(SortValue) : categories.OrderByDescending(SortValue);
    }

    public static MonthlyAmount? GetMonthAmount(CategoryTotal category, DateTime month) =>
        category.Amounts.SingleOrDefault(amount => amount.Date.Year == month.Year && amount.Date.Month == month.Month);
}
