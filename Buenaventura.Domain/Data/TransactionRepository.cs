using Buenaventura.Domain;
using Buenaventura.Shared;
using Microsoft.EntityFrameworkCore;

namespace Buenaventura.Data
{
    public class TransactionRepository( 
        BuenaventuraDbContext context
        ) : ITransactionRepository
    {
        private decimal _cadExchangeRate = decimal.MinValue;

        private async Task UpdateInvoiceBalance(Guid? invoiceId, Guid? transactionToIgnore = null)
        {
            if (!invoiceId.HasValue) return;

            // Load all invoice transactions into the cache so that we can work locally.
            // This is because we might have added or updated a related transaction that
            // hasn't been committed to the database yet.
            await context.Transactions
                .Where(t => t.InvoiceId == invoiceId.Value)
                .LoadAsync();
            var invoice = await context.Invoices.FindAsync(invoiceId.Value);
            if (invoice == null) return;
            await context.Entry(invoice).Collection(i => i.LineItems).LoadAsync();
            var payments = context.Transactions.Local
                .Where(t => t.InvoiceId == invoiceId.Value && (!transactionToIgnore.HasValue || t.TransactionId != transactionToIgnore.Value))
                .Sum(t => t.Amount);
            invoice.Balance = invoice.LineItems.Sum(li => li.Amount) - payments;
            context.Invoices.Update(invoice);
        }

        public async Task Delete(Guid transactionId)
        {
            var transaction = await context.Transactions
                .Include(t => t.LeftTransfer)
                .Include(t => t.RightTransfer)
                .Include(t => t.LeftTransfer!.RightTransaction)
                .SingleOrDefaultAsync(t => t.TransactionId == transactionId);
            if (transaction == null) return;
            await UpdateInvoiceBalance(transaction.InvoiceId, transactionId);
            context.Transactions.Remove(transaction);
            if (transaction.LeftTransfer != null)
            {
                context.Transactions.Remove(transaction.LeftTransfer.RightTransaction!);
                context.Transfers.Remove(transaction.LeftTransfer);
                context.Transfers.Remove(transaction.RightTransfer!);
            }
            await context.SaveChangesAsync();
        }

        public async Task<Transaction> Update(TransactionForDisplay transaction)
        {
            var dbTransaction = await context.Transactions
                .Include(t => t.Account)
                .Include(t => t.Category)
                .Include(t => t.RightTransfer)
                .Include(t => t.LeftTransfer)
                .ThenInclude(t => t!.RightTransaction)
                .ThenInclude(t => t!.Account)
                .SingleAsync(t => t.TransactionId == transaction.TransactionId);
            if (TransactionTypeChanged(transaction, dbTransaction))
            {
                throw new Exception("Can't change the type of the transaction");
            }
            if (IsTransferAndAccountChanged(transaction, dbTransaction))
            {
                throw new Exception("Can't change the destination account of a transfer");
            }
            var originalDescription = dbTransaction.Description;
            dbTransaction.AccountId = transaction.AccountId!.Value;
            dbTransaction.Vendor = transaction.Vendor;
            dbTransaction.Description = transaction.Description;
            dbTransaction.IsReconciled = transaction.IsReconciled;
            dbTransaction.InvoiceId = transaction.InvoiceId;
            dbTransaction.TransactionDate = transaction.TransactionDate;
            // Use persisted import provenance, even if the edit omits or changes the download ID.
            dbTransaction.IsImported |= !string.IsNullOrEmpty(dbTransaction.DownloadId);
            dbTransaction.DownloadId = transaction.DownloadId;
            if (!dbTransaction.IsImported)
            {
                // Only changed hashtags affect tags, so a bulk removal survives later edits.
                var originalDescriptionTags = TransactionTagFormatter.ParseHashTags(originalDescription);
                var descriptionTags = TransactionTagFormatter.ParseHashTags(transaction.Description);
                var removedTags = originalDescriptionTags.Except(descriptionTags, StringComparer.OrdinalIgnoreCase);
                var addedTags = descriptionTags.Except(originalDescriptionTags, StringComparer.OrdinalIgnoreCase);
                dbTransaction.Tags = TransactionTagFormatter.Serialize(
                    TransactionTagFormatter.Deserialize(dbTransaction.Tags)
                        .Except(removedTags, StringComparer.OrdinalIgnoreCase)
                        .Concat(addedTags));
            }
            dbTransaction.Category = await context.GetOrCreateCategory(transaction.Category);

            await UpdateAmount(dbTransaction, transaction);

            context.Transactions.Update(dbTransaction);
            await UpdateInvoiceBalance(transaction.InvoiceId);
            await AddOrUpdateVendor(transaction.Vendor!, transaction.Category.CategoryId);
            await context.SaveChangesAsync();
            return dbTransaction;
        }

        private bool IsTransferAndAccountChanged(TransactionForDisplay transaction, Transaction dbTransaction)
        {
            if (dbTransaction.TransactionType != TransactionType.TRANSFER && dbTransaction.TransactionType != TransactionType.INVESTMENT)
                return false;
            if (dbTransaction.LeftTransfer!.RightTransaction!.AccountId != transaction.Category.TransferAccountId)
                return false;
            return true;
        }

        private bool TransactionTypeChanged(TransactionForDisplay transaction, Transaction dbTransaction)
        {
            return dbTransaction.TransactionType != transaction.TransactionType;
        }

        private async Task UpdateAmount(Transaction dbTransaction, TransactionForDisplay transaction)
        {
            if (dbTransaction.Amount == transaction.Amount) return;

            await LoadCadExchangeRate();
            TransactionAmountUpdater updater;
            switch (dbTransaction.TransactionType)
            {
                case TransactionType.REGULAR:
                case TransactionType.INVOICE_PAYMENT:
                case TransactionType.MORTGAGE_PAYMENT:
                case TransactionType.DIVIDEND:
                    updater = new TransactionAmountUpdaterRegular(dbTransaction, _cadExchangeRate);
                    updater.UpdateAmount(transaction.Amount);
                    break;
                case TransactionType.TRANSFER:
                case TransactionType.INVESTMENT:
                    await context.Entry(dbTransaction).Reference(t => t.LeftTransfer).LoadAsync();
                    await context.Entry(dbTransaction.LeftTransfer!).Reference(t => t.RightTransaction).LoadAsync();
                    updater = new TransactionAmountUpdaterTransfer(dbTransaction, _cadExchangeRate);
                    
                    var relatedTransaction = updater.UpdateAmount(transaction.Amount);
                    if (relatedTransaction != null)
                    {
                        context.Transactions.Update(relatedTransaction);
                    }
                    break;
                default:
                    throw new ArgumentOutOfRangeException();
            }
        }

        private async Task AddOrUpdateVendor(string vendorName, Guid? categoryId)
        {
            if (!categoryId.HasValue) return;
            if (string.IsNullOrWhiteSpace(vendorName)) return;
            var vendor = context.Vendors.SingleOrDefault(v => v.Name.ToLower() == vendorName.ToLower());
            if (vendor == null)
            {
                vendor = new Vendor
                {
                    VendorId = Guid.NewGuid(),
                    Name = vendorName,
                    LastTransactionCategoryId = categoryId.Value
                };
                context.Vendors.Add(vendor);
            }
            else
            {
                vendor.LastTransactionCategoryId = categoryId.Value;
            }

            await context.SaveChangesAsync();
        }

        private async Task LoadCadExchangeRate()
        {
            if (_cadExchangeRate > decimal.MinValue) return;
            _cadExchangeRate = await context.Currencies.GetCadExchangeRate();
        }

        public async Task Insert(TransactionForDisplay transactionDto)
        {
            await LoadCadExchangeRate();
            var transaction = transactionDto.ShallowMap();
            transaction.Category = await context.GetOrCreateCategory(transactionDto.Category);
            var exchangeRate = 1.0m;
            if (await GetCurrencyFor(transaction.AccountId) == "CAD")
            {
                exchangeRate = _cadExchangeRate;
            }

            transaction.AmountInBaseCurrency = Math.Round(transaction.Amount / exchangeRate, 2);
            await context.Transactions.AddAsync(transaction);
            var bankFeeTransactions = (await GetBankFeeTransactions(transactionDto)).ToList();
            foreach (var trx in bankFeeTransactions)
            {
                trx.AmountInBaseCurrency = Math.Round(trx.Amount / exchangeRate, 2);
                await context.Transactions.AddAsync(trx);
            }
            await UpdateInvoiceBalance(transaction.InvoiceId);
            await AddOrUpdateVendor(transactionDto.Vendor!, transactionDto.Category.CategoryId);
            if (transactionDto.Category.Type == CategoryType.TRANSFER)
            {
                await CreateTransferFrom(transactionDto, transaction.TransactionId);
            }
            await context.SaveChangesAsync();
        }

        private async Task<string> GetCurrencyFor(Guid accountId)
        {
            return (await context.Accounts.FindAsync(accountId))!.Currency;
        }

        private async Task CreateTransferFrom(TransactionForDisplay transactionDto, Guid relatedTransactionId)
        {
            if (transactionDto.Category.TransferAccountId == null)
            {
                throw new Exception("No account specified to transfer to");
            }
            var rightTransaction = transactionDto.ShallowMap();
            rightTransaction.TransactionId = Guid.NewGuid();
            rightTransaction.AccountId = transactionDto.Category.TransferAccountId.Value;
            rightTransaction.Amount = 0 - transactionDto.Amount;
            await LoadCadExchangeRate();
            var sourceCurrency = await GetCurrencyFor(transactionDto.AccountId!.Value);
            var destCurrency = await GetCurrencyFor(transactionDto.Category.TransferAccountId.Value);
            switch (sourceCurrency)
            {
                case "USD" when destCurrency == "CAD":
                    rightTransaction.AmountInBaseCurrency = rightTransaction.Amount;
                    rightTransaction.Amount = Math.Round(rightTransaction.Amount * _cadExchangeRate, 2);
                    break;
                case "CAD" when destCurrency == "USD":
                    rightTransaction.AmountInBaseCurrency = Math.Round(rightTransaction.Amount / _cadExchangeRate, 2);
                    rightTransaction.Amount = Math.Round(rightTransaction.Amount / _cadExchangeRate, 2);
                    break;
                case "CAD" when destCurrency == "CAD":
                    rightTransaction.AmountInBaseCurrency = Math.Round(rightTransaction.Amount / _cadExchangeRate, 2);
                    break;
                default:
                    rightTransaction.AmountInBaseCurrency = rightTransaction.Amount;
                    break;
            }
            context.Transactions.Add(rightTransaction);
            context.Transfers.Add(new Transfer
            {
                TransferId = Guid.NewGuid(),
                LeftTransactionId = relatedTransactionId,
                RightTransactionId = rightTransaction.TransactionId
            });
            context.Transfers.Add(new Transfer
            {
                TransferId = Guid.NewGuid(),
                RightTransactionId = relatedTransactionId,
                LeftTransactionId = rightTransaction.TransactionId
            });
        }

        public async Task<TransactionListModel> GetInDateRange(Guid accountId, DateTime start, DateTime end)
        {
            var transactionList = await context.Transactions
                .Include(t => t.LeftTransfer)
                .Include(t => t.LeftTransfer!.RightTransaction)
                .Include(t => t.LeftTransfer!.RightTransaction!.Account)
                .Include(t => t.Category)
                .Include(t => t.Account)
                .Where(t => t.AccountId == accountId
                            && t.TransactionDate >= start
                            && t.TransactionDate <= end
                    )
                .OrderByDescending(t => t.TransactionDate)
                .ThenByDescending(t => t.EnteredDate)
                .ThenBy(t => t.TransactionId)
                .ToListAsync();
            var transactions = transactionList
                .Where(t => t != null)
                .Select(t => t.ToDto())
                .ToList();

            var totalTransactionCount = await context.Transactions
                .CountAsync(t => t.AccountId == accountId
                                 && t.TransactionDate >= start
                                 && t.TransactionDate <= end);
            var endingBalance = await context.Transactions
                .Where(t => t.AccountId == accountId)
                .OrderByDescending(t => t.TransactionDate)
                .ThenByDescending(t => t.EnteredDate)
                .ThenBy(t => t.TransactionId)
                .SumAsync(t => t.Amount);
            var startingBalance = endingBalance - transactions.Sum(t => t.Amount);
            transactions.ForEach(t => {
                t.SetDebitAndCredit();
                t.RunningTotal = endingBalance;
                endingBalance -= t.Amount;
            });

            var model = new TransactionListModel
            {
                Items = transactions,
                StartingBalance = startingBalance,
                TotalCount = totalTransactionCount
            };
            return model;
        }

        public async Task<TransactionListModel> GetByCategory(Guid categoryId, int page, int pageSize,
            DateTime? month = null, string? includeTags = null, string? excludeTags = null, bool isRestricted = false)
        {
            var query = context.Transactions
                .Include(t => t.LeftTransfer)
                .Include(t => t.LeftTransfer!.RightTransaction)
                .Include(t => t.LeftTransfer!.RightTransaction!.Account)
                .Include(t => t.Category)
                .Include(t => t.Account)
                .Where(t => t.CategoryId == categoryId && (!isRestricted || !t.Category!.ExcludeFromTransactionReport));

            if (month is { } date)
            {
                var start = new DateTime(date.Year, date.Month, 1);
                query = query.Where(t => t.Category!.Type == "Expense" && t.TransactionDate >= start);
                if (date.Year != 9999 || date.Month != 12)
                {
                    var end = start.AddMonths(1);
                    query = query.Where(t => t.TransactionDate < end);
                }
            }

            var ordered = query
                .OrderByDescending(t => t.TransactionDate)
                .ThenByDescending(t => t.EnteredDate)
                .ThenBy(t => t.TransactionId);
            var included = TransactionTagFormatter.ParseTagText(includeTags);
            var excluded = TransactionTagFormatter.ParseTagText(excludeTags);
            int totalCount;
            decimal? spendingTotal = null;
            List<Transaction> pageItems;
            if (month.HasValue || included.Count > 0 || excluded.Count > 0)
            {
                var matches = (await ordered.ToListAsync())
                    .Where(t => TransactionTagFormatter.Matches(t.Tags, included, excluded))
                    .ToList();
                totalCount = matches.Count;
                if (month.HasValue)
                    spendingTotal = -matches.Sum(t => t.AmountInBaseCurrency);
                pageItems = matches.Skip(pageSize * page).Take(pageSize).ToList();
            }
            else
            {
                totalCount = await query.CountAsync();
                pageItems = await ordered.Skip(pageSize * page).Take(pageSize).ToListAsync();
            }

            var transactions = pageItems.Select(t => t.ToDto()).ToList();
            transactions.ForEach(t => {
                t.SetDebitAndCredit();
                t.RunningTotal = 0m;
            });

            var model = new TransactionListModel
            {
                Items = transactions,
                StartingBalance = 0m,
                TotalCount = totalCount,
                SpendingTotal = spendingTotal
            };
            return model;
        }

        public async Task<TransactionListModel> GetByTags(IEnumerable<string> includeTags, IEnumerable<string> excludeTags, int page, int pageSize)
        {
            var transactionList = await context.Transactions
                .Include(t => t.LeftTransfer)
                .Include(t => t.LeftTransfer!.RightTransaction)
                .Include(t => t.LeftTransfer!.RightTransaction!.Account)
                .Include(t => t.Category)
                .Include(t => t.Account)
                .Where(t => t.Category != null && t.Category.Type == "Expense")
                .OrderByDescending(t => t.TransactionDate)
                .ThenByDescending(t => t.EnteredDate)
                .ThenBy(t => t.TransactionId)
                .ToListAsync();

            var filteredTransactions = transactionList
                .Where(t => TransactionTagFormatter.Matches(t.Tags, includeTags, excludeTags))
                .ToList();
            var transactions = filteredTransactions
                .Skip(pageSize * page)
                .Take(pageSize)
                .Select(t => t.ToDto())
                .ToList();

            transactions.ForEach(t => {
                t.SetDebitAndCredit();
                t.RunningTotal = 0m;
            });

            return new TransactionListModel
            {
                Items = transactions,
                StartingBalance = 0m,
                TotalCount = filteredTransactions.Count
            };
        }

        public async Task<List<string>> GetAvailableTags()
        {
            var serializedTags = await context.Transactions
                .Where(t => t.Tags != "[]" && t.Tags != "")
                .Select(t => t.Tags)
                .ToListAsync();

            return TransactionTagFormatter.Normalize(
                serializedTags.SelectMany(TransactionTagFormatter.Deserialize));
        }

        public async Task<TransactionListModel> GetByAccount(Guid accountId, string search = "", int page = 0,
            int pageSize = 50, bool isRestricted = false, bool uncategorizedOnly = false)
        {
            var transactionList = await context.Transactions
                .Include(t => t.LeftTransfer)
                .Include(t => t.LeftTransfer!.RightTransaction)
                .Include(t => t.LeftTransfer!.RightTransaction!.Account)
                .Include(t => t.Category)
                .Include(t => t.Account)
                .Where(t => t.AccountId == accountId
                    && (string.IsNullOrWhiteSpace(search) 
                        || (t.Description ?? "").ToLower().Contains(search.ToLower())
                        || t.Vendor != null && t.Vendor.ToLower().Contains(search.ToLower())
                        || t.Category != null && t.Category.Name.ToLower().Contains(search.ToLower())
                        || t.Tags.ToLower().Contains(search.ToLower()))
                    // ReSharper disable once SpecifyACultureInStringConversionExplicitly
                        || t.Amount.ToString() == search
                    // ReSharper disable once SpecifyACultureInStringConversionExplicitly
                        || (-t.Amount).ToString() == search
                    )
                .Where(t => !isRestricted || t.Category == null || !t.Category.ExcludeFromTransactionReport)
                .Where(t => !uncategorizedOnly || (t.CategoryId == null && t.TransactionType == TransactionType.REGULAR))
                .OrderByDescending(t => t.TransactionDate)
                .ThenByDescending(t => t.EnteredDate)
                .ThenBy(t => t.TransactionId)
                .Skip(pageSize * page).Take(pageSize)
                .ToListAsync();
            var transactions = transactionList
                .Where(t => t != null)
                .Select(t => t.ToDto())
                .ToList();

            var totalTransactionCount = await context.Transactions
                .Where(t => t.AccountId == accountId
                            && (string.IsNullOrWhiteSpace(search)
                        || (t.Description ?? "").ToLower().Contains(search.ToLower())
                        || t.Vendor != null && t.Vendor.ToLower().Contains(search.ToLower())
                        || t.Category != null && t.Category.Name.ToLower().Contains(search.ToLower())
                        || t.Tags.ToLower().Contains(search.ToLower()))
                    // ReSharper disable once SpecifyACultureInStringConversionExplicitly
                        || t.Amount.ToString() == search
                    // ReSharper disable once SpecifyACultureInStringConversionExplicitly
                        || (-t.Amount).ToString() == search)
                .Where(t => !isRestricted || t.Category == null || !t.Category.ExcludeFromTransactionReport)
                .Where(t => !uncategorizedOnly || (t.CategoryId == null && t.TransactionType == TransactionType.REGULAR))
                .CountAsync();
            var endingBalance = await context.Transactions
                .Where(t => t.AccountId == accountId)
                .Where(t => !isRestricted || t.Category == null || !t.Category.ExcludeFromTransactionReport)
                .OrderByDescending(t => t.TransactionDate)
                .ThenByDescending(t => t.EnteredDate)
                .ThenBy(t => t.TransactionId)
                .Skip(pageSize * page)
                .SumAsync(t => t.Amount);
            var startingBalance = endingBalance - transactions.Sum(t => t.Amount);
            transactions.ForEach(t => {
                t.SetDebitAndCredit();
                t.RunningTotal = endingBalance;
                endingBalance -= t.Amount;
            });

            var model = new TransactionListModel
            {
                Items = transactions,
                StartingBalance = startingBalance,
                TotalCount = totalTransactionCount
            };
            return model;
        }

        public async Task<TransactionForDisplay> Get(Guid transactionId)
        {
            var transaction = await context.Transactions
                .Include(t => t.LeftTransfer)
                .Include(t => t.LeftTransfer!.RightTransaction)
                .Include(t => t.LeftTransfer!.RightTransaction!.Account)
                .Include(t => t.Category)
                .Include(t => t.Account)
                .SingleOrDefaultAsync(t => t.TransactionId == transactionId);
            if (transaction == null)
            {
                return new TransactionForDisplay();
            }
            var mapped = transaction.ToDto();
            mapped.SetDebitAndCredit();
            return mapped;
        }

        private async Task<IEnumerable<Transaction>> GetBankFeeTransactions(TransactionForDisplay newTransaction)
        {
            var transactions = new List<Transaction>();
            var description = newTransaction.Description;
            if (!description.Contains("bf:", StringComparison.CurrentCultureIgnoreCase))
            {
                return transactions;
            }

            var category = context.GetOrCreateCategory("Bank Fees").GetAwaiter().GetResult();
            var vendor = ((await context.Accounts.FindAsync(newTransaction.AccountId!.Value))!).Vendor;
            newTransaction.Description = description.Substring(0, description.IndexOf("bf:", StringComparison.CurrentCultureIgnoreCase));
            var parsed = description.Substring(description.IndexOf("bf:", 0, StringComparison.CurrentCultureIgnoreCase));
            while (parsed.StartsWith("bf:", StringComparison.CurrentCultureIgnoreCase))
            {
                var next = parsed.IndexOf("bf:", 1, StringComparison.CurrentCultureIgnoreCase);
                if (next == -1) next = parsed.Length;
                var transactionData = parsed[3..next].Trim().Split(" ");
                if (decimal.TryParse(transactionData[0], out var amount))
                {
                    var bankFeeDescription = string.Join(" ", transactionData.Skip(1).ToArray());
                    var transaction = new Transaction
                    {
                        TransactionId = Guid.NewGuid(),
                        TransactionDate = newTransaction.TransactionDate,
                        AccountId = newTransaction.AccountId.Value,
                        CategoryId = category.CategoryId,
                        Category = category,
                        Description = bankFeeDescription,
                        Vendor = vendor,
                        Amount = 0 - amount,
                        EnteredDate = newTransaction.EnteredDate
                    };
                    transactions.Add(transaction);
                }
                parsed = parsed.Substring(next);
            }
            return transactions;
        }

    }
}
