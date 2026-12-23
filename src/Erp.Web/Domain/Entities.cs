using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.AspNetCore.Identity;

namespace Erp.Web.Domain;

public class AppUser : IdentityUser
{
    [MaxLength(100)] public string FullName { get; set; } = "";
    public bool IsActive { get; set; } = true;
    public bool MustChangePassword { get; set; }
}

/// <summary>Base for business records: timestamped, audited, and protected against simultaneous edits.</summary>
public abstract class Record
{
    public int Id { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    /// <summary>Lets EF detect that somebody else saved the record first.</summary>
    [Timestamp] public byte[] RowVersion { get; set; } = [];

    /// <summary>Human-readable name used in the audit log.</summary>
    [NotMapped] public abstract string DisplayName { get; }
}

public class Warehouse : Record
{
    [MaxLength(10)] public string Code { get; set; } = "";
    [MaxLength(100)] public string Name { get; set; } = "";
    [MaxLength(300)] public string? Address { get; set; }
    public bool IsActive { get; set; } = true;
    public override string DisplayName => Name;
}

public class Product : Record
{
    [MaxLength(40)] public string Sku { get; set; } = "";
    [MaxLength(150)] public string Name { get; set; } = "";
    [MaxLength(80)] public string? Category { get; set; }
    [MaxLength(20)] public string Unit { get; set; } = "each";
    [MaxLength(2000)] public string? Description { get; set; }

    /// <summary>Before tax.</summary>
    public decimal SalePrice { get; set; }
    public decimal TaxRate { get; set; }

    /// <summary>Moving weighted average of what the stock cost. Changed by receiving goods, never by hand.</summary>
    public decimal AverageCost { get; set; }

    /// <summary>At or below this quantity the product counts as low on stock.</summary>
    public int ReorderLevel { get; set; }
    public int ReorderQuantity { get; set; }
    public int? PreferredSupplierId { get; set; }
    public Supplier? PreferredSupplier { get; set; }
    public bool IsActive { get; set; } = true;

    public List<StockLevel> StockLevels { get; } = [];
    public override string DisplayName => $"{Sku} {Name}";
}

/// <summary>How much of a product is in a warehouse. Only StockService changes this.</summary>
public class StockLevel
{
    public int Id { get; set; }
    public int ProductId { get; set; }
    public Product Product { get; set; } = null!;
    public int WarehouseId { get; set; }
    public Warehouse Warehouse { get; set; } = null!;
    public int OnHand { get; set; }

    /// <summary>Promised to confirmed sales orders, but still on the shelf.</summary>
    public int Reserved { get; set; }
    [Timestamp] public byte[] RowVersion { get; set; } = [];

    [NotMapped] public int Available => OnHand - Reserved;
}

/// <summary>One change of stock on hand. Never edited or deleted: a mistake is corrected with a new movement.</summary>
public class StockMovement
{
    public int Id { get; set; }
    public DateTime At { get; set; }
    public int ProductId { get; set; }
    public Product Product { get; set; } = null!;
    public int WarehouseId { get; set; }
    public Warehouse Warehouse { get; set; } = null!;
    public MovementType Type { get; set; }

    /// <summary>Positive for stock in, negative for stock out.</summary>
    public int Quantity { get; set; }
    public int BalanceAfter { get; set; }
    public decimal UnitCost { get; set; }
    public int? SalesOrderId { get; set; }
    public SalesOrder? SalesOrder { get; set; }
    public int? PurchaseOrderId { get; set; }
    public PurchaseOrder? PurchaseOrder { get; set; }
    [MaxLength(300)] public string? Note { get; set; }
    [MaxLength(100)] public string UserName { get; set; } = "";
}

/// <summary>What customers and suppliers have in common.</summary>
public abstract class Partner : Record
{
    [MaxLength(150)] public string Name { get; set; } = "";
    [MaxLength(100)] public string? ContactName { get; set; }
    [MaxLength(256)] public string? Email { get; set; }
    [MaxLength(40)] public string? Phone { get; set; }
    [MaxLength(300)] public string? Address { get; set; }
    [MaxLength(30)] public string? TaxNumber { get; set; }
    public int PaymentTermsDays { get; set; } = 30;
    [MaxLength(2000)] public string? Notes { get; set; }
    public bool IsActive { get; set; } = true;
    public override string DisplayName => Name;
}

public class Supplier : Partner
{
    public int LeadTimeDays { get; set; } = 7;
}

public class Customer : Partner
{
    /// <summary>The most the customer may owe, open orders included. Empty means no limit.</summary>
    public decimal? CreditLimit { get; set; }
}

public class SalesOrder : Record
{
    [MaxLength(20)] public string Number { get; set; } = "";
    public int CustomerId { get; set; }
    public Customer Customer { get; set; } = null!;
    public int WarehouseId { get; set; }
    public Warehouse Warehouse { get; set; } = null!;
    public SalesOrderStatus Status { get; set; }
    public DateOnly OrderDate { get; set; }
    public DateOnly? RequiredDate { get; set; }
    [MaxLength(60)] public string? CustomerReference { get; set; }
    [MaxLength(2000)] public string? Notes { get; set; }
    public DateTime? FulfilledAt { get; set; }

