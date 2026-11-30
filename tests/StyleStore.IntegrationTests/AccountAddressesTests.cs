using System.Net;
using System.Text.Json;

namespace StyleStore.IntegrationTests;

/// <summary>/api/v1/account/addresses: GET, POST, PUT /{id}, DELETE /{id}, one default, validation.</summary>
[Collection(PostgresCollection.Name)]
public class AccountAddressesTests(PostgresFixture db)
{
    private const string Addresses = "/api/v1/account/addresses";

    private static object Home(string name = "Asha Rao", bool? isDefault = null) => new
    {
        name,
        phone = "+91 98765-43210",
        line1 = "12, 3rd Cross,  Indiranagar",
        line2 = "Flat 4B",
        landmark = "Near the metro",
        city = "Bengaluru",
        stateCode = "ka",
        pincode = "560038",
        isDefault,
    };

    private async Task<(AuthApi Api, Browser Browser)> SignedIn()
    {
        var api = new AuthApi(db.ConnectionString);
        var browser = api.NewBrowser();
        await browser.SignInAsync(Shop.NewPhone());
        return (api, browser);
    }

    private static async Task<JsonElement> Ok(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        Assert.True(response.StatusCode == status, $"expected {(int)status}, got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await Browser.ReadAsync(response);
    }

    private static async Task<JsonElement[]> List(Browser browser) => [.. (await Ok(await browser.GetAsync(Addresses))).GetProperty("items").EnumerateArray()];

    [Fact]
    public async Task Without_a_session_addresses_are_401()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var browser = api.NewBrowser();

        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync(Addresses)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.PostAsync(Addresses, Home())).StatusCode);
    }

    [Fact]
    public async Task The_first_address_is_saved_tidied_and_made_the_default()
    {
        var (api, browser) = await SignedIn();
        await using var owned = api;

        var created = await Ok(await browser.PostAsync(Addresses, Home()), HttpStatusCode.Created);
        var list = await browser.GetAsync(Addresses);

        Assert.Equal("9876543210", created.GetProperty("phone").GetString());
        Assert.Equal("12, 3rd Cross, Indiranagar", created.GetProperty("line1").GetString());
        Assert.Equal("KA", created.GetProperty("stateCode").GetString());
        Assert.Equal("Karnataka", created.GetProperty("state").GetString());
        Assert.True(created.GetProperty("isDefault").GetBoolean());
        Assert.Equal("no-store", list.Headers.CacheControl?.ToString());
        Assert.Single((await Browser.ReadAsync(list)).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Choosing_another_default_moves_it_and_the_default_is_listed_first()
    {
        var (api, browser) = await SignedIn();
        await using var owned = api;
        var home = (await Ok(await browser.PostAsync(Addresses, Home()), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var office = (await Ok(await browser.PostAsync(Addresses, Home("Asha at work")), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.False((await List(browser)).Single(a => a.GetProperty("id").GetGuid() == office).GetProperty("isDefault").GetBoolean());

        await Ok(await browser.SendAsync(HttpMethod.Put, $"{Addresses}/{office}", Home("Asha at work", isDefault: true)));
        var list = await List(browser);

        Assert.Equal(office, list[0].GetProperty("id").GetGuid());
        Assert.Single(list, a => a.GetProperty("isDefault").GetBoolean());
        Assert.False(list.Single(a => a.GetProperty("id").GetGuid() == home).GetProperty("isDefault").GetBoolean());
    }

    [Fact]
    public async Task Deleting_the_default_makes_the_oldest_remaining_address_the_default()
    {
        var (api, browser) = await SignedIn();
        await using var owned = api;
        var first = (await Ok(await browser.PostAsync(Addresses, Home("First")), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        api.Clock.Advance(TimeSpan.FromSeconds(1));
        var second = (await Ok(await browser.PostAsync(Addresses, Home("Second")), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        api.Clock.Advance(TimeSpan.FromSeconds(1));
        await browser.PostAsync(Addresses, Home("Third"));

        Assert.Equal(HttpStatusCode.NoContent, (await browser.SendAsync(HttpMethod.Delete, $"{Addresses}/{first}")).StatusCode);
        var list = await List(browser);

        Assert.Equal(2, list.Length);
        Assert.Equal(second, list.Single(a => a.GetProperty("isDefault").GetBoolean()).GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.NotFound, (await browser.SendAsync(HttpMethod.Delete, $"{Addresses}/{first}")).StatusCode);
    }

    [Fact]
    public async Task Bad_pincodes_phones_states_and_missing_fields_are_explained()
    {
        var (api, browser) = await SignedIn();
        await using var owned = api;

        var response = await browser.PostAsync(Addresses, new { name = "A", phone = "12345", line1 = "", city = "", stateCode = "XX", pincode = "012345" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await Browser.ReadAsync(response)).GetProperty("errors");
        Assert.Equal("Enter a 6-digit pincode.", errors.GetProperty("pincode")[0].GetString());
        Assert.Equal("Enter a 10-digit mobile number.", errors.GetProperty("phone")[0].GetString());
        Assert.Equal("Choose a state.", errors.GetProperty("stateCode")[0].GetString());
        Assert.True(errors.TryGetProperty("name", out _));
        Assert.True(errors.TryGetProperty("line1", out _));
        Assert.True(errors.TryGetProperty("city", out _));
    }

    [Fact]
    public async Task One_customer_cannot_see_change_or_delete_anothers_address()
    {
        var (api, asha) = await SignedIn();
        await using var owned = api;
        var ravi = api.NewBrowser();
        api.Clock.Advance(TimeSpan.FromMinutes(1));
        await ravi.SignInAsync(Shop.NewPhone());
        var id = (await Ok(await asha.PostAsync(Addresses, Home()), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        Assert.Empty(await List(ravi));
        Assert.Equal(HttpStatusCode.NotFound, (await ravi.SendAsync(HttpMethod.Put, $"{Addresses}/{id}", Home("Ravi"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ravi.SendAsync(HttpMethod.Delete, $"{Addresses}/{id}")).StatusCode);
        Assert.Single(await List(asha));
    }
}
