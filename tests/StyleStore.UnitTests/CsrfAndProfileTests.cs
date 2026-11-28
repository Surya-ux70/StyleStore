using System.Text.Json;
using Microsoft.Extensions.Options;
using StyleStore.Identity.Auth;
using StyleStore.Identity.Customers;

namespace StyleStore.UnitTests;

public class CsrfServiceTests
{
    private static CsrfService Service(string key = "csrf-test-key-0123456789-abcdefghijklmnopqrstuvwxyz") =>
        new(Options.Create(new AuthOptions { OtpHmacKey = key }));

    [Fact]
    public void A_new_token_is_valid_and_every_token_is_different()
    {
        var csrf = Service();

        var a = csrf.NewToken();
        var b = csrf.NewToken();

        Assert.True(csrf.IsValid(a));
        Assert.True(csrf.IsValid(b));
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void A_token_from_another_server_key_is_not_valid()
    {
        var token = Service("one-key-one-key-one-key-one-key-one-key").NewToken();

        Assert.False(Service("two-key-two-key-two-key-two-key-two-key").IsValid(token));
    }

    [Fact]
    public void Changing_any_part_of_a_token_makes_it_invalid()
    {
        var csrf = Service();
        var token = csrf.NewToken();
        var dot = token.IndexOf('.');

        string Flip(string s, int i) => s[..i] + (s[i] == 'A' ? 'B' : 'A') + s[(i + 1)..];

        Assert.False(csrf.IsValid(Flip(token, 0)));
        Assert.False(csrf.IsValid(Flip(token, dot + 1)));
        Assert.False(csrf.IsValid(token + "x"));
        Assert.False(csrf.IsValid(token[..^1]));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("a.b")]
    [InlineData("a.b.c")]
    [InlineData(".")]
    [InlineData("!!!.???")]
    public void Malformed_tokens_are_invalid_and_never_throw(string? token)
    {
        Assert.False(Service().IsValid(token));
    }

    [Fact]
    public void An_oversized_token_is_invalid()
    {
        Assert.False(Service().IsValid(new string('a', 5000)));
    }

    [Fact]
    public void The_header_and_cookie_must_be_the_same_genuine_token()
    {
        var csrf = Service();
        var token = csrf.NewToken();
        var other = csrf.NewToken();

        Assert.True(csrf.Matches(token, token));
        Assert.False(csrf.Matches(token, other)); // both genuine, but not the same
        Assert.False(csrf.Matches(token, null));
        Assert.False(csrf.Matches(null, token));
        Assert.False(csrf.Matches("", ""));
        Assert.False(csrf.Matches("forged.forged", "forged.forged")); // same, but not ours
    }
}

public class ProfileUpdateTests
{
    private static ProfileChanges? Parse(string json, out Dictionary<string, string[]> errors) =>
        ProfileUpdate.Parse(JsonDocument.Parse(json).RootElement, out errors);

    [Fact]
    public void An_empty_object_changes_nothing()
    {
        var changes = Parse("{}", out var errors);

        Assert.Empty(errors);
        Assert.False(changes!.NameSet || changes.EmailSet || changes.SizesSet);
    }

    [Fact]
    public void Fields_that_are_present_are_changed_and_absent_ones_are_left_alone()
    {
        var changes = Parse("""{"name":"  Asha Rao ","email":" Asha@Example.COM "}""", out var errors);

        Assert.Empty(errors);
        Assert.True(changes!.NameSet);
        Assert.Equal("Asha Rao", changes.Name);
        Assert.True(changes.EmailSet);
        Assert.Equal("asha@example.com", changes.Email);
        Assert.False(changes.SizesSet);
    }

    [Fact]
    public void Null_and_blank_clear_a_field()
    {
        var changes = Parse("""{"name":null,"email":"  ","savedSizes":null}""", out var errors);

        Assert.Empty(errors);
        Assert.True(changes!.NameSet && changes.EmailSet && changes.SizesSet);
        Assert.Null(changes.Name);
        Assert.Null(changes.Email);
        Assert.Empty(changes.SavedSizes);
    }

