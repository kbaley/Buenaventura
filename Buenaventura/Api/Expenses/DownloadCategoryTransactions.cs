using Buenaventura.Services;
using FastEndpoints;

namespace Buenaventura.Api;

internal record DownloadCategoryTransactionsRequest(Guid CategoryId);

internal class DownloadCategoryTransactions(ICategoryTransactionExportService exportService)
    : Endpoint<DownloadCategoryTransactionsRequest>
{
    public override void Configure()
    {
        Get("/api/expenses/category/{CategoryId}/transactions/xlsx");
    }

    public override async Task HandleAsync(DownloadCategoryTransactionsRequest req, CancellationToken ct)
    {
        var today = DateTime.Today;
        var bytes = await exportService.Export(req.CategoryId, today, ct);
        await Send.BytesAsync(bytes, $"category-{req.CategoryId}-transactions-{today:yyyy-MM-dd}.xlsx",
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", cancellation: ct);
    }
}
