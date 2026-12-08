using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace AuctionApi.Infrastructure;

public static class StartupChecks
{
    /// <summary>
    /// Fails fast when a required secret is missing or too weak.
    /// Secrets are never stored in appsettings.json; they come from user-secrets or environment variables.
    /// </summary>
    public static void RequireSecret(IConfiguration cfg, string key, int minLength)
    {
        var value = cfg[key];
        if (string.IsNullOrWhiteSpace(value) || value.Length < minLength)
        {
            throw new InvalidOperationException(
                $"Required secret '{key}' is missing or shorter than {minLength} characters. " +
                "Run scripts/setup-secrets.ps1 (Windows) or scripts/setup-secrets.sh (Linux/macOS), " +
                "or set it with an environment variable (e.g. Jwt__Key).");
        }
    }
}

public static class DatabaseConfig
{
    public static string BuildConnectionString(IConfiguration cfg, IHostEnvironment env)
    {
        var raw = cfg.GetConnectionString("Default") ?? "Data Source=App_Data/auction.db";
        var builder = new SqliteConnectionStringBuilder(raw);

        if (!Path.IsPathRooted(builder.DataSource))
        {
            builder.DataSource = Path.Combine(env.ContentRootPath, builder.DataSource);
        }

        var directory = Path.GetDirectoryName(builder.DataSource);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        return builder.ToString();
    }
}

public static class LogSanitizer
{
    private static readonly Regex ControlChars = new(@"[\x00-\x1F\x7F]", RegexOptions.Compiled);

    /// <summary>Removes control characters (CR/LF etc.) from user input before it is logged (log forging).</summary>
    public static string Clean(string? value, int maxLength = 64)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var cleaned = ControlChars.Replace(value, "");
        return cleaned.Length <= maxLength ? cleaned : cleaned[..maxLength];
    }
}
