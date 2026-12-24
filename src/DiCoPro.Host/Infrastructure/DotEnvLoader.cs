namespace DiCoPro.Host.Infrastructure;

/// <summary>
/// Loads key=value pairs from a local .env file (AppContext.BaseDirectory or current working directory)
/// into process environment variables without overwriting variables already provided by the OS or host.
/// Required so native Windows Service installations booting with C:\DiCoProMPC\.env start reliably.
/// </summary>
public static class DotEnvLoader
{
    public static string? LoadIfPresent(string? explicitPath = null)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            candidates.Add(explicitPath);
        }

        candidates.Add(Path.Combine(AppContext.BaseDirectory, ".env"));
        candidates.Add(Path.Combine(Directory.GetCurrentDirectory(), ".env"));

        var filePath = candidates.FirstOrDefault(File.Exists);
        if (filePath is null)
        {
            return null;
        }

        foreach (var rawLine in File.ReadAllLines(filePath))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#'))
            {
                continue;
            }

            if (line.StartsWith("export ", StringComparison.Ordinal))
            {
                line = line["export ".Length..].Trim();
            }

            var eq = line.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            if (value.Length >= 2 &&
                ((value.StartsWith('"') && value.EndsWith('"')) || (value.StartsWith('\'') && value.EndsWith('\''))))
            {
                value = value[1..^1];
            }

            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key)))
            {
                Environment.SetEnvironmentVariable(key, value);
            }
        }

        return filePath;
    }
}
