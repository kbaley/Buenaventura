using Buenaventura.Domain;
using Buenaventura.Services;
using Buenaventura.Tests.Helpers;
using ClosedXML.Excel;
using FluentAssertions;
using Xunit;

namespace Buenaventura.Tests.Services;

public class CategoryTransactionExportServiceTests
{
    [Fact]
    public async Task Export_FiltersCategoryAndCalendarMonths_AndPreservesTransactionValues()
    {
        await using var context = TestDbContextFactory.CreateInMemoryDbContext();
        var category = TestDataFactory.CategoryFaker.Generate();
        var otherCategory = TestDataFactory.CategoryFaker.Generate();
        var account = TestDataFactory.AccountFaker.Generate();
        context.Categories.AddRange(category, otherCategory);
        context.Accounts.Add(account);
        var firstMonth = new DateTime(2025, 10, 1);

        Transaction Add(Guid categoryId, DateTime date, decimal amount)
        {
            var transaction = new Transaction
            {
                TransactionId = Guid.NewGuid(), CategoryId = categoryId,
                AccountId = account.AccountId, TransactionDate = date,
                Amount = amount, Vendor = "=1+1", Description = "Café & groceries"
            };
            context.Transactions.Add(transaction);
            return transaction;
        }

        Add(category.CategoryId, firstMonth.AddTicks(-1), -999);
        Add(category.CategoryId, firstMonth, -12.34m);
        Add(category.CategoryId, firstMonth.AddMonths(6).AddTicks(-1), 5.67m);
        Add(category.CategoryId, firstMonth.AddMonths(6), -999);
        Add(otherCategory.CategoryId, firstMonth, -999);
        // More than the UI page size must be exported.
        for (var i = 0; i < 60; i++)
            Add(category.CategoryId, firstMonth.AddMonths(2).AddDays(i % 20), -1);
        await context.SaveChangesAsync();

        var bytes = await new CategoryTransactionExportService(context)
            .Export(category.CategoryId, new DateTime(2026, 3, 15));
        using var workbook = new XLWorkbook(new MemoryStream(bytes));

        workbook.Worksheets.Select(s => s.Name).Should().Equal(
            "Summary", "Oct 2025", "Nov 2025", "Dec 2025", "Jan 2026", "Feb 2026", "Mar 2026");
        var october = workbook.Worksheet("Oct 2025");
        october.LastRowUsed()!.RowNumber().Should().Be(3);
        october.Cell(2, 1).GetDateTime().Should().Be(firstMonth);
        october.Cell(2, 2).GetString().Should().Be("=1+1");
        october.Cell(2, 2).HasFormula.Should().BeFalse();
        october.Cell(2, 3).GetString().Should().Be("Café & groceries");
        october.Cell(2, 4).GetString().Should().Be(account.Name);
        october.Cell(2, 5).GetValue<decimal>().Should().Be(-12.34m);
        workbook.Worksheet("Mar 2026").Cell(2, 5).GetValue<decimal>().Should().Be(5.67m);
        october.Cell(3, 5).FormulaA1.Should().Be("SUM(E2:E2)");
        october.Cell(3, 5).GetValue<decimal>().Should().Be(-12.34m);
        workbook.Worksheet("Dec 2025").Cell(62, 5).FormulaA1.Should().Be("SUM(E2:E61)");
        workbook.Worksheet("Dec 2025").Cell(62, 5).GetValue<decimal>().Should().Be(-60m);
        workbook.Worksheet("Nov 2025").Cell(3, 5).GetValue<decimal>().Should().Be(0m);

        var summary = workbook.Worksheet("Summary");
        summary.Cell(2, 2).FormulaA1.Should().Be("'Oct 2025'!E3");
        summary.Column(2).Cells(2, 7).Select(c => c.GetValue<decimal>()).Should()
            .Equal(-12.34m, 0m, -60m, 0m, 0m, 5.67m);
        summary.Cell(9, 2).FormulaA1.Should().Be("SUM(B2:B7)");
        summary.Cell(9, 2).GetValue<decimal>().Should().Be(-66.67m);
        summary.Cell(10, 2).FormulaA1.Should().Be("AVERAGE(B2:B6)");
        summary.Cell(10, 2).GetValue<decimal>().Should().Be(-14.468m);
    }

    [Fact]
    public async Task Export_WithoutTransactions_CreatesMonthlySheetsAndZeroSummary()
    {
        await using var context = TestDbContextFactory.CreateInMemoryDbContext();
        var bytes = await new CategoryTransactionExportService(context)
            .Export(Guid.NewGuid(), new DateTime(2026, 12, 1));
        using var workbook = new XLWorkbook(new MemoryStream(bytes));

        workbook.Worksheets.Should().HaveCount(7);
        foreach (var sheet in workbook.Worksheets.Skip(1))
        {
            sheet.Row(1).Cells(1, 5).Select(c => c.GetString()).Should()
                .Equal("Date", "Vendor", "Description", "Account", "Amount");
            sheet.LastRowUsed()!.RowNumber().Should().Be(3);
            sheet.Cell(3, 5).FormulaA1.Should().Be("SUM(E2:E2)");
            sheet.Cell(3, 5).GetValue<decimal>().Should().Be(0m);
        }
        workbook.Worksheet("Summary").Cell(9, 2).GetValue<decimal>().Should().Be(0m);
        workbook.Worksheet("Summary").Cell(10, 2).GetValue<decimal>().Should().Be(0m);
    }
}
