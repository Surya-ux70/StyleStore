using System.Net;
using System.Text.Json;

namespace StyleStore.IntegrationTests;

/// <summary>/api/v1/cart: GET, POST /items, PATCH and DELETE /items/{lineId}, the ss_cart cookie and the merge at sign-in.</summary>
public class CartApiTests
{
    private static Task<JsonElement> Read(HttpResponseMessage response) => Shop.Read(response);

    private static JsonElement[] Lines(JsonElement cart) => [.. cart.GetProperty("lines").EnumerateArray()];

    [Fact]
    public async Task A_new_guest_gets_an_empty_bag_without_a_cookie_and_nothing_is_cached()
    {
        await using var shop = await Shop.CreateAsync();
        var browser = shop.Api.NewBrowser();

        var response = await browser.GetAsync("/api/v1/cart");
        var cart = await Read(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Empty(Lines(cart));
        Assert.Equal(0, cart.GetProperty("itemCount").GetInt32());
        Assert.False(cart.GetProperty("canCheckout").GetBoolean());
        Assert.Null(Browser.SetCookie(response, "ss_cart"));
        Assert.Equal(0L, await shop.Scalar<long>("SELECT count(*) FROM cart.carts"));
    }

    [Fact]
    public async Task Adding_creates_a_guest_bag_with_an_HttpOnly_cookie_and_prices_from_the_catalog()
    {
        await using var shop = await Shop.CreateAsync();
        var browser = shop.Api.NewBrowser();
        var variant = await shop.Variant();
        await shop.Exec("UPDATE catalog.variants SET price_minor = 99900, compare_at_minor = 149900 WHERE id = @id", ("id", variant));

        var response = await browser.PostAsync("/api/v1/cart/items", new { variantId = variant, quantity = 2, priceMinor = 1 });
        var cart = await Read(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookie = Browser.SetCookie(response, "ss_cart");
        Assert.NotNull(cookie);
        Assert.True(cookie.HttpOnly);
        Assert.Equal("lax", cookie.SameSite.ToString().ToLowerInvariant());
        var line = Assert.Single(Lines(cart));
        Assert.Equal(variant, line.GetProperty("variantId").GetGuid());
        Assert.Equal(2, line.GetProperty("quantity").GetInt32());
        Assert.Equal(99900, line.GetProperty("unitPriceMinor").GetInt64());
        Assert.Equal(199800, line.GetProperty("lineTotalMinor").GetInt64());
        Assert.False(string.IsNullOrEmpty(line.GetProperty("title").GetString()));
        Assert.False(string.IsNullOrEmpty(line.GetProperty("size").GetString()));
        Assert.NotEmpty(line.GetProperty("sizes").EnumerateArray());
        var totals = cart.GetProperty("totals");
        Assert.Equal(299800, totals.GetProperty("mrpMinor").GetInt64());
        Assert.Equal(100000, totals.GetProperty("saleDiscountMinor").GetInt64());
        Assert.Equal(199800, totals.GetProperty("subtotalMinor").GetInt64());
        Assert.Equal(2, cart.GetProperty("itemCount").GetInt32());
        Assert.True(cart.GetProperty("canCheckout").GetBoolean());

        // The same browser sees the same bag; adding again adds to the line.
        var again = await Read(await browser.PostAsync("/api/v1/cart/items", new { variantId = variant }));
        Assert.Equal(3, Assert.Single(Lines(again)).GetProperty("quantity").GetInt32());
        Assert.Equal(1L, await shop.Scalar<long>("SELECT count(*) FROM cart.carts"));
    }

    [Fact]
    public async Task Quantities_are_limited_to_ten_and_to_the_stock_left()
    {
        await using var shop = await Shop.CreateAsync();
        var browser = shop.Api.NewBrowser();
        var variant = await shop.Variant(stock: 3);

        var tooMany = await browser.PostAsync("/api/v1/cart/items", new { variantId = variant, quantity = 11 });
        var zero = await browser.PostAsync("/api/v1/cart/items", new { variantId = variant, quantity = 0 });
        var overStock = await browser.PostAsync("/api/v1/cart/items", new { variantId = variant, quantity = 4 });
        await browser.PostAsync("/api/v1/cart/items", new { variantId = variant, quantity = 2 });
        var lastTwo = await browser.PostAsync("/api/v1/cart/items", new { variantId = variant, quantity = 2 });

        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, zero.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, overStock.StatusCode);
        var problem = await Read(overStock);
        Assert.Equal("OUT_OF_STOCK", problem.GetProperty("code").GetString());
        Assert.Equal(3, problem.GetProperty("available").GetInt32());
        Assert.Equal("Only 3 left in this size", problem.GetProperty("title").GetString());
        Assert.Equal(1, (await Read(lastTwo)).GetProperty("available").GetInt32());
    }

    [Fact]
    public async Task Unknown_or_unpublished_variants_and_a_missing_id_are_validation_problems()
    {
        await using var shop = await Shop.CreateAsync();
        var browser = shop.Api.NewBrowser();
        var draft = await shop.Variant();
        await shop.Exec("UPDATE catalog.products SET status = 'draft' WHERE id = (SELECT product_id FROM catalog.variants WHERE id = @id)", ("id", draft));

        var unknown = await browser.PostAsync("/api/v1/cart/items", new { variantId = Guid.NewGuid() });
        var unpublished = await browser.PostAsync("/api/v1/cart/items", new { variantId = draft });
        var missing = await browser.PostAsync("/api/v1/cart/items", new { quantity = 1 });

        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unpublished.StatusCode);
        Assert.Equal("Choose a size.", (await Read(missing)).GetProperty("errors").GetProperty("variantId")[0].GetString());
    }

