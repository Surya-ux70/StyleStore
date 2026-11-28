namespace StyleStore.SharedKernel;

/// <summary>
/// Minimal .env reader for local development, so <c>dotnet run</c> sees the same variables
/// Docker Compose gives the containers. Real environment variables always win.
/// </summary>
public static class DotEnv
{
    /// <summary>Parses KEY=VALUE lines. Skips blanks and # comments; strips matching surrounding quotes.</summary>
    public static IEnumerable<KeyValuePair<string, string>> Parse(IEnumerable<string> lines)
    {
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            var eq = line.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            if (value.Length >= 2 && (value[0] == '"' || value[0] == '\'') && value[^1] == value[0])
            {
                value = value[1..^1];
            }

            yield return new(key, value);
        }
    }

    /// <summary>Finds the nearest .env at or above <paramref name="startDirectory"/> and loads it. Returns its path, or null.</summary>
    public static string? LoadNearest(string startDirectory)
    {
        for (var dir = new DirectoryInfo(startDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, ".env");
            if (File.Exists(path))
            {
                foreach (var (key, value) in Parse(File.ReadLines(path)))
                {
                    if (Environment.GetEnvironmentVariable(key) is null)
                    {
                        Environment.SetEnvironmentVariable(key, value);
                    }
                }

                return path;
            }
        }

        return null;
    }
}
