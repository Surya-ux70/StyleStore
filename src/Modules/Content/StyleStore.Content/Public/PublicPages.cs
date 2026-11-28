using Microsoft.EntityFrameworkCore;
using StyleStore.Content.Admin;
using StyleStore.Content.Domain;
using StyleStore.Persistence;
using StyleStore.SharedKernel;

namespace StyleStore.Content.Public;

/// <summary>Response of GET /content/pages/{key} (LLD: {blocks:[{type, data}]}), plus the page's id-free title.</summary>
public sealed record PageResult(string Key, string Title, IReadOnlyList<PublicBlock> Blocks);

/// <summary>Published pages as the store reads them: only blocks scheduled to show now, references resolved.</summary>
public sealed class PublicPages(CommerceDbContext db, PageBlocks blocks, IClock clock)
{
    public async Task<PageResult?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        if (key == Page.Navigation)
        {
            return null;
        }

        var page = await db.Set<Page>().AsNoTracking().Where(p => p.Key == key && p.PublishedAt != null)
            .Select(p => new { p.Key, p.Title, p.BlocksJson }).FirstOrDefaultAsync(cancellationToken);
        return page is null ? null : new PageResult(page.Key, page.Title, await blocks.ResolveAsync(PageBlocks.Parse(page.BlocksJson), clock.UtcNow, cancellationToken));
    }
}
