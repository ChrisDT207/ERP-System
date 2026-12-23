using System.ComponentModel.DataAnnotations;
using Erp.Web.Domain;
using Erp.Web.Services;

namespace Erp.Web.Models;

// Forms bind to these instead of the entities, so a request can only set the listed fields.

public abstract class RecordInput
{
    public int Id { get; set; }

    /// <summary>The version the form was opened with, to notice that somebody else saved in between.</summary>
    public byte[]? RowVersion { get; set; }
}

public class ProductInput : RecordInput
{
    [Required, StringLength(40), Display(Name = "SKU")] public string Sku { get; set; } = "";
    [Required, StringLength(150)] public string Name { get; set; } = "";
    [StringLength(80)] public string? Category { get; set; }
    [Required, StringLength(20)] public string Unit { get; set; } = "each";
    [StringLength(2000)] public string? Description { get; set; }
    [Range(0, 10_000_000), Display(Name = "Sale price")] public decimal SalePrice { get; set; }
    [Range(0, 100), Display(Name = "Tax rate (%)")] public decimal TaxRate { get; set; }
    [Range(0, 1_000_000), Display(Name = "Reorder level")] public int ReorderLevel { get; set; }
    [Range(0, 1_000_000), Display(Name = "Reorder quantity")] public int ReorderQuantity { get; set; }
    [Display(Name = "Preferred supplier")] public int? PreferredSupplierId { get; set; }
    [Display(Name = "Active")] public bool IsActive { get; set; } = true;

    // Only for a new product.
    [Range(0, 1_000_000), Display(Name = "Opening stock")] public int OpeningQuantity { get; set; }
    [Range(0, 10_000_000), Display(Name = "Cost per unit")] public decimal OpeningCost { get; set; }
    [Display(Name = "Warehouse")] public int? OpeningWarehouseId { get; set; }
}

public class WarehouseInput : RecordInput
{
    [Required, StringLength(10)] public string Code { get; set; } = "";
    [Required, StringLength(100)] public string Name { get; set; } = "";
    [StringLength(300)] public string? Address { get; set; }
    [Display(Name = "In use")] public bool IsActive { get; set; } = true;
}

public abstract class PartnerInput : RecordInput
{
    [Required, StringLength(150)] public string Name { get; set; } = "";
    [StringLength(100), Display(Name = "Contact person")] public string? ContactName { get; set; }
    [EmailAddress, StringLength(256)] public string? Email { get; set; }
    [StringLength(40)] public string? Phone { get; set; }
    [StringLength(300)] public string? Address { get; set; }
    [StringLength(30), Display(Name = "Tax number")] public string? TaxNumber { get; set; }
    [Range(0, 365), Display(Name = "Payment terms (days)")] public int PaymentTermsDays { get; set; } = 30;
    [StringLength(2000)] public string? Notes { get; set; }
    [Display(Name = "Active")] public bool IsActive { get; set; } = true;

    protected void CopyFrom(Partner partner) =>
        (Id, RowVersion, Name, ContactName, Email, Phone, Address, TaxNumber, PaymentTermsDays, Notes, IsActive) =
        (partner.Id, partner.RowVersion, partner.Name, partner.ContactName, partner.Email, partner.Phone, partner.Address,
            partner.TaxNumber, partner.PaymentTermsDays, partner.Notes, partner.IsActive);

    protected void CopyTo(Partner partner) =>
        (partner.Name, partner.ContactName, partner.Email, partner.Phone, partner.Address, partner.TaxNumber,
            partner.PaymentTermsDays, partner.Notes, partner.IsActive) =
        (Name.Trim(), ContactName?.Trim(), Email?.Trim(), Phone?.Trim(), Address?.Trim(), TaxNumber?.Trim(),
            PaymentTermsDays, Notes?.Trim(), IsActive);
}

public class SupplierInput : PartnerInput
{
    [Range(0, 365), Display(Name = "Lead time (days)")] public int LeadTimeDays { get; set; } = 7;

    public static SupplierInput From(Supplier supplier)
    {
        var input = new SupplierInput { LeadTimeDays = supplier.LeadTimeDays };
        input.CopyFrom(supplier);
        return input;
    }

    public void ApplyTo(Supplier supplier)
    {
        CopyTo(supplier);
        supplier.LeadTimeDays = LeadTimeDays;
    }
}

public class CustomerInput : PartnerInput
{
    [Range(0, 1_000_000_000), Display(Name = "Credit limit")] public decimal? CreditLimit { get; set; }

    public static CustomerInput From(Customer customer)
    {
        var input = new CustomerInput { CreditLimit = customer.CreditLimit };
        input.CopyFrom(customer);
        return input;
    }

    public void ApplyTo(Customer customer)
    {
        CopyTo(customer);
        customer.CreditLimit = CreditLimit;
    }
}

/// <summary>A row of the line editor. Rows without a product are ignored. Price is the cost on purchase orders.</summary>
public class OrderLineInput
{
    public int? ProductId { get; set; }
    [Range(1, 1_000_000, ErrorMessage = "Enter quantities between 1 and 1,000,000.")] public int? Quantity { get; set; }
    [Range(0, 10_000_000, ErrorMessage = "Enter prices of 0 or more.")] public decimal? Price { get; set; }
    [Range(0, 100, ErrorMessage = "Enter discounts between 0 and 100%.")] public decimal? DiscountPercent { get; set; }
}

