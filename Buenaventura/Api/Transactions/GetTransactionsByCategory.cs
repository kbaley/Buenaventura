using Buenaventura.Domain;
using Buenaventura.Services;
using Buenaventura.Shared;
using FastEndpoints;
using Microsoft.AspNetCore.Identity;

namespace Buenaventura.Api;

internal record GetTransactionsByCategoryRequest(Guid CategoryId, int Page = 0, int PageSize = 50,
    DateTime? Month = null, string? IncludeTags = null, string? ExcludeTags = null);

internal class GetTransactionsByCategory(ICategoryService categoryService, UserManager<User> userManager)
    : Endpoint<GetTransactionsByCategoryRequest, TransactionListModel>
{
    public override void Configure()
    {
        Get($"/api/categories/{{CategoryId}}/transactions");
    }

    public override async Task HandleAsync(GetTransactionsByCategoryRequest request, CancellationToken ct)
    {
        var user = await userManager.GetUserAsync(User);
        var transactions = await categoryService.GetTransactions(request.CategoryId, request.Page, request.PageSize,
            request.Month, request.IncludeTags, request.ExcludeTags, isRestricted: user?.Restricted ?? false);
        await Send.OkAsync(transactions, cancellation: ct);
    }
}
