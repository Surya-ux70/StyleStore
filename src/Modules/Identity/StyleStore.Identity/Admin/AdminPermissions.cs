using StyleStore.Identity.Domain;

namespace StyleStore.Identity.Admin;

/// <summary>
/// What each admin role may do (M2 plan roles table; permission names from the plan's admin API reference). Every
/// /api/v1/admin endpoint declares one of these. Owner-only areas (admin users, settings, store credit, audit log,
/// reports) have their own permission that only the owner holds.
/// </summary>
public static class AdminPermissions
{
    public const string CatalogWrite = "catalog.write";
    public const string MediaWrite = "media.write";
    public const string InventoryWrite = "inventory.write";
    public const string ContentWrite = "content.write";
    public const string CommerceWrite = "commerce.write";
    public const string SettingsWrite = "settings.write";
    public const string OrdersRead = "orders.read";
    public const string OrdersWrite = "orders.write";
    public const string OrderNotes = "orders.notes";
    public const string ReturnsCreate = "returns.create";
    public const string ReturnsWrite = "returns.write";
    public const string CustomersRead = "customers.read";
    public const string CustomersCredit = "customers.credit";
    public const string ReportsRead = "reports.read";
    public const string AuditRead = "audit.read";
    public const string AdminsManage = "admins.manage";

    public static readonly IReadOnlyList<string> All =
    [
        CatalogWrite, MediaWrite, InventoryWrite, ContentWrite, CommerceWrite, SettingsWrite, OrdersRead, OrdersWrite, OrderNotes,
        ReturnsCreate, ReturnsWrite, CustomersRead, CustomersCredit, ReportsRead, AuditRead, AdminsManage,
    ];

    private static readonly Dictionary<AdminRole, IReadOnlySet<string>> ByRole = new()
    {
        // Everything, including admin users, settings and refunds above the limit.
        [AdminRole.Owner] = All.ToHashSet(),

        // Products, variants, photos, stock, categories, collections, homepage, looks, articles.
        [AdminRole.Merchandiser] = new HashSet<string> { CatalogWrite, MediaWrite, InventoryWrite, ContentWrite },

        // Orders, shipping, returns inspection, stock adjustments.
        [AdminRole.Fulfilment] = new HashSet<string> { OrdersRead, OrdersWrite, OrderNotes, ReturnsCreate, ReturnsWrite, InventoryWrite },

        // View orders and customers, create return requests, add order notes.
        [AdminRole.Support] = new HashSet<string> { OrdersRead, OrderNotes, ReturnsCreate, CustomersRead },
    };

    public static IReadOnlySet<string> For(AdminRole role) => ByRole[role];

    public static bool Has(AdminRole role, string permission) => ByRole[role].Contains(permission);
}
