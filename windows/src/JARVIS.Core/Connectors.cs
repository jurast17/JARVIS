using System.Text.Json;
using System.Text.RegularExpressions;

namespace JARVIS.Core;

public enum ConnectorStatus { Connected, Disabled, Available }

public sealed record ConnectorInfo(
    string Id,
    string Name,
    string Category,
    string Description,
    ConnectorStatus Status,
    string Source,
    int ToolCount,
    string InstallCommand,
    IReadOnlyList<string> Keywords);

/// <summary>
/// Discovers MCP servers and plugins already configured in the user's Antigravity (~/.gemini) setup,
/// recommends missing connectors when relevant, and classifies read-only vs mutating MCP actions for Safety.
/// </summary>
public static class ConnectorCatalog
{
    private static readonly Regex WriteRx = new(
        @"(?i)\b(send|reply|forward|post|publish|tweet|delete|remove|trash|erase|archive|create|add|insert|update|edit|modify|rename|move|upload|share|invite|approve|ban|kick|block|mute|schedule|cancel|pay|transfer|buy|order|refund|deploy|merge|commit|push|close|revoke|clear)\b",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private sealed record CatalogEntry(
        string Id,
        string Name,
        string Category,
        string Description,
        string InstallCommand,
        string[] Keywords,
        string[] Aliases);

    private static readonly CatalogEntry[] BuiltIn =
    {
        new("gmail", "Gmail", "Messaging", "Read, search, summarize, and send Gmail messages.", "plugin install gmail", new[] { "gmail", "email", "inbox", "mail", "пошта", "лист" }, new[] { "gmail" }),
        new("gcalendar", "Google Calendar", "Productivity", "Check upcoming events, free slots, and schedule meetings.", "plugin install gcalendar", new[] { "calendar", "meeting", "event", "календар", "зустріч" }, new[] { "gcalendar" }),
        new("gdrive", "Google Drive", "Files", "Search, list, and read files from Google Drive.", "plugin install gdrive", new[] { "drive", "gdrive", "google drive", "диск" }, new[] { "gdrive" }),
        new("gdocs", "Google Docs", "Productivity", "Read and draft Google Docs documents.", "plugin install gdocs", new[] { "google doc", "gdocs", "document" }, new[] { "gdocs" }),
        new("gsheets", "Google Sheets", "Productivity", "Read and update spreadsheets in Google Sheets.", "plugin install gsheets", new[] { "spreadsheet", "sheet", "gsheets", "таблиц" }, new[] { "gsheets" }),
        new("telegram", "Telegram", "Messaging", "Read unread chats, search messages, and reply on Telegram.", "mcp add telegram npx.cmd -y @overpod/mcp-telegram", new[] { "telegram", "tg", "телеграм" }, new[] { "telegram" }),
        new("notion", "Notion", "Productivity", "Search workspace pages, databases, and notes in Notion.", "plugin install notion", new[] { "notion", "wiki", "ноушн" }, new[] { "notion" }),
        new("youtube", "YouTube", "Media", "Search videos, read transcripts, and inspect channels.", "mcp add youtube npx.cmd -y zubeid-youtube-mcp-server", new[] { "youtube", "transcript", "ютуб", "відео" }, new[] { "youtube" }),
        new("canva", "Canva", "Creative", "Create, edit, search, and export Canva designs.", "plugin install canva", new[] { "canva", "poster", "design", "канва" }, new[] { "canva", "canva_canva" }),
        new("capcut", "CapCut", "Creative", "Edit CapCut timeline drafts, tracks, text, and audio.", "plugin install capcut", new[] { "capcut", "timeline", "капкат" }, new[] { "capcut" }),
        new("tavily", "Tavily Web", "Web", "Fast AI web search and clean webpage extraction.", "plugin install tavily", new[] { "tavily", "deep search" }, new[] { "tavily", "tavily_tavily" }),
        new("playwright", "Playwright", "Web", "Automated headless browser interaction and scraping.", "mcp add playwright npx.cmd -y @playwright/mcp@latest", new[] { "playwright", "scrape" }, new[] { "playwright" }),
        new("github", "GitHub", "Developer", "Inspect repos, issues, pull requests, and CI runs.", "plugin install github", new[] { "github", "pull request", "pr ", "issue", "repo", "гітхаб" }, new[] { "github" }),
        new("linear", "Linear", "Developer", "Track issues, sprints, and project status in Linear.", "plugin install linear", new[] { "linear", "sprint", "ticket" }, new[] { "linear" }),
        new("slack", "Slack", "Messaging", "Read channels, summarize threads, and post messages.", "plugin install slack", new[] { "slack", "слак" }, new[] { "slack" }),
        new("obsidian", "Obsidian", "Productivity", "Search and update local Obsidian markdown vaults.", "plugin install obsidian", new[] { "obsidian", "vault", "обсідіан" }, new[] { "obsidian" }),
        new("figma", "Figma", "Creative", "Inspect Figma frames, components, and design tokens.", "plugin install figma", new[] { "figma", "фігма" }, new[] { "figma", "figma_figma" }),
        new("stripe", "Stripe", "Business", "Inspect payments, invoices, and subscriptions.", "plugin install stripe", new[] { "stripe", "invoice", "payment" }, new[] { "stripe", "stripe_stripe" }),
        new("supabase", "Supabase", "Developer", "Query Postgres tables and inspect Supabase projects.", "plugin install supabase", new[] { "supabase", "postgres" }, new[] { "supabase", "supabase_mcp" }),
        new("vercel", "Vercel", "Developer", "Check deployments, logs, and environment settings.", "plugin install vercel", new[] { "vercel", "deployment" }, new[] { "vercel", "vercel-plugin" }),
        new("cloudflare", "Cloudflare", "Developer", "Manage Workers, DNS, and Cloudflare settings.", "plugin install cloudflare", new[] { "cloudflare", "workers", "dns" }, new[] { "cloudflare" }),
    };

    public static bool IsWriteAction(string? task) =>
        !string.IsNullOrWhiteSpace(task) && WriteRx.IsMatch(task);

    public static IReadOnlyList<ConnectorInfo> Discover(string? userHome = null)
    {
        var home = string.IsNullOrWhiteSpace(userHome)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : userHome;

        var mcpServers = ReadMcpServers(Path.Combine(home, ".gemini", "config", "mcp_config.json"));
        var disabledPlugins = ReadDisabledPlugins(Path.Combine(home, ".gemini", "config", "config.json"));
        var pluginDirs = ReadPluginDirs(Path.Combine(home, ".gemini", "config", "plugins"));
        var toolCounts = CountMcpTools(Path.Combine(home, ".gemini", "antigravity", "mcp"));

        var results = new List<ConnectorInfo>();
        var claimedMcpKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in BuiltIn)
        {
            var matchedMcp = mcpServers.Keys.FirstOrDefault(k =>
                entry.Aliases.Any(a => k.Equals(a, StringComparison.OrdinalIgnoreCase))
                || k.Equals(entry.Id, StringComparison.OrdinalIgnoreCase));
            var matchedPlugin = pluginDirs.FirstOrDefault(p =>
                entry.Aliases.Any(a => p.Equals(a, StringComparison.OrdinalIgnoreCase))
                || p.Equals(entry.Id, StringComparison.OrdinalIgnoreCase));

            var toolCount = SumTools(toolCounts, entry.Id, entry.Aliases);

            if (matchedMcp is not null)
            {
                claimedMcpKeys.Add(matchedMcp);
                var disabled = mcpServers[matchedMcp];
                results.Add(new ConnectorInfo(
                    entry.Id, entry.Name, entry.Category, entry.Description,
                    disabled ? ConnectorStatus.Disabled : ConnectorStatus.Connected,
                    "mcp", toolCount, entry.InstallCommand, entry.Keywords));
            }
            else if (matchedPlugin is not null)
            {
                var disabled = disabledPlugins.Contains(matchedPlugin);
                results.Add(new ConnectorInfo(
                    entry.Id, entry.Name, entry.Category, entry.Description,
                    disabled ? ConnectorStatus.Disabled : ConnectorStatus.Connected,
                    "plugin", toolCount, entry.InstallCommand, entry.Keywords));
            }
            else
            {
                results.Add(new ConnectorInfo(
                    entry.Id, entry.Name, entry.Category, entry.Description,
                    ConnectorStatus.Available, "catalog", 0, entry.InstallCommand, entry.Keywords));
            }
        }

        // Surface custom MCP servers configured by the user even if not in the built-in catalog.
        foreach (var (key, disabled) in mcpServers)
        {
            if (claimedMcpKeys.Contains(key)) continue;
            var tools = SumTools(toolCounts, key, new[] { key });
            results.Add(new ConnectorInfo(
                key, key, "Custom MCP", $"User-configured MCP server ({key}).",
                disabled ? ConnectorStatus.Disabled : ConnectorStatus.Connected,
                "mcp", tools, "", new[] { key.ToLowerInvariant() }));
        }

        return results
            .OrderBy(c => c.Status)
            .ThenBy(c => c.Category, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static string? PromptSummary(IReadOnlyList<ConnectorInfo> connectors, int max = 16)
    {
        var list = connectors
            .Where(c => c.Status == ConnectorStatus.Connected)
            .Select(c => c.Id)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(max)
            .ToList();
        return list.Count == 0 ? null : string.Join(", ", list);
    }

    public static ConnectorInfo? SuggestForRequest(string? request, IReadOnlyList<ConnectorInfo> connectors)
    {
        if (string.IsNullOrWhiteSpace(request)) return null;
        var low = request.ToLowerInvariant();
        foreach (var c in connectors)
        {
            if (c.Status == ConnectorStatus.Connected) continue;
            if (c.Keywords.Any(k => !string.IsNullOrWhiteSpace(k) && low.Contains(k, StringComparison.OrdinalIgnoreCase)))
                return c;
        }
        return null;
    }

    private static Dictionary<string, bool> ReadMcpServers(string path)
    {
        var map = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(path)) return map;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("mcpServers", out var servers) || servers.ValueKind != JsonValueKind.Object)
                return map;
            foreach (var prop in servers.EnumerateObject())
            {
                var disabled = false;
                if (prop.Value.ValueKind == JsonValueKind.Object
                    && prop.Value.TryGetProperty("disabled", out var dEl)
                    && dEl.ValueKind == JsonValueKind.True)
                    disabled = true;
                map[prop.Name] = disabled;
            }
        }
        catch { }
        return map;
    }

    private static HashSet<string> ReadDisabledPlugins(string path)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(path)) return set;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.TryGetProperty("plugins", out var plugins) && plugins.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in plugins.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.Object
                        && prop.Value.TryGetProperty("enabled", out var en)
                        && en.ValueKind == JsonValueKind.False)
                        set.Add(prop.Name);
                }
            }
        }
        catch { }
        return set;
    }

    private static List<string> ReadPluginDirs(string pluginsRoot)
    {
        try
        {
            if (!Directory.Exists(pluginsRoot)) return new List<string>();
            return Directory.EnumerateDirectories(pluginsRoot)
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Cast<string>()
                .ToList();
        }
        catch
        {
            return new List<string>();
        }
    }

    private static Dictionary<string, int> CountMcpTools(string mcpRoot)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!Directory.Exists(mcpRoot)) return map;
            foreach (var dir in Directory.EnumerateDirectories(mcpRoot))
            {
                var name = Path.GetFileName(dir);
                if (string.IsNullOrWhiteSpace(name)) continue;
                try
                {
                    var count = Directory.EnumerateFiles(dir, "*.json").Count();
                    map[name] = count;
                }
                catch { }
            }
        }
        catch { }
        return map;
    }

    private static int SumTools(Dictionary<string, int> counts, string id, IReadOnlyList<string> aliases)
    {
        int total = 0;
        foreach (var (dir, count) in counts)
        {
            if (dir.Equals(id, StringComparison.OrdinalIgnoreCase)
                || dir.StartsWith(id + "_", StringComparison.OrdinalIgnoreCase)
                || aliases.Any(a => dir.Equals(a, StringComparison.OrdinalIgnoreCase) || dir.StartsWith(a + "_", StringComparison.OrdinalIgnoreCase)))
                total += count;
        }
        return total;
    }
}