    [Fact]
    public async Task A_line_can_change_quantity_and_size_and_changing_to_a_size_already_in_the_bag_merges_them()
    {
        await using var shop = await Shop.CreateAsync();
        var browser = shop.Api.NewBrowser();
        var medium = await shop.Variant();
        var other = await shop.OtherSize(medium);
        var first = Lines(await Read(await browser.PostAsync("/api/v1/cart/items", new { variantId = medium })))[0].GetProperty("lineId").GetGuid();

        var more = await Read(await browser.PatchAsync($"/api/v1/cart/items/{first}", new { quantity = 3 }));
        Assert.Equal(3, Lines(more)[0].GetProperty("quantity").GetInt32());

        var resized = await Read(await browser.PatchAsync($"/api/v1/cart/items/{first}", new { variantId = other }));
        var line = Assert.Single(Lines(resized));
        Assert.Equal(other, line.GetProperty("variantId").GetGuid());
        Assert.Equal(3, line.GetProperty("quantity").GetInt32());

        // Add the first size again, then change it to the size already there: one line with both quantities.
        var second = Lines(await Read(await browser.PostAsync("/api/v1/cart/items", new { variantId = medium })))
            .Single(l => l.GetProperty("variantId").GetGuid() == medium).GetProperty("lineId").GetGuid();
        var merged = await Read(await browser.PatchAsync($"/api/v1/cart/items/{second}", new { variantId = other }));
        Assert.Equal(4, Assert.Single(Lines(merged)).GetProperty("quantity").GetInt32());
    }

    [Fact]
    public async Task Changing_to_another_colour_or_beyond_stock_is_refused_but_lowering_is_always_allowed()
    {
        await using var shop = await Shop.CreateAsync();
        var browser = shop.Api.NewBrowser();
        var variant = await shop.Variant(stock: 4);
        var otherColour = await shop.Scalar<Guid>(
            "SELECT o.id FROM catalog.variants v JOIN catalog.variants o ON o.colour_id <> v.colour_id WHERE v.id = @id LIMIT 1", ("id", variant));
        var line = Lines(await Read(await browser.PostAsync("/api/v1/cart/items", new { variantId = variant, quantity = 4 })))[0].GetProperty("lineId").GetGuid();
        await shop.SetStock(variant, 1);

        var colour = await browser.PatchAsync($"/api/v1/cart/items/{line}", new { variantId = otherColour });
        var up = await browser.PatchAsync($"/api/v1/cart/items/{line}", new { quantity = 5 });
        var down = await browser.PatchAsync($"/api/v1/cart/items/{line}", new { quantity = 2 });
        var nothing = await browser.PatchAsync($"/api/v1/cart/items/{line}", new { });

        Assert.Equal(HttpStatusCode.BadRequest, colour.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, up.StatusCode);
        Assert.Equal(HttpStatusCode.OK, down.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, nothing.StatusCode);
        var shown = Lines(await Read(down))[0];
        Assert.Equal("only_left", shown.GetProperty("problem").GetString());
        Assert.Equal(1, shown.GetProperty("left").GetInt32());
    }

    [Fact]
    public async Task Removing_a_line_empties_the_bag_and_removing_it_again_is_404()
    {
        await using var shop = await Shop.CreateAsync();
        var browser = shop.Api.NewBrowser();
        var line = Lines(await Read(await browser.PostAsync("/api/v1/cart/items", new { variantId = await shop.Variant() })))[0].GetProperty("lineId").GetGuid();

        var removed = await browser.SendAsync(HttpMethod.Delete, $"/api/v1/cart/items/{line}");
        var again = await browser.SendAsync(HttpMethod.Delete, $"/api/v1/cart/items/{line}");

        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Empty(Lines(await Read(removed)));
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }

