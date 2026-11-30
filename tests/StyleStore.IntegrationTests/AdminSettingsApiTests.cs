using System.Net;
using StyleStore.Identity.Domain;

namespace StyleStore.IntegrationTests;

/// <summary>/api/v1/admin/settings: the delivery fee rule and the COD rules (GET, PUT /shipping, PUT /cod), owner only, audited.</summary>
public class AdminSettingsApiTests
{
    private const string Settings = "/api/v1/admin/settings";

    private static async Task<Browser> Admin(Shop shop, AdminRole role = AdminRole.Owner)
    {
        var admin = await AdminTestSupport.CreateAdminAsync(shop.ConnectionString, role);
        var browser = shop.Api.NewBrowser();
        await browser.SignInAdminAsync(admin, shop.Api.Clock);
        return browser;
    }

    [Fact]
    public async Task Defaults_are_shown_until_saved_and_a_saved_delivery_rule_reaches_the_bag_and_the_audit_log()
    {
        await using var shop = await Shop.CreateAsync();
        var owner = await Admin(shop);

        var defaults = await Shop.Read(await owner.GetAsync(Settings));
        Assert.Equal(99_900, defaults.GetProperty("shipping").GetProperty("freeAboveMinor").GetInt64());
        Assert.Equal(7_900, defaults.GetProperty("shipping").GetProperty("feeMinor").GetInt64());
        Assert.True(defaults.GetProperty("cod").GetProperty("enabled").GetBoolean());
        Assert.Equal(500_000, defaults.GetProperty("cod").GetProperty("maxOrderMinor").GetInt64());

        var saved = await owner.SendAsync(HttpMethod.Put, $"{Settings}/shipping", new { freeAboveMinor = 149_900, feeMinor = 9_900 });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        var shopper = shop.Api.NewBrowser();
        var variant = await shop.Variant();
        await shop.Exec("UPDATE catalog.variants SET price_minor = 120000, compare_at_minor = NULL WHERE id = @id", ("id", variant));
        var cart = await Shop.Read(await shopper.PostAsync("/api/v1/cart/items", new { variantId = variant }));
        Assert.Equal(9_900, cart.GetProperty("totals").GetProperty("shippingMinor").GetInt64());
        Assert.Equal(29_900, cart.GetProperty("freeShipping").GetProperty("remainingMinor").GetInt64());

        Assert.Equal(1L, await shop.Scalar<long>("SELECT count(*) FROM platform.audit_log WHERE action = 'settings.saved' AND entity_id = 'shipping'"));
        Assert.Equal(149_900, (await Shop.Read(await owner.GetAsync(Settings))).GetProperty("shipping").GetProperty("freeAboveMinor").GetInt64());
    }

    [Fact]
    public async Task Cod_rules_are_saved_and_audited_and_bad_values_are_refused()
    {
        await using var shop = await Shop.CreateAsync();
        var owner = await Admin(shop);

        var saved = await owner.SendAsync(HttpMethod.Put, $"{Settings}/cod", new
        {
            enabled = true,
            maxOrderMinor = 300_000,
            feeMinor = 2_900,
            maxRefusedDeliveries = 1,
            maxOrdersPerPhonePerDay = 1,
            confirmAboveMinor = 200_000,
            confirmFirstOrder = true,
        });
        var bad = await owner.SendAsync(HttpMethod.Put, $"{Settings}/cod", new
        {
            enabled = true,
            maxOrderMinor = 0,
            feeMinor = -1,
            maxRefusedDeliveries = 0,
            maxOrdersPerPhonePerDay = 99,
            confirmAboveMinor = 5,
            confirmFirstOrder = false,
        });
        var badShipping = await owner.SendAsync(HttpMethod.Put, $"{Settings}/shipping", new { freeAboveMinor = -5, feeMinor = 500_000 });

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var cod = (await Shop.Read(await owner.GetAsync(Settings))).GetProperty("cod");
        Assert.Equal(300_000, cod.GetProperty("maxOrderMinor").GetInt64());
        Assert.Equal(200_000, cod.GetProperty("confirmAboveMinor").GetInt64());
        Assert.True(cod.GetProperty("confirmFirstOrder").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var errors = (await Shop.Read(bad)).GetProperty("errors");
        foreach (var field in new[] { "maxOrderMinor", "feeMinor", "maxRefusedDeliveries", "maxOrdersPerPhonePerDay", "confirmAboveMinor" })
        {
            Assert.True(errors.TryGetProperty(field, out _), field);
        }

        Assert.Equal(HttpStatusCode.BadRequest, badShipping.StatusCode);
        Assert.Equal(1L, await shop.Scalar<long>("SELECT count(*) FROM platform.audit_log WHERE action = 'settings.saved'"));
    }

    [Fact]
    public async Task Only_the_owner_may_read_or_change_settings()
    {
        await using var shop = await Shop.CreateAsync();
        var merchandiser = await Admin(shop, AdminRole.Merchandiser);

        Assert.Equal(HttpStatusCode.Forbidden, (await merchandiser.GetAsync(Settings)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await merchandiser.SendAsync(HttpMethod.Put, $"{Settings}/shipping", new { freeAboveMinor = 0, feeMinor = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await shop.Api.NewBrowser().GetAsync(Settings)).StatusCode);
    }
}
