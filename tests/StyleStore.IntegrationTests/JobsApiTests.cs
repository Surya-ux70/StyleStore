using System.Net;
using StyleStore.Identity.Domain;

namespace StyleStore.IntegrationTests;

/// <summary>The owner's view of background jobs: list the failed ones and give them another go.</summary>
[Collection(PostgresCollection.Name)]
public class JobsApiTests(PostgresFixture db)
{
    private async Task<Guid> FailedJobAsync()
    {
        var id = Guid.NewGuid();
        await TestDb.ExecAsync(db.ConnectionString,
            "INSERT INTO platform.jobs (id, type, payload, status, attempts, max_attempts, last_error) VALUES (@id, 'ProcessImage', '{\"mediaId\":\"x\"}', 'failed', 3, 3, 'not an image')",
            ("id", id));
        return id;
    }

    [Fact]
    public async Task The_owner_sees_failed_jobs_and_can_retry_one_which_is_audited()
    {
        await using var api = new AuthApi(db.ConnectionString);
        var owner = await AdminTestSupport.CreateAdminAsync(db.ConnectionString);
        var browser = api.NewBrowser();
        await browser.SignInAdminAsync(owner, api.Clock);
        var id = await FailedJobAsync();

        var list = await Browser.ReadAsync(await browser.GetAsync("/api/v1/admin/jobs?status=failed&type=ProcessImage&limit=200"));
        var item = list.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == id);
        Assert.Equal("not an image", item.GetProperty("lastError").GetString());
        Assert.Equal("x", item.GetProperty("payload").GetProperty("mediaId").GetString());

        var retry = await browser.PostAsync($"/api/v1/admin/jobs/{id}/retry");

        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(("queued", 0), (await TestDb.QueryAsync(db.ConnectionString, "SELECT status, attempts FROM platform.jobs WHERE id = @id",
            r => (r.GetString(0), r.GetInt32(1)), ("id", id))).Single());
        Assert.Equal(1, await TestDb.ScalarAsync<long>(db.ConnectionString, "SELECT count(*) FROM platform.audit_log WHERE action = 'job.retried' AND entity_id = @id", ("id", id.ToString())));
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsync($"/api/v1/admin/jobs/{id}/retry")).StatusCode); // no longer failed
        Assert.Equal(HttpStatusCode.NotFound, (await browser.PostAsync($"/api/v1/admin/jobs/{Guid.NewGuid()}/retry")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.GetAsync("/api/v1/admin/jobs?status=exploded")).StatusCode);
    }

    [Theory]
    [InlineData(AdminRole.Merchandiser)]
    [InlineData(AdminRole.Fulfilment)]
    [InlineData(AdminRole.Support)]
    public async Task Other_roles_cannot_see_or_retry_jobs(AdminRole role)
    {
        await using var api = new AuthApi(db.ConnectionString);
        var admin = await AdminTestSupport.CreateAdminAsync(db.ConnectionString, role);
        var browser = api.NewBrowser();
        await browser.SignInAdminAsync(admin, api.Clock);
        var id = await FailedJobAsync();

        Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync("/api/v1/admin/jobs")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.PostAsync($"/api/v1/admin/jobs/{id}/retry")).StatusCode);
    }
}
