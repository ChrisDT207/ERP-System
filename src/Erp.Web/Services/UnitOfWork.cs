using Erp.Web.Data;
using Erp.Web.Domain;

namespace Erp.Web.Services;

/// <summary>A business rule said no. The message is written for the user and shown on the page.</summary>
public class BusinessRuleException(string message) : Exception(message);

/// <summary>
/// Runs a business operation in one database transaction: everything it does is saved, or nothing is.
///
/// Operations lock what they are about to change, always in this order, so two of them can wait for
/// each other but never deadlock: order, customer, products (by id), invoice, number sequence.
/// Locking a product covers its stock in every warehouse.
/// </summary>
public class UnitOfWork(ErpDbContext db)
{
    public async Task<T> RunAsync<T>(Func<Task<T>> work)
    {
        // Forget what was read before the locks were taken; it may be out of date.
        db.ChangeTracker.Clear();
        if (db.Database.CurrentTransaction is not null) return await work();

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            var result = await work();
            await transaction.CommitAsync();
            return result;
        }
        catch
        {
            db.ChangeTracker.Clear();
            throw;
        }
    }

    public Task RunAsync(Func<Task> work) => RunAsync(async () =>
    {
        await work();
        return true;
    });

    public async Task LockProductsAsync(IEnumerable<int> ids)
    {
        foreach (var id in ids.Distinct().Order()) await db.LockAsync<Product>(id);
    }
}
