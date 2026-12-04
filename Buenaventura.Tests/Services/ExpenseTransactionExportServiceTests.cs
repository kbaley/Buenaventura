using Buenaventura.Domain;
using Buenaventura.Services;
using Buenaventura.Tests.Helpers;
using ClosedXML.Excel;
using FluentAssertions;
using Xunit;

namespace Buenaventura.Tests.Services;

public class ExpenseTransactionExportServiceTests
{
    [Fact]
    public async Task Export_RetainsDepreciationInTransactionsAndSummary()
    {
        await using var context = TestDbContextFactory.CreateInMemoryDbContext();
        context.Transactions.Add(new Transaction
        {
            Category = new Category { Name = "Depreciation", Type = "Expense" },
            Account = TestDataFactory.AccountFaker.Generate(),
            TransactionDate = new DateTime(2026, 11, 15),
            Amount = -500m,
            AmountInBaseCurrency = -500m
        });
        await context.SaveChangesAsync();

        var bytes = await new ExpenseTransactionExportService(context).Export(new DateTime(2026, 12, 1));
        using var workbook = new XLWorkbook(new MemoryStream(bytes));

        workbook.Worksheet("Nov 2026").Cell(2, 4).GetString().Should().Be("Depreciation");
        workbook.Worksheet("Nov 2026").Cell(2, 6).GetValue<decimal>().Should().Be(500m);
        workbook.Worksheet("Summary").Cell(9, 2).GetValue<decimal>().Should().Be(500m);
    }

    [Fact]
    public async Task Export_FiltersExpenses_AndRecalculatesMonthlyAndCategorySummaries()
    {
        await using var context = TestDbContextFactory.CreateInMemoryDbContext();
        var category = new Category { CategoryId = Guid.NewGuid(), Name = "Food*", Type = "Expense" };
        var duplicate = new Category { CategoryId = Guid.NewGuid(), Name = "Food*", Type = "Expense" };
        var excluded = new Category { CategoryId = Guid.NewGuid(), Name = "Hidden", Type = "Expense", ExcludeFromTransactionReport = true };
        var income = new Category { CategoryId = Guid.NewGuid(), Name = "Salary", Type = "Income" };
        var empty = new Category { CategoryId = Guid.NewGuid(), Name = "Unused", Type = "Expense" };
        var account = TestDataFactory.AccountFaker.Generate();
        context.Accounts.Add(account);
        context.Categories.AddRange(category, duplicate, excluded, income, empty);
        var start = new DateTime(2025, 10, 1);
        void Add(Category c, DateTime date, decimal amount) => context.Transactions.Add(new Transaction
        {
            TransactionId = Guid.NewGuid(), CategoryId = c.CategoryId, AccountId = account.AccountId,
            TransactionDate = date, Amount = amount * 2, AmountInBaseCurrency = amount,
            Vendor = "=1+1", Description = "Test expense"
        });
        Add(category, start, -100m);
        Add(category, start.AddDays(1), 20m); // Refund offsets spending.
        Add(duplicate, start.AddDays(2), -30m);
        Add(excluded, start.AddDays(3), -10m);
        Add(income, start, 999m);
        Add(category, start.AddTicks(-1), -999m);
        Add(category, start.AddMonths(6), -999m);
        Add(category, start.AddMonths(6).AddTicks(-1), -50m);
        await context.SaveChangesAsync();

        var bytes = await new ExpenseTransactionExportService(context).Export(new DateTime(2026, 3, 15));
        using var workbook = new XLWorkbook(new MemoryStream(bytes));
        workbook.Worksheets.Select(s => s.Name).Should().Equal("Summary", "Oct 2025", "Nov 2025", "Dec 2025", "Jan 2026", "Feb 2026", "Mar 2026");
        var summary = workbook.Worksheet("Summary");
        summary.Cell(2, 2).GetValue<decimal>().Should().Be(110m);
        summary.Cell(9, 2).GetValue<decimal>().Should().Be(160m);
        summary.Cell(10, 2).GetValue<decimal>().Should().Be(22m);
        var october = workbook.Worksheet("Oct 2025");
        october.Cell(2, 4).GetString().Should().Be("Food*");
        october.Cell(2, 5).GetString().Should().Be(account.Name);
        october.Cell(2, 6).GetValue<decimal>().Should().Be(100m);
        october.Cell(2, 2).HasFormula.Should().BeFalse();
        october.Column(7).IsHidden.Should().BeTrue();
        var categoryRow = summary.RowsUsed().Single(r => r.RowNumber() >= 13
            && r.Cell(8).GetValue<decimal>() == 130m).RowNumber();
        summary.Cell(categoryRow, 9).GetValue<decimal>().Should().Be(16m);
        summary.RowsUsed().Where(r => r.RowNumber() >= 13).Sum(r => r.Cell(8).GetValue<decimal>())
            .Should().Be(summary.Cell(9, 2).GetValue<decimal>());
        summary.Column(1).CellsUsed().Select(c => c.GetString()).Should().NotContain("Salary");
        summary.Column(1).CellsUsed().Select(c => c.GetString()).Should().NotContain("Hidden");

        foreach (var sheet in workbook.Worksheets.Skip(1))
            sheet.CellsUsed().Where(c => c.DataType == XLDataType.Text)
                .Select(c => c.GetString()).Should().NotContain("Hidden");

        // Editing a transaction flows through SUMIF, sheet links, totals, and both averages.
        october.Cell(2, 6).Value = 200m;
        workbook.RecalculateAllFormulas();
        summary.Cell(categoryRow, 8).GetValue<decimal>().Should().Be(230m);
        summary.Cell(categoryRow, 9).GetValue<decimal>().Should().Be(36m);
        summary.Cell(9, 2).GetValue<decimal>().Should().Be(260m);
        summary.Cell(10, 2).GetValue<decimal>().Should().Be(42m);
    }

    [Fact]
    public async Task Export_WithoutCategoriesOrTransactions_HasSixMonthsAndZeroAverage()
    {
        await using var context = TestDbContextFactory.CreateInMemoryDbContext();
        var bytes = await new ExpenseTransactionExportService(context).Export(new DateTime(2026, 12, 1));
        using var workbook = new XLWorkbook(new MemoryStream(bytes));
        workbook.Worksheets.Should().HaveCount(7);
        workbook.Worksheet("Summary").Cell(9, 2).GetValue<decimal>().Should().Be(0m);
        workbook.Worksheet("Summary").Cell(10, 2).GetValue<decimal>().Should().Be(0m);
        foreach (var sheet in workbook.Worksheets.Skip(1))
        {
            sheet.Cell(3, 6).FormulaA1.Should().Be("SUM(F2:F2)");
            sheet.Cell(3, 6).GetValue<decimal>().Should().Be(0m);
        }
    }
}