    public decimal Subtotal { get; set; }
    public decimal Tax { get; set; }
    public decimal Total { get; set; }

    public List<SalesOrderLine> Lines { get; } = [];
    public Invoice? Invoice { get; set; }
    public override string DisplayName => Number;
}

public class SalesOrderLine
{
    public int Id { get; set; }
    public int SalesOrderId { get; set; }
    public SalesOrder SalesOrder { get; set; } = null!;
    public int ProductId { get; set; }
    public Product Product { get; set; } = null!;
    [MaxLength(150)] public string Description { get; set; } = "";
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal DiscountPercent { get; set; }
    public decimal TaxRate { get; set; }

    /// <summary>The product's average cost at the moment of fulfilment, so later purchases don't change past profit.</summary>
    public decimal UnitCost { get; set; }

    public decimal Net { get; set; }
    public decimal Tax { get; set; }
}

public class PurchaseOrder : Record
{
    [MaxLength(20)] public string Number { get; set; } = "";
    public int SupplierId { get; set; }
    public Supplier Supplier { get; set; } = null!;
    public int WarehouseId { get; set; }
    public Warehouse Warehouse { get; set; } = null!;
    public PurchaseOrderStatus Status { get; set; }
    public DateOnly OrderDate { get; set; }
    public DateOnly? ExpectedDate { get; set; }
    [MaxLength(2000)] public string? Notes { get; set; }

    /// <summary>Before tax.</summary>
    public decimal Total { get; set; }

    public List<PurchaseOrderLine> Lines { get; } = [];
    public override string DisplayName => Number;
}

public class PurchaseOrderLine
{
    public int Id { get; set; }
    public int PurchaseOrderId { get; set; }
    public PurchaseOrder PurchaseOrder { get; set; } = null!;
    public int ProductId { get; set; }
    public Product Product { get; set; } = null!;
    public int Quantity { get; set; }
    public int ReceivedQuantity { get; set; }
    public decimal UnitCost { get; set; }

    [NotMapped] public int Outstanding => Quantity - ReceivedQuantity;
}

/// <summary>Created when an order is fulfilled. Its lines are the order's lines, which can no longer change by then.</summary>
public class Invoice : Record
{
    [MaxLength(20)] public string Number { get; set; } = "";
    public int SalesOrderId { get; set; }
    public SalesOrder SalesOrder { get; set; } = null!;
    public int CustomerId { get; set; }
    public Customer Customer { get; set; } = null!;

    // Copied, so an invoice keeps saying what it said when it was issued.
    [MaxLength(150)] public string BillToName { get; set; } = "";
    [MaxLength(300)] public string? BillToAddress { get; set; }
    [MaxLength(30)] public string? BillToTaxNumber { get; set; }

    public DateOnly IssueDate { get; set; }
    public DateOnly DueDate { get; set; }
    public decimal Subtotal { get; set; }
    public decimal Tax { get; set; }
    public decimal Total { get; set; }
    public decimal AmountPaid { get; set; }
    public bool IsVoid { get; set; }

    public List<Payment> Payments { get; } = [];
    public override string DisplayName => Number;

    [NotMapped] public decimal Balance => IsVoid ? 0 : Total - AmountPaid;
    [NotMapped] public InvoiceStatus Status =>
        IsVoid ? InvoiceStatus.Void : AmountPaid >= Total ? InvoiceStatus.Paid : AmountPaid > 0 ? InvoiceStatus.PartlyPaid : InvoiceStatus.Unpaid;
    public bool IsOverdue(DateOnly today) => Balance > 0 && DueDate < today;
}

public class Payment : Record
{
    public int InvoiceId { get; set; }
    public Invoice Invoice { get; set; } = null!;
    public DateOnly Date { get; set; }
    public decimal Amount { get; set; }
    public PaymentMethod Method { get; set; }
    [MaxLength(80)] public string? Reference { get; set; }
    public override string DisplayName => FormattableString.Invariant($"Payment of {Amount:0.00}");
}

public class Expense : Record
{
    public DateOnly Date { get; set; }
    public ExpenseCategory Category { get; set; }
    [MaxLength(200)] public string Description { get; set; } = "";

    /// <summary>Before reclaimable tax.</summary>
    public decimal Amount { get; set; }
    public PaymentMethod Method { get; set; }
    [MaxLength(80)] public string? Reference { get; set; }
    public override string DisplayName => Description;
}

/// <summary>The next free number per document type. Taken inside the transaction, so numbers have no gaps.</summary>
public class NumberSequence
{
    [Key, MaxLength(10)] public string Prefix { get; set; } = "";
    public int Next { get; set; }
}

public class AuditEntry
{
    public int Id { get; set; }
    public DateTime At { get; set; }
    [MaxLength(450)] public string? UserId { get; set; }
    [MaxLength(100)] public string UserName { get; set; } = "";
    [MaxLength(40)] public string Action { get; set; } = "";
    [MaxLength(40)] public string EntityType { get; set; } = "";
    [MaxLength(450)] public string? EntityId { get; set; }
    [MaxLength(300)] public string Summary { get; set; } = "";

    /// <summary>JSON: field name to [old value, new value].</summary>
    public string? Changes { get; set; }
}
