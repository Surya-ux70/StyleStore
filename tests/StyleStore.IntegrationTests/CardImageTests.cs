using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using StyleStore.Catalog.Infrastructure;
using StyleStore.Identity.Domain;

namespace StyleStore.IntegrationTests;

/// <summary>Listing cards: the first colour's first photo, and its second photo for hover, in the admin's order.</summary>
[Collection(PostgresCollection.Name)]
public class CardImageTests(PostgresFixture db)
{
    [Fact]
    public async Task A_card_shows_the_first_colours_first_photo_and_its_second_for_hover()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var admin = await AdminTestSupport.CreateAdminAsync(db.ConnectionString, AdminRole.Merchandiser);
        var browser = api.NewBrowser();
        await browser.SignInAdminAsync(admin, api.Clock);
        var token = $"h{Guid.NewGuid():N}"[..10];
        var product = await Browser.ReadAsync(await browser.PostAsync("/api/v1/admin/products", new { title = $"Hover {token}", productType = "shirt", attributes = new { fit = "Regular", material = "Cotton" } }));
        var id = product.GetProperty("id").GetGuid();
        await browser.PostAsync($"/api/v1/admin/products/{id}/colours", new { name = "Navy", swatchHex = "#1F2A44" });
        var colours = (await Browser.ReadAsync(await browser.PostAsync($"/api/v1/admin/products/{id}/colours", new { name = "White", swatchHex = "#FFFFFF" }))).GetProperty("colours")
            .EnumerateArray().ToDictionary(c => c.GetProperty("name").GetString()!, c => c.GetProperty("id").GetGuid());
        var saved = await browser.SendAsync(HttpMethod.Put, $"/api/v1/admin/products/{id}/variants",
            new { variants = colours.Values.Select(c => new { colourId = c, size = "M", priceMinor = 99900L, onHand = 4 }).ToArray() });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        // White's photo is a packshot at position 0, but Navy is the first colour; within Navy the admin's order wins.
        async Task Photo(string colour, string name, int sortOrder, string kind = "model", string status = "ready") =>
            await TestDb.ExecAsync(db.ConnectionString,
                "INSERT INTO catalog.media (id, product_id, colour_id, kind, original_key, status, sort_order, alt, variant_keys) VALUES (gen_random_uuid(), @p, @c, @kind, @name, @status, @sort, @name, jsonb_build_object('card', jsonb_build_object('webp', @name || '.webp')))",
                ("p", id), ("c", colours[colour]), ("kind", kind), ("name", $"{token}-{name}"), ("status", status), ("sort", sortOrder));
        await Photo("White", "white-0", 0, "packshot");
        await Photo("Navy", "navy-2", 2, "packshot");
        await Photo("Navy", "navy-0", 0);
        await Photo("Navy", "navy-1", 1, "detail");
        await Photo("Navy", "navy-processing", -1, status: "processing");
        await TestDb.ExecAsync(db.ConnectionString, "UPDATE catalog.products SET status = 'active', published_at = now() WHERE id = @p", ("p", id));
        await using (var scope = api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<FacetProjector>().RebuildAsync(id);
        }

        var page = await Browser.ReadAsync(await api.NewBrowserClient().GetAsync($"/api/v1/catalog/products?q={token}"));
        var card = page.GetProperty("items").EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == id);
        Assert.Equal($"{token}-navy-0", card.GetProperty("image").GetProperty("alt").GetString());
        Assert.Equal($"{token}-navy-1", card.GetProperty("hoverImage").GetProperty("alt").GetString());
        Assert.Equal($"{token}-navy-1.webp", card.GetProperty("hoverImage").GetProperty("variants").GetProperty("card").GetProperty("webp").GetString());

        // With one photo there is nothing to swap to on hover.
        await TestDb.ExecAsync(db.ConnectionString, "DELETE FROM catalog.media WHERE product_id = @p AND alt <> @keep", ("p", id), ("keep", $"{token}-white-0"));
        var single = (await Browser.ReadAsync(await api.NewBrowserClient().GetAsync($"/api/v1/catalog/products?q={token}"))).GetProperty("items")
            .EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == id);
        Assert.Equal($"{token}-white-0", single.GetProperty("image").GetProperty("alt").GetString());
        Assert.Equal(JsonValueKind.Null, single.GetProperty("hoverImage").ValueKind);
    }
}
