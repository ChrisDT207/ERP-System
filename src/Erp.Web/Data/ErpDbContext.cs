using System.Globalization;
using System.Text.Json;
using Erp.Web.Domain;
using Erp.Web.Services;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Erp.Web.Data;

public class ErpDbContext(DbContextOptions<ErpDbContext> options, ICurrentUser currentUser, TimeProvider clock)
    : IdentityDbContext<AppUser>(options)
{
    public DbSet<Warehouse> Warehouses => Set<Warehouse>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<StockLevel> StockLevels => Set<StockLevel>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<SalesOrder> SalesOrders => Set<SalesOrder>();
    public DbSet<SalesOrderLine> SalesOrderLines => Set<SalesOrderLine>();
    public DbSet<PurchaseOrder> PurchaseOrders => Set<PurchaseOrder>();
    public DbSet<PurchaseOrderLine> PurchaseOrderLines => Set<PurchaseOrderLine>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<Expense> Expenses => Set<Expense>();
    public DbSet<NumberSequence> NumberSequences => Set<NumberSequence>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<Warehouse>().HasIndex(w => w.Code).IsUnique();
        builder.Entity<Product>().HasIndex(p => p.Sku).IsUnique();
        builder.Entity<Product>().HasIndex(p => p.Name);
        builder.Entity<Supplier>().HasIndex(s => s.Name);
        builder.Entity<Customer>().HasIndex(c => c.Name);
        builder.Entity<SalesOrder>().HasIndex(o => o.Number).IsUnique();
        builder.Entity<SalesOrder>().HasIndex(o => o.Status);
        builder.Entity<PurchaseOrder>().HasIndex(o => o.Number).IsUnique();
        builder.Entity<PurchaseOrder>().HasIndex(o => o.Status);
        builder.Entity<Invoice>().HasIndex(i => i.Number).IsUnique();
        builder.Entity<Invoice>().HasIndex(i => i.IssueDate);
        builder.Entity<Expense>().HasIndex(e => e.Date);
        builder.Entity<StockMovement>().HasIndex(m => m.At);

        // The services check these rules and explain them to the user. The database repeats the
        // important ones, so that not even a bug can store impossible figures.
        builder.Entity<StockLevel>(level =>
        {
            level.HasIndex(l => new { l.ProductId, l.WarehouseId }).IsUnique();
            level.ToTable(t => t.HasCheckConstraint("CK_StockLevels_Quantities", "[Reserved] >= 0 AND [Reserved] <= [OnHand]"));
        });
        builder.Entity<SalesOrderLine>().ToTable(t => t.HasCheckConstraint("CK_SalesOrderLines_Quantity", "[Quantity] > 0"));
        builder.Entity<PurchaseOrderLine>().ToTable(t => t.HasCheckConstraint("CK_PurchaseOrderLines_Quantity",
            "[Quantity] > 0 AND [ReceivedQuantity] >= 0 AND [ReceivedQuantity] <= [Quantity]"));
        builder.Entity<Invoice>().ToTable(t => t.HasCheckConstraint("CK_Invoices_AmountPaid", "[AmountPaid] >= 0 AND [AmountPaid] <= [Total]"));

        builder.Entity<NumberSequence>().HasData(
            new NumberSequence { Prefix = "SO", Next = 1 },
            new NumberSequence { Prefix = "PO", Next = 1 },
            new NumberSequence { Prefix = "INV", Next = 1 });

        builder.Entity<AuditEntry>(audit =>
        {
            audit.HasIndex(a => a.At);
            audit.HasIndex(a => new { a.EntityType, a.EntityId });
        });

        // Nothing disappears because something else was deleted. Order lines are the exception:
        // they are part of their order and are replaced while a draft is edited.
        foreach (var key in builder.Model.GetEntityTypes()
                     .Where(t => t.ClrType.Namespace == typeof(Product).Namespace)
                     .SelectMany(t => t.GetForeignKeys()))
        {
            var child = key.DeclaringEntityType.ClrType;
            var parent = key.PrincipalEntityType.ClrType;
            var isLineOfOrder = (child == typeof(SalesOrderLine) && parent == typeof(SalesOrder))
                || (child == typeof(PurchaseOrderLine) && parent == typeof(PurchaseOrder));
            key.DeleteBehavior = isLineOfOrder ? DeleteBehavior.Cascade : DeleteBehavior.Restrict;
        }

        foreach (var property in builder.Model.GetEntityTypes().SelectMany(t => t.GetProperties()))
        {
            var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
            if (type.IsEnum)
            {
                // Text keeps the database readable and safe against reordering.
                property.SetProviderClrType(typeof(string));
                property.SetMaxLength(30);
            }
            else if (type == typeof(decimal))
            {
                property.SetPrecision(18);
                property.SetScale(property.Name is nameof(Product.AverageCost) or nameof(SalesOrderLine.UnitCost) ? 4 : 2);
            }
        }
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configuration) =>
        configuration.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();

    /// <summary>
    /// Makes other transactions that want to lock the same row wait until this one ends.
    /// Whatever is read after this call is therefore up to date, and stays that way.
    /// </summary>
    public async Task LockAsync<T>(int id) where T : Record
    {
        RequireTransaction();
        // The table name comes from the model, not from a user.
        var sql = "SELECT [Id] FROM [" + Model.FindEntityType(typeof(T))!.GetTableName() + "] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {0}";
        await Database.ExecuteSqlRawAsync(sql, id);
    }

    /// <summary>The next document number, for example SO-00042. A rollback gives the number back, so there are no gaps.</summary>
    public async Task<string> NextNumberAsync(string prefix)
    {
        RequireTransaction();
        var number = await Database.SqlQuery<int>(
            $"UPDATE [NumberSequences] SET [Next] = [Next] + 1 OUTPUT deleted.[Next] AS [Value] WHERE [Prefix] = {prefix}").ToListAsync();
        return $"{prefix}-{number.Single():00000}";
    }

    private void RequireTransaction()
    {
        if (Database.CurrentTransaction is null) throw new InvalidOperationException("This only makes sense inside a transaction.");
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess) =>
        throw new NotSupportedException("Use SaveChangesAsync so that changes are written to the audit log.");

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken ct = default)
    {
        var pending = StampAndCollectChanges();
        if (pending.Count == 0) return await base.SaveChangesAsync(acceptAllChangesOnSuccess, ct);

        // New rows only get their id when saved, so the audit rows go in a second save.
        // The transaction guarantees that a change is never stored without its audit row.
        await using var transaction = Database.CurrentTransaction is null
            ? await Database.BeginTransactionAsync(ct)
            : null;
        var saved = await base.SaveChangesAsync(acceptAllChangesOnSuccess, ct);
        foreach (var (audit, entry) in pending)
        {
            audit.EntityId = entry.Property("Id").CurrentValue?.ToString();
            AuditEntries.Add(audit);
        }
        await base.SaveChangesAsync(acceptAllChangesOnSuccess, ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return saved;
    }

    /// <summary>Adds an audit row for something that is not a data change (sign-in, export, ...).</summary>
    public void AddAuditEvent(string action, string entityType, string summary, string? entityId = null, AppUser? actor = null) =>
        AuditEntries.Add(new AuditEntry
        {
            At = clock.GetUtcNow().UtcDateTime,
            UserId = actor?.Id ?? currentUser.Id,
            UserName = actor?.FullName ?? currentUser.Name,
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            Summary = Truncate(summary),
        });

    private List<(AuditEntry Audit, EntityEntry Entry)> StampAndCollectChanges()
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var pending = new List<(AuditEntry, EntityEntry)>();

        foreach (var entry in ChangeTracker.Entries().ToList())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted)) continue;
            if (entry.Entity is StockMovement && entry.State != EntityState.Added)
                throw new InvalidOperationException("Stock movements are permanent. Correct a mistake with a new movement.");
            if (entry.Entity is Record record)
            {
                if (entry.State == EntityState.Added) record.CreatedAt = now;
                record.UpdatedAt = now;
            }
            if (entry.Entity is not (Record or AppUser)) continue;

            var changes = entry.State == EntityState.Added ? [] : DescribeChanges(entry);
            // An order is worth logging even when only its lines changed.
            if (entry.State == EntityState.Modified && changes.Count == 0 && entry.Entity is not (SalesOrder or PurchaseOrder)) continue;

            pending.Add((new AuditEntry
            {
                At = now,
                UserId = currentUser.Id,
                UserName = currentUser.Name,
                Action = entry.State switch { EntityState.Added => "Created", EntityState.Deleted => "Deleted", _ => "Updated" },
                EntityType = entry.Entity is AppUser ? "User" : entry.Entity.GetType().Name,
                Summary = Truncate(entry.Entity is Record r ? r.DisplayName : ((AppUser)entry.Entity).FullName),
                Changes = changes.Count == 0 ? null : JsonSerializer.Serialize(changes),
            }, entry));
        }
        return pending;
    }

    // Bookkeeping columns, and secrets that must never be copied into the log.
    private static readonly HashSet<string> NotAudited =
    [
        nameof(Record.Id), nameof(Record.CreatedAt), nameof(Record.UpdatedAt), nameof(Record.RowVersion),
        nameof(AppUser.PasswordHash), nameof(AppUser.SecurityStamp), nameof(AppUser.ConcurrencyStamp),
        nameof(AppUser.AccessFailedCount), nameof(AppUser.NormalizedEmail), nameof(AppUser.NormalizedUserName),
    ];

    /// <summary>Old and new values of an edit. For a deletion, the values that were lost.</summary>
    private static Dictionary<string, string?[]> DescribeChanges(EntityEntry entry)
    {
        var deleted = entry.State == EntityState.Deleted;
        return entry.Properties
            .Where(p => !NotAudited.Contains(p.Metadata.Name))
            .Where(p => deleted ? p.OriginalValue is not null : p.IsModified && !Equals(p.OriginalValue, p.CurrentValue))
            .ToDictionary(p => p.Metadata.Name, p => new[] { Text(p.OriginalValue), deleted ? null : Text(p.CurrentValue) });
    }

    private static string? Text(object? value) => value switch
    {
        null => null,
        DateTime d => d.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };

    private static string Truncate(string text) => text.Length <= 300 ? text : text[..300];
}
