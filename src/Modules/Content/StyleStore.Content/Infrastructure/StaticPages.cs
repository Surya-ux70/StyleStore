using System.Text.Json;
using StyleStore.Content.Domain;

namespace StyleStore.Content.Infrastructure;

/// <summary>
/// The footer's about, contact and policy pages (build plan M4), created as unpublished drafts with one text block each so
/// the owner only has to fill in the [bracketed] parts and publish. They live at /pages/{key} in the store.
/// </summary>
public static class StaticPages
{
    private static readonly DateTimeOffset Created = new(2026, 11, 29, 0, 0, 0, TimeSpan.Zero);

    public static readonly (string Key, string Title, Guid BlockId, string Markdown)[] All =
    [
        ("about", "About us", new Guid("0193b5a0-0000-7000-8000-000000000001"),
            """
            ## About us

            [Who you are, why you started the store and what makes your clothes different. Two or three short paragraphs work best.]
            """),
        ("contact", "Contact us", new Guid("0193b5a0-0000-7000-8000-000000000002"),
            """
            ## Contact us

            - **Email:** [support@yourstore.com]
            - **WhatsApp:** [+91 98765 43210]
            - **Hours:** [Monday to Saturday, 10 am to 7 pm]

            **Grievance officer:** [Name], [email], [postal address]. We acknowledge complaints within 48 hours and resolve them within one month.
            """),
        ("shipping-policy", "Shipping policy", new Guid("0193b5a0-0000-7000-8000-000000000003"),
            """
            ## Shipping policy

            - We deliver across India. Check delivery dates for your pincode on any product page.
            - Orders are packed within [1–2] working days and usually arrive in [3–7] days.
            - Shipping is free above [₹999]; below that it costs [₹79].
            - Cash on delivery is available on orders up to [₹5,000] where the courier offers it.
            """),
        ("returns-policy", "Returns and exchanges", new Guid("0193b5a0-0000-7000-8000-000000000004"),
            """
            ## Returns and exchanges

            - Return or exchange unworn items with tags within [7] days of delivery, from your account.
            - We pick the parcel up from your address. [Who pays for return shipping.]
            - Refunds go back to the original payment method, or to store credit if you prefer, within [5–7] days of the item passing inspection.
            - [Items that cannot be returned, for example innerwear.]
            """),
        ("privacy-policy", "Privacy policy", new Guid("0193b5a0-0000-7000-8000-000000000005"),
            """
            ## Privacy policy

            [What you collect (mobile number, name, email, addresses, orders), why, who you share it with (payment, shipping and messaging partners), how long you keep it, and how customers can see, correct or delete their data. Have this reviewed for the Digital Personal Data Protection Act, 2023.]
            """),
        ("terms", "Terms of use", new Guid("0193b5a0-0000-7000-8000-000000000006"),
            """
            ## Terms of use

            [The legal name and address of the business, GSTIN, pricing and payment terms, order cancellation, liability and governing law. Have these reviewed by your lawyer.]
            """),
    ];

    public static IEnumerable<Page> Seed() => All.Select(p => new Page
    {
        Key = p.Key,
        Title = p.Title,
        BlocksJson = "[]",
        DraftBlocksJson = JsonSerializer.Serialize(new[]
        {
            new { id = p.BlockId, type = "text", data = new { title = (string?)null, markdown = p.Markdown.ReplaceLineEndings("\n") }, startsAt = (DateTimeOffset?)null, endsAt = (DateTimeOffset?)null },
        }),
        UpdatedAt = Created,
    });
}