    [Fact]
    public async Task One_shoppers_lines_cannot_be_seen_or_changed_by_another()
    {
        await using var shop = await Shop.CreateAsync();
        var asha = shop.Api.NewBrowser();
        var ravi = shop.Api.NewBrowser();
        var line = Lines(await Read(await asha.PostAsync("/api/v1/cart/items", new { variantId = await shop.Variant() })))[0].GetProperty("lineId").GetGuid();

        Assert.Empty(Lines(await Read(await ravi.GetAsync("/api/v1/cart"))));
        Assert.Equal(HttpStatusCode.NotFound, (await ravi.PatchAsync($"/api/v1/cart/items/{line}", new { quantity = 2 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ravi.SendAsync(HttpMethod.Delete, $"/api/v1/cart/items/{line}")).StatusCode);

        // A made-up cookie opens nothing.
        ravi.Cookies["ss_cart"] = Guid.NewGuid().ToString();
        Assert.Empty(Lines(await Read(await ravi.GetAsync("/api/v1/cart"))));
    }

    [Fact]
    public async Task The_bag_shows_todays_price_and_a_sold_out_line_is_left_out_of_the_totals_and_blocks_checkout()
    {
        await using var shop = await Shop.CreateAsync();
        var browser = shop.Api.NewBrowser();
        var kept = await shop.Variant(0);
        var gone = await shop.Variant(1);
        await browser.PostAsync("/api/v1/cart/items", new { variantId = kept });
        await browser.PostAsync("/api/v1/cart/items", new { variantId = gone });
        await shop.Exec("UPDATE catalog.variants SET price_minor = 123400, compare_at_minor = NULL WHERE id = @id", ("id", kept));
        await shop.SetStock(gone, 0);

        var cart = await Read(await browser.GetAsync("/api/v1/cart"));

        var lines = Lines(cart);
        Assert.Equal(123400, lines.Single(l => l.GetProperty("variantId").GetGuid() == kept).GetProperty("unitPriceMinor").GetInt64());
        var soldOut = lines.Single(l => l.GetProperty("variantId").GetGuid() == gone);
        Assert.Equal("sold_out", soldOut.GetProperty("problem").GetString());
        Assert.Equal(0, soldOut.GetProperty("lineTotalMinor").GetInt64());
        Assert.Equal(123400, cart.GetProperty("totals").GetProperty("subtotalMinor").GetInt64());
        Assert.False(cart.GetProperty("canCheckout").GetBoolean());
    }

    [Fact]
    public async Task Signing_in_merges_the_guest_bag_into_the_customers_bag_and_signing_out_hides_it()
    {
        await using var shop = await Shop.CreateAsync();
        var a = await shop.Variant(0);
        var b = await shop.Variant(1);

        // The customer already has a bag from another device.
        var phone = Shop.NewPhone();
        var laptop = shop.Api.NewBrowser();
        await laptop.SignInAsync(phone);
        await laptop.PostAsync("/api/v1/cart/items", new { variantId = a, quantity = 2 });

        var mobile = shop.Api.NewBrowser();
        await mobile.PostAsync("/api/v1/cart/items", new { variantId = a, quantity = 1 });
        await mobile.PostAsync("/api/v1/cart/items", new { variantId = b, quantity = 1 });
        shop.Api.Clock.Advance(TimeSpan.FromMinutes(1)); // past the 30-second wait before the same phone gets another code
        await mobile.SignInAsync(phone);

        var merged = Lines(await Read(await mobile.GetAsync("/api/v1/cart")));
        Assert.Equal(3, merged.Single(l => l.GetProperty("variantId").GetGuid() == a).GetProperty("quantity").GetInt32());
        Assert.Equal(1, merged.Single(l => l.GetProperty("variantId").GetGuid() == b).GetProperty("quantity").GetInt32());
        Assert.Equal(2, Lines(await Read(await laptop.GetAsync("/api/v1/cart"))).Length);
        Assert.Equal(1L, await shop.Scalar<long>("SELECT count(*) FROM cart.carts"));

        await mobile.PostAsync("/api/v1/auth/logout");
        Assert.Empty(Lines(await Read(await mobile.GetAsync("/api/v1/cart"))));
    }

    [Fact]
    public async Task A_guest_bag_is_claimed_at_sign_in_when_the_customer_has_none()
    {
        await using var shop = await Shop.CreateAsync();
        var browser = shop.Api.NewBrowser();
        var variant = await shop.Variant();
        await browser.PostAsync("/api/v1/cart/items", new { variantId = variant });
        var guestCart = Guid.Parse(browser.Cookies["ss_cart"]);

        var customer = await browser.SignInAsync(Shop.NewPhone());

        Assert.Single(Lines(await Read(await browser.GetAsync("/api/v1/cart"))));
        Assert.Equal(customer.GetProperty("id").GetGuid(), await shop.Scalar<Guid>("SELECT customer_id FROM cart.carts WHERE id = @id", ("id", guestCart)));
    }

    [Fact]
    public async Task Bag_changes_need_the_csrf_token()
    {
        await using var shop = await Shop.CreateAsync();
        var browser = shop.Api.NewBrowser();

        var response = await browser.PostAsync("/api/v1/cart/items", new { variantId = await shop.Variant() }, csrf: false);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0L, await shop.Scalar<long>("SELECT count(*) FROM cart.cart_lines"));
    }
}
