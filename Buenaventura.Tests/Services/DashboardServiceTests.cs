using Buenaventura.Data;
using Buenaventura.Domain;
using Buenaventura.Services;
using Buenaventura.Tests.Helpers;
using FluentAssertions;
using Moq;
using Xunit;

namespace Buenaventura.Tests.Services;

public class DashboardServiceTests : IClassFixture<TestDbContextFixture>
{
    private readonly TestDbContextFixture _fixture;
    private readonly DashboardService _service;

    public DashboardServiceTests(TestDbContextFixture fixture)
    {
        _fixture = fixture;
        var reportRepo = new Mock<IReportRepository>();
        _service = new DashboardService(_fixture.Context, reportRepo.Object);
    }

    [Fact]
    public async Task GetInvestmentData_AccumulatesGainsAndLossesOnly()
    {
        var period = ReportPeriod.GetLast12Months();
        var reportRepo = new Mock<IReportRepository>(MockBehavior.Strict);
        for (var month = 0; month < 12; month++)
        {
            var start = period.Start.AddMonths(month);
            reportRepo.Setup(repo => repo.GetInvestmentChangeFor(start, start.LastDayOfMonth()))
                .ReturnsAsync(month % 2 == 0 ? 2000m : -500m);
        }
        var service = new DashboardService(_fixture.Context, reportRepo.Object);

        var result = (await service.GetInvestmentData()).ToList();

        result.Select(point => point.Value).Should().Equal(
            2000m, 1500m, 3500m, 3000m, 5000m, 4500m,
            6500m, 6000m, 8000m, 7500m, 9500m, 9000m);
        result.Select(point => point.Label).Should().Equal(Enumerable.Range(0, 12)
            .Select(month => period.Start.AddMonths(month).ToString("MMM yy")));
    }

    [Fact]
    public async Task GetPortfolioValueData_ReturnsMonthlyPortfolioBalancesWithoutAccumulatingThem()
    {
        var period = ReportPeriod.GetLast12Months();
        var dates = Enumerable.Range(0, 12)
            .Select(month => period.Start.AddMonths(month).LastDayOfMonth()).ToList();
        var balances = Enumerable.Range(0, 12)
            .Select(month => 200000m + (month % 2 == 0 ? month * 1000m : -month * 500m)).ToList();
        var reportRepo = new Mock<IReportRepository>(MockBehavior.Strict);
        for (var i = 0; i < dates.Count; i++)
            reportRepo.Setup(repo => repo.GetInvestmentTotalFor(dates[i])).ReturnsAsync(balances[i]);
        var service = new DashboardService(_fixture.Context, reportRepo.Object);

        var result = (await service.GetPortfolioValueData()).ToList();

        result.Select(point => point.Value).Should().Equal(balances);
        result.Select(point => point.Label).Should().Equal(dates.Select(date => date.ToString("MMM yy")));
        foreach (var date in dates)
            reportRepo.Verify(repo => repo.GetInvestmentTotalFor(date), Times.Once);
        reportRepo.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetLiquidAssetBalance_UsesCurrentAccountBalanceForCadAccounts()
    {
        _fixture.Context.Transactions.RemoveRange(_fixture.Context.Transactions);
        _fixture.Context.Accounts.RemoveRange(_fixture.Context.Accounts);
        await _fixture.Context.SaveChangesAsync();

        var cadAccount = TestDataFactory.AccountFaker.Generate();
        cadAccount.Currency = "CAD";
        cadAccount.AccountType = "Bank Account";
        cadAccount.IsHidden = false;

        var usdAccount = TestDataFactory.AccountFaker.Generate();
        usdAccount.Currency = "USD";
        usdAccount.AccountType = "Cash";
        usdAccount.IsHidden = false;

        _fixture.Context.Accounts.AddRange(cadAccount, usdAccount);

        _fixture.Context.Transactions.AddRange(
            new Transaction
            {
                TransactionId = Guid.NewGuid(),
                AccountId = cadAccount.AccountId,
                Amount = 100m,
                AmountInBaseCurrency = 75m,
                TransactionDate = DateTime.UtcNow
            },
            new Transaction
            {
                TransactionId = Guid.NewGuid(),
                AccountId = cadAccount.AccountId,
                Amount = -100m,
                AmountInBaseCurrency = -50m,
                TransactionDate = DateTime.UtcNow
            },
            new Transaction
            {
                TransactionId = Guid.NewGuid(),
                AccountId = usdAccount.AccountId,
                Amount = 20m,
                AmountInBaseCurrency = 20m,
                TransactionDate = DateTime.UtcNow
            });

        await _fixture.Context.SaveChangesAsync();

        var result = await _service.GetLiquidAssetBalance();

        result.Should().Be(20m);
    }

    [Theory]
    [InlineData(-9920.30)]
    [InlineData(9920.30)]
    public async Task GetIncomeExpenseData_ExcludesInvestmentGainsLossesAndDepreciationButKeepsIncomeAndSpending(decimal marketMovement)
    {
        await using var context = TestDbContextFactory.CreateInMemoryDbContext();
        var service = new DashboardService(context, Mock.Of<IReportRepository>());
        var month = ReportPeriod.GetLast12MonthsFromLastMonth().End.AddMonths(-1);
        var account = TestDataFactory.AccountFaker.Generate();
        var consulting = new Category { Name = "Kyle Income", Type = "Income" };
        var gainLoss = new Category { Name = "Gain/loss on investments", Type = "Income" };
        var entries = new[]
        {
            (Category: gainLoss, Amount: marketMovement),
            (Category: new Category { Name = "Liza Income", Type = "Income" }, Amount: 4000m),
            (Category: new Category { Name = "Investment Income", Type = "Income" }, Amount: 647.26m),
            (Category: new Category { Name = "Interest", Type = "Income" }, Amount: 0.58m),
            (Category: new Category { Name = "Groceries", Type = "Expense" }, Amount: -200m),
            (Category: new Category { Name = "Depreciation", Type = "Expense" }, Amount: -500m)
        };
        foreach (var entry in entries)
        {
            context.Transactions.Add(new Transaction
            {
                Account = account,
                Category = entry.Category,
                Amount = entry.Amount,
                AmountInBaseCurrency = entry.Amount,
                TransactionDate = month.AddDays(10)
            });
        }
        context.Invoices.Add(new Invoice
        {
            InvoiceNumber = "November consulting",
            Date = month.AddDays(15),
            Customer = TestDataFactory.CustomerFaker.Generate(),
            LineItems =
            [
                new InvoiceLineItem { Category = consulting, Quantity = 1, UnitAmount = 21000m },
                new InvoiceLineItem { Category = consulting, Quantity = 2, UnitAmount = 2277m },
                new InvoiceLineItem { Category = gainLoss, Quantity = 1, UnitAmount = marketMovement }
            ]
        });
        await context.SaveChangesAsync();

        var result = (await service.GetIncomeExpenseData()).ToList();

        result.Should().HaveCount(12);
        var lastMonth = result.Single(point => point.Date == DateOnly.FromDateTime(month));
        lastMonth.Income.Should().Be(30201.84m);
        lastMonth.Expenses.Should().Be(200m);
        result.Where(point => point.Date != lastMonth.Date)
            .Should().OnlyContain(point => point.Income == 0m && point.Expenses == 0m);
    }
}
