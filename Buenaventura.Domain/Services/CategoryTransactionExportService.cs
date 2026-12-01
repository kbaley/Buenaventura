using System.Globalization;
using Buenaventura.Data;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;

namespace Buenaventura.Services;

public interface ICategoryTransactionExportService : IAppService
{
    Task<byte[]> Export(Guid categoryId, DateTime today, CancellationToken ct = default);
}

public class CategoryTransactionExportService(BuenaventuraDbContext context) : ICategoryTransactionExportService
{
    public async Task<byte[]> Export(Guid categoryId, DateTime today, CancellationToken ct = default)
    {
        var firstMonth = new DateTime(today.Year, today.Month, 1).AddMonths(-5);
        var end = firstMonth.AddMonths(6);
        var transactions = await context.Transactions.AsNoTracking()
            .Where(t => t.CategoryId == categoryId && t.TransactionDate >= firstMonth && t.TransactionDate < end)
            .OrderBy(t => t.TransactionDate).ThenBy(t => t.EnteredDate).ThenBy(t => t.TransactionId)
            .Select(t => new
            {
                t.TransactionDate, t.Vendor, t.Description,
                AccountName = t.Account == null ? "" : t.Account.Name,
                t.Amount
            })
            .ToListAsync(ct);

        using var workbook = new XLWorkbook();
        var summary = workbook.Worksheets.Add("Summary");
        summary.Cell(1, 1).Value = "Month";
        summary.Cell(1, 2).Value = "Total";
        for (var offset = 0; offset < 6; offset++)
        {
            var month = firstMonth.AddMonths(offset);
            var sheet = workbook.Worksheets.Add(month.ToString("MMM yyyy", CultureInfo.InvariantCulture));
            string[] headers = ["Date", "Vendor", "Description", "Account", "Amount"];
            for (var column = 0; column < headers.Length; column++)
                sheet.Cell(1, column + 1).Value = headers[column];

            var row = 2;
            foreach (var transaction in transactions.Where(t => t.TransactionDate.Year == month.Year && t.TransactionDate.Month == month.Month))
            {
                sheet.Cell(row, 1).Value = transaction.TransactionDate.Date;
                sheet.Cell(row, 2).Value = transaction.Vendor ?? "";
                sheet.Cell(row, 3).Value = transaction.Description ?? "";
                sheet.Cell(row, 4).Value = transaction.AccountName;
                sheet.Cell(row, 5).Value = transaction.Amount;
                row++;
            }

            sheet.Row(1).Style.Font.Bold = true;
            sheet.Row(1).Style.Fill.BackgroundColor = XLColor.LightGray;
            sheet.SheetView.FreezeRows(1);
            sheet.Range(1, 1, row - 1, 5).SetAutoFilter();
            // Keep a blank amount cell for empty months so SUM always has a valid range.
            var totalRow = Math.Max(row, 3);
            sheet.Cell(totalRow, 4).Value = "Total";
            sheet.Cell(totalRow, 5).FormulaA1 = $"SUM(E2:E{totalRow - 1})";
            sheet.Row(totalRow).Style.Font.Bold = true;
            sheet.Range(totalRow, 4, totalRow, 5).Style.Border.TopBorder = XLBorderStyleValues.Thin;
            summary.Cell(offset + 2, 1).Value = sheet.Name;
            summary.Cell(offset + 2, 2).FormulaA1 = $"'{sheet.Name}'!E{totalRow}";
            sheet.Column(1).Style.DateFormat.Format = "yyyy-mm-dd";
            sheet.Column(5).Style.NumberFormat.Format = "#,##0.00;[Red]-#,##0.00";
            sheet.Column(1).Width = 14;
            sheet.Column(2).Width = 30;
            sheet.Column(3).Width = 60;
            sheet.Column(4).Width = 30;
            sheet.Column(5).Width = 18;
            sheet.Columns(2, 4).Style.Alignment.WrapText = true;
        }

        summary.Cell(9, 1).Value = "Overall total";
        summary.Cell(9, 2).FormulaA1 = "SUM(B2:B7)";
        summary.Cell(10, 1).Value = "Average (previous five months)";
        summary.Cell(10, 2).FormulaA1 = "AVERAGE(B2:B6)";
        summary.Row(1).Style.Font.Bold = true;
        summary.Row(1).Style.Fill.BackgroundColor = XLColor.LightGray;
        summary.Rows(9, 10).Style.Font.Bold = true;
        summary.Column(1).Width = 40;
        summary.Column(2).Width = 18;
        summary.Column(2).Style.NumberFormat.Format = "#,##0.00;[Red]-#,##0.00";
        summary.SheetView.FreezeRows(1);

        using var stream = new MemoryStream();
        workbook.SaveAs(stream, new SaveOptions { EvaluateFormulasBeforeSaving = true });
        return stream.ToArray();
    }
}
