using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace StyleStore.Migrations.Migrations
{
    /// <inheritdoc />
    public partial class StaticPagesAndTextBlock : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                schema: "content",
                table: "pages",
                columns: new[] { "key", "blocks", "draft_blocks", "next_change_at", "published_at", "title", "updated_at" },
                values: new object[,]
                {
                    { "about", "[]", "[{\"id\":\"0193b5a0-0000-7000-8000-000000000001\",\"type\":\"text\",\"data\":{\"title\":null,\"markdown\":\"## About us\\n\\n[Who you are, why you started the store and what makes your clothes different. Two or three short paragraphs work best.]\"},\"startsAt\":null,\"endsAt\":null}]", null, null, "About us", new DateTimeOffset(new DateTime(2026, 11, 29, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)) },
                    { "contact", "[]", "[{\"id\":\"0193b5a0-0000-7000-8000-000000000002\",\"type\":\"text\",\"data\":{\"title\":null,\"markdown\":\"## Contact us\\n\\n- **Email:** [support@yourstore.com]\\n- **WhatsApp:** [\\u002B91 98765 43210]\\n- **Hours:** [Monday to Saturday, 10 am to 7 pm]\\n\\n**Grievance officer:** [Name], [email], [postal address]. We acknowledge complaints within 48 hours and resolve them within one month.\"},\"startsAt\":null,\"endsAt\":null}]", null, null, "Contact us", new DateTimeOffset(new DateTime(2026, 11, 29, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)) },
                    { "privacy-policy", "[]", "[{\"id\":\"0193b5a0-0000-7000-8000-000000000005\",\"type\":\"text\",\"data\":{\"title\":null,\"markdown\":\"## Privacy policy\\n\\n[What you collect (mobile number, name, email, addresses, orders), why, who you share it with (payment, shipping and messaging partners), how long you keep it, and how customers can see, correct or delete their data. Have this reviewed for the Digital Personal Data Protection Act, 2023.]\"},\"startsAt\":null,\"endsAt\":null}]", null, null, "Privacy policy", new DateTimeOffset(new DateTime(2026, 11, 29, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)) },
                    { "returns-policy", "[]", "[{\"id\":\"0193b5a0-0000-7000-8000-000000000004\",\"type\":\"text\",\"data\":{\"title\":null,\"markdown\":\"## Returns and exchanges\\n\\n- Return or exchange unworn items with tags within [7] days of delivery, from your account.\\n- We pick the parcel up from your address. [Who pays for return shipping.]\\n- Refunds go back to the original payment method, or to store credit if you prefer, within [5\\u20137] days of the item passing inspection.\\n- [Items that cannot be returned, for example innerwear.]\"},\"startsAt\":null,\"endsAt\":null}]", null, null, "Returns and exchanges", new DateTimeOffset(new DateTime(2026, 11, 29, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)) },
                    { "shipping-policy", "[]", "[{\"id\":\"0193b5a0-0000-7000-8000-000000000003\",\"type\":\"text\",\"data\":{\"title\":null,\"markdown\":\"## Shipping policy\\n\\n- We deliver across India. Check delivery dates for your pincode on any product page.\\n- Orders are packed within [1\\u20132] working days and usually arrive in [3\\u20137] days.\\n- Shipping is free above [\\u20B9999]; below that it costs [\\u20B979].\\n- Cash on delivery is available on orders up to [\\u20B95,000] where the courier offers it.\"},\"startsAt\":null,\"endsAt\":null}]", null, null, "Shipping policy", new DateTimeOffset(new DateTime(2026, 11, 29, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)) },
                    { "terms", "[]", "[{\"id\":\"0193b5a0-0000-7000-8000-000000000006\",\"type\":\"text\",\"data\":{\"title\":null,\"markdown\":\"## Terms of use\\n\\n[The legal name and address of the business, GSTIN, pricing and payment terms, order cancellation, liability and governing law. Have these reviewed by your lawyer.]\"},\"startsAt\":null,\"endsAt\":null}]", null, null, "Terms of use", new DateTimeOffset(new DateTime(2026, 11, 29, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)) }
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                schema: "content",
                table: "pages",
                keyColumn: "key",
                keyValue: "about");

            migrationBuilder.DeleteData(
                schema: "content",
                table: "pages",
                keyColumn: "key",
                keyValue: "contact");

            migrationBuilder.DeleteData(
                schema: "content",
                table: "pages",
                keyColumn: "key",
                keyValue: "privacy-policy");

            migrationBuilder.DeleteData(
                schema: "content",
                table: "pages",
                keyColumn: "key",
                keyValue: "returns-policy");

            migrationBuilder.DeleteData(
                schema: "content",
                table: "pages",
                keyColumn: "key",
                keyValue: "shipping-policy");

            migrationBuilder.DeleteData(
                schema: "content",
                table: "pages",
                keyColumn: "key",
                keyValue: "terms");
        }
    }
}
