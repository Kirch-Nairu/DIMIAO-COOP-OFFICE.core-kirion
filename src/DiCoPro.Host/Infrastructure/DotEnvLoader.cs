namespace DiCoPro.Host.Infrastructure;

/// <summary>
/// Loads key=value pairs from a local .env file (explicit path, DICOPRO_ENV_FILE,
/// %ProgramData%\DiCoProMPC\.env, AppContext.BaseDirectory\.env, or current working directory)
/// into process environment variables without overwriting variables already provided by the OS or host.
/// Required so native Windows Service installations running from C:\Program Files\DiCoProMPC with
/// mutable config in C:\ProgramData\DiCoProMPC\.env start reliably.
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

        var envOverride = Environment.GetEnvironmentVariable("DICOPRO_ENV_FILE");
        if (!string.IsNullOrWhiteSpace(envOverride))
        {
            candidates.Add(envOverride.Trim());
        }

        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (!string.IsNullOrWhiteSpace(programData))
        {
            candidates.Add(Path.Combine(programData, "DiCoProMPC", ".env"));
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
