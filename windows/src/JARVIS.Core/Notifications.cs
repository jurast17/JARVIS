using System.Net;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace JARVIS.Core;

public sealed record LiveNotification(
    long Id,
    string AppId,
    string AppName,
    string Title,
    string Body,
    DateTimeOffset ArrivedAtUtc,
    bool IsMessagingApp);

/// <summary>Parses Windows toast notification XML and classifies source apps with zero external dependencies.</summary>
public static class NotificationParser
{
    private static readonly Regex TextTagRx = new(@"<text[^>]*>(.*?)</text>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex SpaceRx = new(@"\s+", RegexOptions.Compiled);

    public static (string Title, string Body) ParseToastXml(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return ("", "");
        var lines = new List<string>();
        try
        {
            var doc = XDocument.Parse(xml);
            foreach (var el in doc.Descendants().Where(e => string.Equals(e.Name.LocalName, "text", StringComparison.OrdinalIgnoreCase)))
            {
                var v = Clean(el.Value);
                if (v.Length > 0) lines.Add(v);
            }
        }
        catch
        {
            foreach (Match m in TextTagRx.Matches(xml))
            {
                var v = Clean(WebUtility.HtmlDecode(m.Groups[1].Value));
                if (v.Length > 0) lines.Add(v);
            }
        }

        if (lines.Count == 0) return ("", "");
        var title = Text.Prefix(lines[0], 120);
        var body = lines.Count > 1 ? Text.Prefix(string.Join(" — ", lines.Skip(1)), 260) : "";
        return (title, body);
    }

    public static (string FriendlyName, bool IsMessaging) ClassifyApp(string? primaryId)
    {
        var id = (primaryId ?? "").Trim();
        if (id.Length == 0) return ("App", false);
        var low = id.ToLowerInvariant();

        if (low.Contains("telegram")) return ("Telegram", true);
        if (low.Contains("discord")) return ("Discord", true);
        if (low.Contains("whatsapp")) return ("WhatsApp", true);
        if (low.Contains("slack")) return ("Slack", true);
        if (low.Contains("msteams") || low.Contains("teams")) return ("Teams", true);
        if (low.Contains("viber")) return ("Viber", true);
        if (low.Contains("signal")) return ("Signal", true);
        if (low.Contains("windowscommunicationsapps") || low.Contains("outlook") || low.Contains("thunderbird") || low.Contains("gmail"))
            return ("Mail", true);
        if (low.Contains("antigravity")) return ("Antigravity", false);
        if (low.Contains("spotify")) return ("Spotify", false);
        if (low.Contains("steam")) return ("Steam", false);
        if (low.Contains("chrome") || low.Contains("msedge") || low.Contains("brave") || low.Contains("firefox") || low.Contains("opera"))
            return ("Browser", false);

        var cleaned = id;
        var bang = cleaned.IndexOf('!');
        if (bang > 0) cleaned = cleaned[..bang];
        var underscore = cleaned.IndexOf('_');
        if (underscore > 0) cleaned = cleaned[..underscore];
        if (cleaned.StartsWith("electron.app.", StringComparison.OrdinalIgnoreCase))
            cleaned = cleaned["electron.app.".Length..];
        var dot = cleaned.LastIndexOf('.');
        if (dot > 0 && dot < cleaned.Length - 1 && cleaned.Contains("microsoft.", StringComparison.OrdinalIgnoreCase))
            cleaned = cleaned[(dot + 1)..];
        cleaned = cleaned.Replace('\\', '/');
        var slash = cleaned.LastIndexOf('/');
        if (slash >= 0 && slash < cleaned.Length - 1) cleaned = cleaned[(slash + 1)..];
        if (cleaned.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) cleaned = cleaned[..^4];
        return (Text.Prefix(cleaned.Trim(), 32), false);
    }

    public static LiveNotification? FromRaw(long id, string? primaryId, string? xml, long arrivalFileTime)
    {
        var (title, body) = ParseToastXml(xml);
        if (title.Length == 0 && body.Length == 0) return null;

        var (name, isMessaging) = ClassifyApp(primaryId);
        // Browser web-push alerts for Gmail/Telegram/WhatsApp/Discord count as messaging notifications.
        if (!isMessaging && name == "Browser")
        {
            var combined = $"{title} {body}".ToLowerInvariant();
            if (combined.Contains("gmail") || combined.Contains("telegram") || combined.Contains("whatsapp") || combined.Contains("discord"))
            {
                isMessaging = true;
                if (combined.Contains("gmail")) name = "Gmail";
                else if (combined.Contains("telegram")) name = "Telegram";
                else if (combined.Contains("whatsapp")) name = "WhatsApp";
                else if (combined.Contains("discord")) name = "Discord";
            }
        }

        DateTimeOffset arrived;
        try
        {
            arrived = arrivalFileTime > 0
                ? DateTimeOffset.FromFileTime(arrivalFileTime).ToUniversalTime()
                : DateTimeOffset.UtcNow;
        }
        catch
        {
            arrived = DateTimeOffset.UtcNow;
        }

        return new LiveNotification(id, primaryId ?? "", name, title, body, arrived, isMessaging);
    }

    public static bool ShouldAnnounce(LiveNotification n, string? mode) => (mode ?? "off").ToLowerInvariant() switch
    {
        "all" => true,
        "messages" => n.IsMessagingApp,
        _ => false,
    };

    private static string Clean(string s) => SpaceRx.Replace((s ?? "").Replace('\r', ' ').Replace('\n', ' '), " ").Trim();
}
