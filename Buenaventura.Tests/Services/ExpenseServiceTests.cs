using Buenaventura.Data;
using Buenaventura.Domain;
using Buenaventura.Services;
using Buenaventura.Shared;
using Buenaventura.Tests.Helpers;
using FluentAssertions;
using Moq;
using Xunit;

namespace Buenaventura.Tests.Services;

public class ExpenseServiceTests
{
    [Fact]
    public async Task CategoryMonthDrilldown_MatchesReportBeforePagination()
    {
        await using var context = TestDbContextFactory.CreateInMemoryDbContext();
        var category = CreateCategory("Travel", excluded: true);
        var otherCategory = CreateCategory("Other travel");
        var account = TestDataFactory.AccountFaker.Generate();
        context.Categories.AddRange(category, otherCategory);
        context.Accounts.Add(account);
        var month = ReportPeriod.GetLast12Months().Start;
        AddExpense(context, category, month.AddTicks(-1), -80m, "trip");
        AddExpense(context, category, month, -35m, "Trip", accountAmount: -70m);
        AddExpense(context, category, month.AddDays(1), 5m, "trip");
        AddExpense(context, category, month.AddDays(2), -50m, "trip, reimbursed");
        AddExpense(context, category, month.AddDays(3), -60m, "personal");
        AddExpense(context, category, month.AddMonths(1), -70m, "trip");
        AddExpense(context, otherCategory, month, -90m, "trip");
        foreach (var entry in context.ChangeTracker.Entries<Transaction>())
            entry.Entity.Account = account;
        await context.SaveChangesAsync();

        var report = await new ExpenseService(context, Mock.Of<IReportRepository>())
            .GetExpenseTotalsByMonth(includeTags: ["trip"], excludeTags: ["reimbursed"]);
        var reportedAmount = report.Expenses.Single(c => c.CategoryId == category.CategoryId)
            .Amounts.Single(m => m.Date == month).Amount;

        var repository = new TransactionRepository(context);
        var page = await repository.GetByCategory(category.CategoryId, 1, 1, month,
            includeTags: "#trip", excludeTags: "#reimbursed");

        reportedAmount.Should().Be(30m);
        page.SpendingTotal.Should().Be(reportedAmount);
        page.TotalCount.Should().Be(2);
        var transaction = page.Items.Should().ContainSingle().Subject;
        transaction.TransactionDate.Should().Be(month);
        transaction.Amount.Should().Be(-70m);
        transaction.AmountInBaseCurrency.Should().Be(-35m);
        transaction.AccountName.Should().Be(account.Name);

        var restricted = await repository.GetByCategory(category.CategoryId, 0, 10, month, isRestricted: true);
        restricted.TotalCount.Should().Be(0);
        restricted.SpendingTotal.Should().Be(0m);
        restricted.Items.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 1000)]
    [InlineData(true, 1)]
    [InlineData(true, 1000)]
    public async Task ExpenseBreakdown_ExcludesDepreciationWhileMonthlyDetailsRetainIt(bool allTime, decimal depreciationAmount)
    {
        await using var context = TestDbContextFactory.CreateInMemoryDbContext();
        var groceries = CreateCategory("Groceries");
        var depreciation = CreateCategory("Depreciation");
        context.Categories.AddRange(groceries, depreciation);
        var month = DateTime.Today.FirstDayOfMonth().AddMonths(-1);
        AddExpense(context, groceries, month.AddDays(2), -100m);
        AddExpense(context, depreciation, month.AddDays(2), -depreciationAmount);
        await context.SaveChangesAsync();
        var service = new ExpenseService(context, Mock.Of<IReportRepository>());

        var breakdown = (await service.GetExpenseCategoryBreakdown(allTime: allTime)).ToList();
        var details = await service.GetExpenseTotalsByMonth(allTime: allTime);

        breakdown.Should().NotContain(point => point.Label == "Depreciation");
        breakdown.Sum(point => point.Value).Should().Be(100m);
        breakdown.Single(point => point.Label == "Groceries").Value.Should().Be(100m);
        details.Expenses.Single(category => category.CategoryName == "Depreciation").Total.Should().Be(depreciationAmount);
        details.MonthTotals!.Single(total => total.Date == month).Amount.Should().Be(100m + depreciationAmount);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task GetExpenseTotalsByMonth_FiltersCategoriesAndTotalsForRestrictedUsers(bool isRestricted, bool allTime)
    {
        await using var context = TestDbContextFactory.CreateInMemoryDbContext();
        var allowed = CreateCategory("Allowed");
        var excluded = CreateCategory("Excluded", true);
        var allowedEmpty = CreateCategory("Allowed empty");
        var excludedEmpty = CreateCategory("Excluded empty", true);
        context.Categories.AddRange(allowed, excluded, allowedEmpty, excludedEmpty);

        var month = DateTime.Today.FirstDayOfMonth().AddMonths(-1);
        AddExpense(context, allowed, month.AddDays(2), -100m);
        AddExpense(context, allowed, month.AddMonths(-1).AddDays(2), -50m);
        AddExpense(context, excluded, month.AddDays(2), -900m);
        AddExpense(context, excluded, month.AddMonths(-1).AddDays(2), -450m);
        await context.SaveChangesAsync();

        var service = new ExpenseService(context, Mock.Of<IReportRepository>());
        var result = await service.GetExpenseTotalsByMonth(allTime: allTime, isRestricted: isRestricted);

        var expectedIds = isRestricted
            ? new[] { allowed.CategoryId, allowedEmpty.CategoryId }
            : new[] { allowed.CategoryId, allowedEmpty.CategoryId, excluded.CategoryId, excludedEmpty.CategoryId };
        result.Expenses.Select(c => c.CategoryId).Should().BeEquivalentTo(expectedIds);
        result.Expenses.Single(c => c.CategoryId == allowed.CategoryId).Total.Should().Be(150m);
        result.Total.Should().Be(isRestricted ? 150m : 1500m);
        result.MonthTotals.Should().NotBeNull();
        result.MonthTotals!.Single(m => m.Date == month).Amount.Should().Be(isRestricted ? 100m : 1000m);
        result.MonthTotals.Single(m => m.Date == month.AddMonths(-1)).Amount.Should().Be(isRestricted ? 50m : 500m);
        result.MonthTotals.Sum(m => m.Amount).Should().Be(result.Total);
        result.Total.Should().Be(result.Expenses.Sum(c => c.Total));
    }

    [Fact]
    public async Task GetExpenseTotalsByMonth_WhenAllCategoriesAreExcluded_ReturnsEmptyReport()
    {
        await using var context = TestDbContextFactory.CreateInMemoryDbContext();
        var excluded = CreateCategory("Excluded", true);
        context.Categories.Add(excluded);
        AddExpense(context, excluded, DateTime.Today.FirstDayOfMonth().AddDays(-2), -100m);
        await context.SaveChangesAsync();

        var service = new ExpenseService(context, Mock.Of<IReportRepository>());
        var result = await service.GetExpenseTotalsByMonth(allTime: true, isRestricted: true);

        result.Expenses.Should().BeEmpty();
        result.Total.Should().Be(0m);
        result.MonthTotals.Should().OnlyContain(m => m.Amount == 0m);
        result.StartDate.Should().BeNull();
        result.EndDate.Should().BeNull();
    }

    private static Category CreateCategory(string name, bool excluded = false) => new()
    {
        CategoryId = Guid.NewGuid(),
        Name = name,
        Type = "Expense",
        ExcludeFromTransactionReport = excluded
    };

    private static void AddExpense(BuenaventuraDbContext context, Category category, DateTime date, decimal amount,
        string? tags = null, decimal? accountAmount = null)
    {
        context.Transactions.Add(new Transaction
        {
            TransactionId = Guid.NewGuid(),
            CategoryId = category.CategoryId,
            Category = category,
            TransactionDate = date,
            Amount = accountAmount ?? amount,
            AmountInBaseCurrency = amount,
            Tags = TransactionTagFormatter.Serialize(TransactionTagFormatter.ParseTagText(tags))
        });
    }
}