    [Fact]
    public void Field_names_are_not_case_sensitive()
    {
        var changes = Parse("""{"NAME":"A","SavedSizes":{"shirt":"M"}}""", out var errors);

        Assert.Empty(errors);
        Assert.Equal("A", changes!.Name);
        Assert.Equal("M", changes.SavedSizes["shirt"]);
    }

    [Theory]
    [InlineData("""{"phone":"+919876543210"}""", "phone")]
    [InlineData("""{"id":"x"}""", "id")]
    [InlineData("""{"nmae":"typo"}""", "nmae")]
    [InlineData("""{"name":5}""", "name")]
    [InlineData("""{"email":5}""", "email")]
    [InlineData("""{"savedSizes":"M"}""", "savedSizes")]
    [InlineData("""{"savedSizes":[]}""", "savedSizes")]
    public void Unknown_fields_and_wrong_types_are_refused(string json, string field)
    {
        var changes = Parse(json, out var errors);

        Assert.Null(changes);
        Assert.Contains(field, errors.Keys);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("\"text\"")]
    [InlineData("5")]
    [InlineData("null")]
    public void The_body_must_be_an_object(string json)
    {
        Assert.Null(Parse(json, out var errors));
        Assert.Contains("body", errors.Keys);
    }

    [Theory]
    [InlineData("not-an-email")]
    [InlineData("a@b")]
    [InlineData("a b@example.com")]
    [InlineData("@example.com")]
    [InlineData("a@@example.com")]
    [InlineData("Ashá@example.com")]
    [InlineData("a@example.com, b@example.com")]
    public void Bad_emails_are_refused(string email)
    {
        Assert.Null(Parse(JsonSerializer.Serialize(new { email }), out var errors));
        Assert.Contains("email", errors.Keys);
    }

    [Fact]
    public void An_email_over_254_characters_is_refused()
    {
        var email = new string('a', 250) + "@example.com";

        Assert.Null(Parse(JsonSerializer.Serialize(new { email }), out var errors));
        Assert.Contains("email", errors.Keys);
    }

    [Fact]
    public void Names_are_limited_and_cannot_hide_control_characters()
    {
        Assert.Null(Parse(JsonSerializer.Serialize(new { name = new string('x', 101) }), out var tooLong));
        Assert.Contains("name", tooLong.Keys);
        Assert.Null(Parse(JsonSerializer.Serialize(new { name = "Asha\u0000Rao" }), out var control));
        Assert.Contains("name", control.Keys);
        Assert.NotNull(Parse(JsonSerializer.Serialize(new { name = new string('x', 100) }), out _));
        Assert.Equal("आशा राव", Parse(JsonSerializer.Serialize(new { name = "आशा राव" }), out _)!.Name); // non-Latin names are fine
    }

    [Theory]
    [InlineData("""{"savedSizes":{"shirt":"M","jeans":"32","shoes":"UK 9"}}""", true)]
    [InlineData("""{"savedSizes":{"Shirt":"M"}}""", false)] // keys are lower case
    [InlineData("""{"savedSizes":{"1shirt":"M"}}""", false)]
    [InlineData("""{"savedSizes":{"shirt":""}}""", false)]
    [InlineData("""{"savedSizes":{"shirt":"MMMMMMMMMMM"}}""", false)]
    [InlineData("""{"savedSizes":{"shirt":"M<script>"}}""", false)]
    [InlineData("""{"savedSizes":{"shirt":5}}""", false)]
    [InlineData("""{"savedSizes":{"shirt":null}}""", false)]
    public void Saved_sizes_are_checked_key_by_key(string json, bool valid)
    {
        var changes = Parse(json, out var errors);

        Assert.Equal(valid, changes is not null);
        Assert.Equal(valid, errors.Count == 0);
    }

    [Fact]
    public void At_most_ten_saved_sizes()
    {
        var ten = string.Join(",", Enumerable.Range(0, 10).Select(i => $"\"s{i}\":\"M\""));
        var eleven = string.Join(",", Enumerable.Range(0, 11).Select(i => $"\"s{i}\":\"M\""));

        Assert.NotNull(Parse("{\"savedSizes\":{" + ten + "}}", out _));
        Assert.Null(Parse("{\"savedSizes\":{" + eleven + "}}", out var errors));
        Assert.Contains("savedSizes", errors.Keys);
    }
}
