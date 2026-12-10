using Buenaventura.Client.Services;
using Buenaventura.Domain;
using Buenaventura.Services;
using Buenaventura.Shared;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Refit;
using Xunit;

namespace Buenaventura.Tests.Integration;

public class CategoryTransactionEndpointTests
{
    [Fact]
    public async Task GetTransactionsByCategory_BindsMonthAndTagsFromRefitRequest()
    {
        var categoryId = Guid.NewGuid();
        var month = new DateTime(2026, 11, 1);
        var userStore = new Mock<IUserStore<User>>();
        userStore.Setup(store => store.FindByIdAsync("123", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new User { Restricted = true });
        var categories = new Mock<ICategoryService>(MockBehavior.Strict);
        categories.Setup(service => service.GetTransactions(categoryId, 1, 10, month, "#Trip", "#Reimbursed", true))
            .ReturnsAsync(new TransactionListModel { SpendingTotal = 42.50m, TotalCount = 15 });

        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureServices(services =>
            {
                services.AddAuthentication(options => options.DefaultAuthenticateScheme = "Test")
                    .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>("Test", _ => { });
                services.AddSingleton(userStore.Object);
                services.AddSingleton(categories.Object);
            });
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });

        var api = RestService.For<ITransactionsApi>(client);
        var response = await api.GetTransactionsByCategory(categoryId, 1, 10, month, "#Trip", "#Reimbursed");

        response.SpendingTotal.Should().Be(42.50m);
        response.TotalCount.Should().Be(15);
    }
}
