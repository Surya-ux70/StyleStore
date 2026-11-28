using StyleStore.SharedKernel;
using Xunit;

namespace StyleStore.UnitTests;

public class DotEnvTests
{
    [Fact]
    public void Parse_reads_pairs_and_skips_blanks_comments_and_junk()
    {
        var pairs = DotEnv.Parse([
            "# a comment",
            "",
            "   ",
            "A=1",
            "  B = two words  ",
            "no-equals-sign",
            "=novalue",
        ]).ToList();

        Assert.Equal([new("A", "1"), new("B", "two words")], pairs);
    }

    [Fact]
    public void Parse_keeps_everything_after_the_first_equals_sign()
    {
        // Npgsql connection strings contain many '=' and ';'.
        var pair = DotEnv.Parse(["ConnectionStrings__Default=Host=localhost;Port=5432;Password=a=b"]).Single();

        Assert.Equal("ConnectionStrings__Default", pair.Key);
        Assert.Equal("Host=localhost;Port=5432;Password=a=b", pair.Value);
    }

    [Theory]
    [InlineData("K=\"quoted value\"", "quoted value")]
    [InlineData("K='single'", "single")]
    [InlineData("K=\"unbalanced", "\"unbalanced")]
    [InlineData("K=", "")]
    public void Parse_strips_matching_quotes_only(string line, string expected)
    {
        Assert.Equal(expected, DotEnv.Parse([line]).Single().Value);
    }

    [Fact]
    public void LoadNearest_finds_a_parent_env_file_and_never_overrides_real_variables()
    {
        var root = Directory.CreateTempSubdirectory("dotenv-test-").FullName;
        var keep = "STYLESTORE_TEST_KEEP_" + Guid.NewGuid().ToString("N");
        var add = "STYLESTORE_TEST_ADD_" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(Path.Combine(root, ".env"), $"{keep}=from-file\n{add}=from-file\n");
            var child = Directory.CreateDirectory(Path.Combine(root, "a", "b")).FullName;
            Environment.SetEnvironmentVariable(keep, "from-environment");

            var loaded = DotEnv.LoadNearest(child);

            Assert.Equal(Path.Combine(root, ".env"), loaded);
            Assert.Equal("from-environment", Environment.GetEnvironmentVariable(keep));
            Assert.Equal("from-file", Environment.GetEnvironmentVariable(add));
        }
        finally
        {
            Environment.SetEnvironmentVariable(keep, null);
            Environment.SetEnvironmentVariable(add, null);
            Directory.Delete(root, recursive: true);
        }
    }
}
