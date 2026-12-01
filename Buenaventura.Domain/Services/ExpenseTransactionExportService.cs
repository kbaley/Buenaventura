using System.Globalization;
using Buenaventura.Data;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;

namespace Buenaventura.Services;

public interface IExpenseTransactionExportService : IAppService
{
    Task<byte[]> Export(DateTime today, CancellationToken ct = default);
}

public class ExpenseTransactionExportService(BuenaventuraDbContext context) : IExpenseTransactionExportService
{
    public async Task<byte[]> Export(DateTime today, CancellationToken ct = default)
    {
        var start = new DateTime(today.Year, today.Month, 1).AddMonths(-5);
        var end = start.AddMonths(6);
        var categories = await context.Categories.AsNoTracking()
            .Where(c => c.Type == "Expense" && !c.ExcludeFromTransactionReport)
            .OrderBy(c => c.Name).ThenBy(c => c.CategoryId).ToListAsync(ct);
        var transactions = await context.Transactions.AsNoTracking()
            .Where(t => t.TransactionDate >= start && t.TransactionDate < end
                && t.Category != null && t.Category.Type == "Expense"
                && !t.Category.ExcludeFromTransactionReport)
            .OrderBy(t => t.TransactionDate).ThenBy(t => t.EnteredDate).ThenBy(t => t.TransactionId)
            .Select(t => new
            {
                t.TransactionDate, t.Vendor, t.Description, t.CategoryId,
                CategoryName = t.Category!.Name,
                AccountName = t.Account == null ? "" : t.Account.Name,
                Expense = -t.AmountInBaseCurrency
            }).ToListAsync(ct);

        using var workbook = new XLWorkbook();
        var summary = workbook.Worksheets.Add("Summary");
        summary.Cell(1, 1).Value = "Month";
        summary.Cell(1, 2).Value = "Expenses (base currency)";
        summary.Cell(12, 1).Value = "Category";
        summary.Cell(12, 8).Value = "Six-month total";
        summary.Cell(12, 9).Value = "Average (previous five months)";
        for (var index = 0; index < categories.Count; index++)
            summary.Cell(13 + index, 1).Value = categories[index].Name;

        for (var offset = 0; offset < 6; offset++)
        {
            var month = start.AddMonths(offset);
            var sheet = workbook.Worksheets.Add(month.ToString("MMM yyyy", CultureInfo.InvariantCulture));
            string[] headers = ["Date", "Vendor", "Description", "Category", "Account", "Expense (base currency)", "Category ID"];
            for (var column = 0; column < headers.Length; column++)
                sheet.Cell(1, column + 1).Value = headers[column];
            var row = 2;
            foreach (var transaction in transactions.Where(t => t.TransactionDate.Year == month.Year && t.TransactionDate.Month == month.Month))
            {
                sheet.Cell(row, 1).Value = transaction.TransactionDate.Date;
                sheet.Cell(row, 2).Value = transaction.Vendor ?? "";
                sheet.Cell(row, 3).Value = transaction.Description ?? "";
                sheet.Cell(row, 4).Value = transaction.CategoryName;
                sheet.Cell(row, 5).Value = transaction.AccountName;
                sheet.Cell(row, 6).Value = transaction.Expense;
                sheet.Cell(row, 7).Value = transaction.CategoryId.ToString();
                row++;
            }

            var lastDataRow = Math.Max(2, row - 1);
            sheet.Range(1, 1, lastDataRow, 6).SetAutoFilter();
            var totalRow = lastDataRow + 1;
            sheet.Cell(totalRow, 5).Value = "Monthly total";
            sheet.Cell(totalRow, 6).FormulaA1 = $"SUM(F2:F{lastDataRow})";
            StyleHeader(sheet.Range(totalRow, 5, totalRow, 6));
            var categoryHeaderRow = totalRow + 3;
            sheet.Cell(categoryHeaderRow, 5).Value = "Category";
            sheet.Cell(categoryHeaderRow, 6).Value = "Total expenses";
            StyleHeader(sheet.Range(categoryHeaderRow, 5, categoryHeaderRow, 6));
            for (var index = 0; index < categories.Count; index++)
            {
                var categoryRow = categoryHeaderRow + index + 1;
                sheet.Cell(categoryRow, 5).Value = categories[index].Name;
                sheet.Cell(categoryRow, 7).Value = categories[index].CategoryId.ToString();
                // IDs keep identically named categories separate and avoid wildcard criteria in names.
                sheet.Cell(categoryRow, 6).FormulaA1 = $"SUMIF(G2:G{lastDataRow},G{categoryRow},F2:F{lastDataRow})";
                summary.Cell(13 + index, offset + 2).FormulaA1 = $"'{sheet.Name}'!F{categoryRow}";
            }
            summary.Cell(offset + 2, 1).Value = sheet.Name;
            summary.Cell(offset + 2, 2).FormulaA1 = $"'{sheet.Name}'!F{totalRow}";
            summary.Cell(12, offset + 2).Value = sheet.Name;
            StyleHeader(sheet.Range(1, 1, 1, 6));
            sheet.SheetView.FreezeRows(1);
            sheet.Column(1).Width = 14;
            sheet.Column(1).Style.DateFormat.Format = "yyyy-mm-dd";
            sheet.Columns(2, 5).Width = 30;
            sheet.Column(3).Width = 60;
            sheet.Columns(2, 5).Style.Alignment.WrapText = true;
            sheet.Column(6).Width = 25;
            sheet.Column(6).Style.NumberFormat.Format = "#,##0.00;[Red]-#,##0.00";
            sheet.Column(7).Hide();
        }

        summary.Cell(9, 1).Value = "Overall total";
        summary.Cell(9, 2).FormulaA1 = "SUM(B2:B7)";
        summary.Cell(10, 1).Value = "Average (previous five months)";
        summary.Cell(10, 2).FormulaA1 = "AVERAGE(B2:B6)";
        for (var index = 0; index < categories.Count; index++)
        {
            var row = index + 13;
            summary.Cell(row, 8).FormulaA1 = $"SUM(B{row}:G{row})";
            summary.Cell(row, 9).FormulaA1 = $"AVERAGE(B{row}:F{row})";
        }
        StyleHeader(summary.Range(1, 1, 1, 2));
        StyleHeader(summary.Range(12, 1, 12, 9));
        summary.Range(9, 1, 10, 2).Style.Font.Bold = true;
        summary.Column(1).Width = 42;
        summary.Columns(2, 9).Width = 25;
        summary.Column(9).Width = 34;
        summary.Columns(2, 9).Style.NumberFormat.Format = "#,##0.00;[Red]-#,##0.00";
        summary.SheetView.FreezeRows(1);
        using var stream = new MemoryStream();
        workbook.SaveAs(stream, new SaveOptions { EvaluateFormulasBeforeSaving = true });
        return stream.ToArray();
    }

    private static void StyleHeader(IXLRange range)
    {
        range.Style.Font.Bold = true;
        range.Style.Fill.BackgroundColor = XLColor.LightGray;
    }
}
