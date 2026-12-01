using Buenaventura.Services;
using FastEndpoints;

namespace Buenaventura.Api;

internal class DownloadExpenseTransactions(IExpenseTransactionExportService exportService)
    : EndpointWithoutRequest
{
    public override void Configure() => Get("/api/expenses/transactions/xlsx");

    public override async Task HandleAsync(CancellationToken ct)
    {
        var today = DateTime.Today;
        var bytes = await exportService.Export(today, ct);
        await Send.BytesAsync(bytes, $"expenses-{today.AddMonths(-5):yyyy-MM}-to-{today:yyyy-MM}.xlsx",
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", cancellation: ct);
    }
}
