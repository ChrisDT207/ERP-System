using Erp.Web.Data;
using Erp.Web.Domain;
using Erp.Web.Models;
using Microsoft.EntityFrameworkCore;

namespace Erp.Web.Services;

public class InvoiceService(ErpDbContext db, UnitOfWork work, Display display)
{
    public Task AddPaymentAsync(PaymentInput input) => work.RunAsync(async () =>
    {
        var invoice = await LoadLockedAsync(input.InvoiceId);
        if (invoice.IsVoid) throw new BusinessRuleException($"{invoice.Number} is void.");
        if (input.RowVersion is null || !invoice.RowVersion.SequenceEqual(input.RowVersion))
            throw new BusinessRuleException("This invoice changed while you had it open. Check whether the payment is already listed.");
        var amount = OrderMath.Round(input.Amount);
        if (amount <= 0) throw new BusinessRuleException("Enter an amount above zero.");
        if (amount > invoice.Balance) throw new BusinessRuleException($"Only {display.Amount(invoice.Balance)} is still owed.");
        if (input.Date > display.Today) throw new BusinessRuleException("The payment date cannot be in the future.");

        invoice.AmountPaid += amount;
        invoice.Payments.Add(new Payment
        {
            Date = input.Date, Amount = amount, Method = input.Method, Reference = input.Reference?.Trim(),
        });
        await db.SaveChangesAsync();
    });

    /// <summary>Takes back a payment that was entered by mistake or refunded. The audit log keeps its details.</summary>
    public Task<int> RemovePaymentAsync(int paymentId) => work.RunAsync(async () =>
    {
        var invoiceId = await db.Payments.Where(p => p.Id == paymentId).Select(p => (int?)p.InvoiceId).FirstOrDefaultAsync()
            ?? throw new BusinessRuleException("That payment was already removed.");
        var invoice = await LoadLockedAsync(invoiceId);
        // Read after the lock: it may have been removed while this request waited.
        var payment = await db.Payments.FindAsync(paymentId) ?? throw new BusinessRuleException("That payment was already removed.");
        invoice.AmountPaid -= payment.Amount;
        db.Payments.Remove(payment);
        await db.SaveChangesAsync();
        return invoiceId;
    });

    private async Task<Invoice> LoadLockedAsync(int id)
    {
        await db.LockAsync<Invoice>(id);
        return await db.Invoices.FindAsync(id) ?? throw new BusinessRuleException("That invoice does not exist.");
    }
}
