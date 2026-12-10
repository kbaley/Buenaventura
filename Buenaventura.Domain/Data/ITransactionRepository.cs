using Buenaventura.Domain;
using Buenaventura.Services;
using Buenaventura.Shared;

namespace Buenaventura.Data
{
    public interface ITransactionRepository : IAppService
    {
        Task<TransactionListModel> GetByAccount(Guid accountId, string search = "", int page = 0, int pageSize = 50,
            bool isRestricted = false, bool uncategorizedOnly = false);
        Task Insert(TransactionForDisplay transaction);
        Task<Transaction> Update(TransactionForDisplay transaction);
        Task Delete(Guid transactionId);
        Task<TransactionForDisplay> Get(Guid transactionId);
        Task<TransactionListModel> GetInDateRange(Guid accountId, DateTime start, DateTime end);
        Task<TransactionListModel> GetByCategory(Guid categoryId, int page, int pageSize, DateTime? month = null,
            string? includeTags = null, string? excludeTags = null, bool isRestricted = false);
        Task<TransactionListModel> GetByTags(IEnumerable<string> includeTags, IEnumerable<string> excludeTags, int page, int pageSize);
        Task<List<string>> GetAvailableTags();
    }
}
