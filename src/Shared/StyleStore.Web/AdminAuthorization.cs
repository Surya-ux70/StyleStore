using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace StyleStore.Web;

/// <summary>Permission names (build plan, admin API reference). The Identity module decides which roles hold which.</summary>
public static class Permissions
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
    public const string JobsManage = "jobs.manage";

    /// <summary>Any signed-in admin (the dashboard).</summary>
    public const string AnyAdmin = "admin";

    public static readonly IReadOnlyList<string> All =
    [
        CatalogWrite, MediaWrite, InventoryWrite, ContentWrite, CommerceWrite, SettingsWrite, OrdersRead, OrdersWrite, OrderNotes,
        ReturnsCreate, ReturnsWrite, CustomersRead, CustomersCredit, ReportsRead, AuditRead, AdminsManage, JobsManage,
    ];
}

/// <summary>The permission an admin endpoint needs. A test checks that every /api/v1/admin endpoint carries one.</summary>
public sealed record RequiredPermission(string Name);

/// <summary>Asks the admin's role for a permission (handled by the Identity module).</summary>
public sealed record PermissionRequirement(string Permission) : IAuthorizationRequirement;

public static class AdminAuthorization
{
    /// <summary>The admin session scheme (ss_admin cookie).</summary>
    public const string Scheme = "AdminSession";

    /// <summary>
    /// Every /api/v1/admin endpoint declares what it needs: <c>.RequirePermission(Permissions.CatalogWrite)</c>. No admin
    /// session gives 401; a session whose role lacks the permission gives 403. Writes must record an audit row (<see cref="AuditGuard"/>).
    /// </summary>
    public static TBuilder RequirePermission<TBuilder>(this TBuilder builder, string permission) where TBuilder : IEndpointConventionBuilder =>
        builder
            .RequireAuthorization(policy => policy
                .AddAuthenticationSchemes(Scheme)
                .RequireAuthenticatedUser()
                .AddRequirements(new PermissionRequirement(permission)))
            .WithMetadata(new RequiredPermission(permission))
            .AddEndpointFilter(AuditGuard.InvokeAsync);
}
