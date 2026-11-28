using StyleStore.Identity.Domain;
using StyleStore.Web;

namespace StyleStore.Identity.Admin;

/// <summary>
/// What each admin role may do (M2 plan roles table). The permission names live in <see cref="Permissions"/> (shared, so
/// every module's admin endpoints can declare them); this is the one place that maps roles to them.
/// </summary>
public static class AdminPermissions
{
    public const string CatalogWrite = Permissions.CatalogWrite;
    public const string MediaWrite = Permissions.MediaWrite;
    public const string InventoryWrite = Permissions.InventoryWrite;
    public const string ContentWrite = Permissions.ContentWrite;
    public const string CommerceWrite = Permissions.CommerceWrite;
    public const string SettingsWrite = Permissions.SettingsWrite;
    public const string OrdersRead = Permissions.OrdersRead;
    public const string OrdersWrite = Permissions.OrdersWrite;
    public const string OrderNotes = Permissions.OrderNotes;
    public const string ReturnsCreate = Permissions.ReturnsCreate;
    public const string ReturnsWrite = Permissions.ReturnsWrite;
    public const string CustomersRead = Permissions.CustomersRead;
    public const string CustomersCredit = Permissions.CustomersCredit;
    public const string ReportsRead = Permissions.ReportsRead;
    public const string AuditRead = Permissions.AuditRead;
    public const string AdminsManage = Permissions.AdminsManage;

    public static readonly IReadOnlyList<string> All = Permissions.All;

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

    /// <summary>True when the role holds the permission. <see cref="Permissions.AnyAdmin"/> is held by every role.</summary>
    public static bool Has(AdminRole role, string permission) => permission == Permissions.AnyAdmin || ByRole[role].Contains(permission);
}