public class SalesOrderInput : RecordInput
{
    [Range(1, int.MaxValue, ErrorMessage = "Choose a customer."), Display(Name = "Customer")] public int CustomerId { get; set; }
    [Range(1, int.MaxValue, ErrorMessage = "Choose a warehouse."), Display(Name = "Ship from")] public int WarehouseId { get; set; }
    [Display(Name = "Required by")] public DateOnly? RequiredDate { get; set; }
    [StringLength(60), Display(Name = "Customer’s reference")] public string? CustomerReference { get; set; }
    [StringLength(2000)] public string? Notes { get; set; }
    public List<OrderLineInput> Lines { get; set; } = [];
}

public class PurchaseOrderInput : RecordInput
{
    [Range(1, int.MaxValue, ErrorMessage = "Choose a supplier."), Display(Name = "Supplier")] public int SupplierId { get; set; }
    [Range(1, int.MaxValue, ErrorMessage = "Choose a warehouse."), Display(Name = "Deliver to")] public int WarehouseId { get; set; }
    [Display(Name = "Expected on")] public DateOnly? ExpectedDate { get; set; }
    [StringLength(2000)] public string? Notes { get; set; }
    public List<OrderLineInput> Lines { get; set; } = [];
}

public class ReceiveInput : RecordInput
{
    /// <summary>Order line id to the quantity that arrived.</summary>
    public Dictionary<int, int?> Quantities { get; set; } = [];
    [StringLength(100), Display(Name = "Delivery note number")] public string? DeliveryNote { get; set; }
}

public class StockAdjustmentInput
{
    [Range(1, int.MaxValue, ErrorMessage = "Choose a product."), Display(Name = "Product")] public int ProductId { get; set; }
    [Range(1, int.MaxValue, ErrorMessage = "Choose a warehouse."), Display(Name = "Warehouse")] public int WarehouseId { get; set; }
    [Display(Name = "What to do")] public AdjustmentMode Mode { get; set; }
    [Range(0, StockService.MaxQuantity)] public int Quantity { get; set; }
    [Required(ErrorMessage = "Say why, for the stock history."), StringLength(300)] public string Reason { get; set; } = "";
}

public class StockTransferInput
{
    [Range(1, int.MaxValue, ErrorMessage = "Choose a product."), Display(Name = "Product")] public int ProductId { get; set; }
    [Range(1, int.MaxValue, ErrorMessage = "Choose a warehouse."), Display(Name = "From")] public int FromWarehouseId { get; set; }
    [Range(1, int.MaxValue, ErrorMessage = "Choose a warehouse."), Display(Name = "To")] public int ToWarehouseId { get; set; }
    [Range(1, StockService.MaxQuantity)] public int Quantity { get; set; } = 1;
}

public class PaymentInput
{
    public int InvoiceId { get; set; }
    public byte[]? RowVersion { get; set; }
    public DateOnly Date { get; set; }
    [Range(0.01, 1_000_000_000_000, ErrorMessage = "Enter an amount above zero.")] public decimal Amount { get; set; }
    public PaymentMethod Method { get; set; }
    [StringLength(80)] public string? Reference { get; set; }
}

public class ExpenseInput : RecordInput
{
    public DateOnly Date { get; set; }
    public ExpenseCategory Category { get; set; }
    [Required, StringLength(200)] public string Description { get; set; } = "";
    [Range(0.01, 1_000_000_000, ErrorMessage = "Enter an amount above zero.")] public decimal Amount { get; set; }
    [Display(Name = "Paid by")] public PaymentMethod Method { get; set; }
    [StringLength(80)] public string? Reference { get; set; }
}

public class LoginInput
{
    [Required, EmailAddress] public string Email { get; set; } = "";
    [Required, DataType(DataType.Password)] public string Password { get; set; } = "";
    [Display(Name = "Keep me signed in")] public bool RememberMe { get; set; }
    public string? ReturnUrl { get; set; }
}

public class ChangePasswordInput
{
    [Required, DataType(DataType.Password), Display(Name = "Current password")] public string CurrentPassword { get; set; } = "";
    [Required, DataType(DataType.Password), Display(Name = "New password")] public string NewPassword { get; set; } = "";
    [Required, DataType(DataType.Password), Display(Name = "Repeat new password")]
    [Compare(nameof(NewPassword), ErrorMessage = "The two new passwords do not match.")]
    public string ConfirmPassword { get; set; } = "";
}

public class UserInput
{
    public string? Id { get; set; }
    [Required, StringLength(100), Display(Name = "Full name")] public string FullName { get; set; } = "";
    [Required, EmailAddress, StringLength(256)] public string Email { get; set; } = "";
    [Required] public string Role { get; set; } = Roles.Sales;
    [Display(Name = "Can sign in")] public bool IsActive { get; set; } = true;

    /// <summary>Required for a new user; on an existing user it resets the password.</summary>
    [DataType(DataType.Password), Display(Name = "Temporary password")] public string? Password { get; set; }
}
