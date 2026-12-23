using System.ComponentModel.DataAnnotations;

namespace Erp.Web.Domain;

public enum SalesOrderStatus { Draft, Confirmed, Fulfilled, Cancelled }

public enum PurchaseOrderStatus
{
    Draft,
    Ordered,
    [Display(Name = "Partly received")] PartlyReceived,
    Received,
    /// <summary>Closed although some of it never arrived.</summary>
    [Display(Name = "Closed short")] ClosedShort,
    Cancelled,
}

public enum MovementType
{
    [Display(Name = "Opening stock")] Opening,
    Purchase,
    Sale,
    [Display(Name = "Sale reversed")] SaleReversed,
    Adjustment,
    [Display(Name = "Transfer out")] TransferOut,
    [Display(Name = "Transfer in")] TransferIn,
}

public enum AdjustmentMode
{
    [Display(Name = "Set to the counted quantity")] Count,
    [Display(Name = "Add")] Add,
    [Display(Name = "Remove")] Remove,
}

public enum InvoiceStatus
{
    Unpaid,
    [Display(Name = "Partly paid")] PartlyPaid,
    Paid,
    Void,
}

public enum PaymentMethod
{
    [Display(Name = "Bank transfer")] BankTransfer,
    Card,
    Cash,
    [Display(Name = "Debit order")] DebitOrder,
    Other,
}

public enum ExpenseCategory
{
    Rent,
    Salaries,
    Utilities,
    Transport,
    Marketing,
    Software,
    Maintenance,
    Insurance,
    [Display(Name = "Bank charges")] BankCharges,
    Other,
}

public static class Roles
{
    public const string Admin = "Admin";
    public const string Manager = "Manager";
    public const string Sales = "Sales";
    public const string Warehouse = "Warehouse";

    // For [Authorize(Roles = ...)]. Managers and admins can do everything the two teams can.
    public const string ManagerOrAdmin = Manager + "," + Admin;
    public const string CanSell = Sales + "," + ManagerOrAdmin;
    public const string CanHandleStock = Warehouse + "," + ManagerOrAdmin;

    public static readonly string[] All = [Admin, Manager, Sales, Warehouse];
}
