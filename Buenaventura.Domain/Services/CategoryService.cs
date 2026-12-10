using Buenaventura.Data;
using Buenaventura.Shared;
using Microsoft.EntityFrameworkCore;

namespace Buenaventura.Services;

public interface ICategoryService : IAppService
{
    Task<IEnumerable<CategoryModel>> GetCategories();
    Task DeleteCategory(Guid id);
    Task UpdateCategory(CategoryModel categoryModel);
    Task<CategoryModel> GetCategory(Guid id);
    Task<TransactionListModel> GetTransactions(Guid categoryId, int page, int pageSize, DateTime? month = null,
        string? includeTags = null, string? excludeTags = null, bool isRestricted = false);
}

public class CategoryService(
    BuenaventuraDbContext context,
    ITransactionRepository transactionRepo
) : ICategoryService
{
    public async Task<IEnumerable<CategoryModel>> GetCategories()
    {
        var categories = await context.Categories
            .GroupJoin(context.Transactions,
                category => category.CategoryId,
                transaction => transaction.CategoryId,
                (category, transaction) => new CategoryModel
                {
                    CategoryId = category.CategoryId,
                    Name = category.Name,
                    Type = CategoryType.REGULAR,
                    TimesUsed = transaction.Count(),
                    CategoryClass = category.Type,
                    IncludeInReports = category.IncludeInReports,
                    ExcludeFromTransactionReports = category.ExcludeFromTransactionReport
                })
            .OrderByDescending(c => c.TimesUsed)
            .ToListAsync();
        return categories;
    }

    public async Task DeleteCategory(Guid id)
    {
        await context.Categories.RemoveByIdAsync(id);
        await context.SaveChangesAsync();
    }

    public async Task UpdateCategory(CategoryModel categoryModel)
    {
        var category = await context.Categories.FindAsync(categoryModel.CategoryId);
        if (category == null)
        {
            throw new Exception("Category not found");
        }
        category.IncludeInReports = categoryModel.IncludeInReports;
        category.ExcludeFromTransactionReport = categoryModel.ExcludeFromTransactionReports;
        category.Name = categoryModel.Name;
        category.Type = categoryModel.CategoryClass;
        await context.SaveChangesAsync();
    }

    public async Task<CategoryModel> GetCategory(Guid id)
    {
        var category = await context.Categories.FindAsync(id);
        if (category == null)
        {
            throw new Exception("Category not found");
        }
        return new CategoryModel
        {
            CategoryId = category.CategoryId,
            Name = category.Name,
            CategoryClass = category.Type,
            IncludeInReports = category.IncludeInReports,
            ExcludeFromTransactionReports = category.ExcludeFromTransactionReport
        };
    }

    public Task<TransactionListModel> GetTransactions(Guid categoryId, int page, int pageSize, DateTime? month = null,
        string? includeTags = null, string? excludeTags = null, bool isRestricted = false)
    {
        return transactionRepo.GetByCategory(categoryId, page, pageSize, month, includeTags, excludeTags, isRestricted);
    }
}
