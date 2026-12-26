using System.Text.Json;
using System.Text.Json.Serialization;

namespace JARVIS.Core;

public enum ModelKind { Claude, ChatGpt, Local, Api, Antigravity }

/// <summary>Saves the kind as "claude", "chatgpt", "local", "api" or "antigravity".</summary>
public sealed class ModelKindConverter : JsonConverter<ModelKind>
{
    public override ModelKind Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.GetString() switch
    {
        "claude" => ModelKind.Claude,
        "chatgpt" => ModelKind.ChatGpt,
        "local" => ModelKind.Local,
        "api" => ModelKind.Api,
        "antigravity" => ModelKind.Antigravity,
        _ => throw new JsonException("Unknown model kind."),
    };

    public override void Write(Utf8JsonWriter writer, ModelKind value, JsonSerializerOptions options) => writer.WriteStringValue(value switch
    {
        ModelKind.Claude => "claude",
        ModelKind.ChatGpt => "chatgpt",
        ModelKind.Local => "local",
        ModelKind.Antigravity => "antigravity",
        _ => "api",
    });
}

/// <summary>
/// Where the app layer keeps API keys, one per server. Core never touches credential storage.
/// On Windows the app implements this over Credential Manager or DPAPI.
/// </summary>
public interface ISecretStore
{
    string? Get(string server);
    void Set(string server, string secret);
    void Delete(string server);
}

/// <summary>Which AI plans the requests that simple commands cannot handle.</summary>
public sealed record ModelChoice
{
    [JsonPropertyName("kind"), JsonConverter(typeof(ModelKindConverter))] public ModelKind Kind { get; set; }
    [JsonPropertyName("address")] public string Address { get; set; } = "";
    [JsonPropertyName("model")] public string Model { get; set; } = "";
    /// <summary>Takes over for hard requests. Empty means the same model.</summary>
    [JsonPropertyName("strong")] public string Strong { get; set; } = "";

    public ModelChoice() { }

    public ModelChoice(ModelKind kind, string address = "", string model = "", string strong = "")
    {
        Kind = kind; Address = address; Model = model; Strong = strong;
    }

    /// <summary>Plans started while the owner is still talking. Each one costs usage, or slows a local model down.</summary>
    [JsonIgnore]
    public int EarlyPlans => Kind switch { ModelKind.Claude or ModelKind.Antigravity => 3, ModelKind.ChatGpt or ModelKind.Api => 1, _ => 0 };

    public static readonly IReadOnlyList<(string Name, ModelKind Kind, string Address)> Presets = new[]
    {
        ("Ollama", ModelKind.Local, "http://localhost:11434/v1"), ("LM Studio", ModelKind.Local, "http://localhost:1234/v1"),
        ("OpenAI", ModelKind.Api, "https://api.openai.com/v1"), ("OpenRouter", ModelKind.Api, "https://openrouter.ai/api/v1"),
        ("Gemini", ModelKind.Api, "https://generativelanguage.googleapis.com/v1beta/openai"),
    };

    /// <summary>
    /// The server to call. "Local" must be this PC, and any other server must be encrypted,
    /// because the names on screen go there.
    /// </summary>
    public Uri Server()
    {
        if (!Uri.TryCreate(Address.Trim(), UriKind.Absolute, out var url) || url.Host.Length == 0 || url.UserInfo.Length > 0
            || url.Query.Length > 0 || url.Fragment.Length > 0)
            throw new BrainError("That server address is not valid.");
        var host = url.Host.ToLowerInvariant();
        var scheme = url.Scheme.ToLowerInvariant();
        var here = host is "localhost" or "127.0.0.1" or "::1" or "[::1]";
        if (Kind == ModelKind.Local && !here) throw new BrainError("A local model must run on this PC, at localhost.");
        if (!(scheme == "https" || (scheme == "http" && here))) throw new BrainError("The server address must start with https.");
        return url;
    }

    /// <summary>Keys are saved per server, so a key never goes to another one.</summary>
    [JsonIgnore]
    public string? KeyName
    {
        get
        {
            try { var u = Server(); return u.Host.ToLowerInvariant() + (u.IsDefaultPort ? "" : ":" + u.Port); }
            catch (BrainError) { return null; }
        }
    }

    public static string ProviderLabel(ModelKind kind) => kind switch
    {
        ModelKind.Antigravity => "Antigravity (Gemini Cloud)",
        ModelKind.Claude => "Claude Code",
        ModelKind.ChatGpt => "GPT Codex",
        ModelKind.Local => "Local Server",
        _ => "API Server",
    };

    /// <summary>Three places: two quick ones and a strong one. Quick ones may be the same object when it can answer twice at once.</summary>
    public (IBrain Fast, IBrain Spare, IBrain Strong) Brains(string folder, IReadOnlyList<string> apps, string? key)
    {
        switch (Kind)
        {
            case ModelKind.Claude:
            {
                var fastModel = string.IsNullOrWhiteSpace(Model) ? "claude-sonnet-5-5" : Model.Trim();
                var strongModel = string.IsNullOrWhiteSpace(Strong) ? "claude-opus-5-5" : Strong.Trim();
                return (new ClaudeSession(fastModel, true, folder, apps),
                        new ClaudeSession(fastModel, true, folder, apps),
                        new ClaudeSession(strongModel, false, folder, apps));
            }
            case ModelKind.Antigravity:
            {
                // Reuse one warm fast session for Fast/Spare and keep Strong lazy until needed,
                // because each agy process spawn unpacks heavily (~1 GB).
                var fastModel = string.IsNullOrWhiteSpace(Model) ? AntigravitySession.DefaultFastModel : Model.Trim();
                var strongModel = string.IsNullOrWhiteSpace(Strong) ? AntigravitySession.DefaultStrongModel : Strong.Trim();
                var quick = new AntigravitySession(fastModel, true, folder, apps);
                return (quick, quick, new AntigravitySession(strongModel, false, folder, apps));
            }
            case ModelKind.ChatGpt:
            {
                var fastModel = string.IsNullOrWhiteSpace(Model) ? CodexSession.DefaultFastModel : Model.Trim();
                var strongModel = string.IsNullOrWhiteSpace(Strong) ? CodexSession.DefaultStrongModel : Strong.Trim();
                var quick = new CodexSession(fastModel, folder, apps);
                return (quick, quick, new CodexSession(strongModel, folder, apps));
            }
            default:
            {
                var url = Server();
                if (string.IsNullOrWhiteSpace(Model)) throw new BrainError("Choose a model first.");
                var local = Kind == ModelKind.Local;
                var quick = new ServerSession(url, Model, key, local, apps);
                return (quick, quick, new ServerSession(url, Strong.Length == 0 ? Model : Strong, key, local, apps));
            }
        }
    }
}

/// <summary>Turns pieces of a reply into whole lines and leaves out think blocks, whose words could look like steps.</summary>
internal sealed class Reply
{
    private string text = "";
    private bool thinking;

    public List<string> Add(string more)
    {
        text += more;
        var output = new List<string>();
        int cut;
        while ((cut = text.IndexOf('\n')) >= 0)
        {
            if (Keep(text[..cut]) is { } line) output.Add(line);
            text = text[(cut + 1)..];
        }
        return output;
    }

    public List<string> End()
    {
        var left = text; text = "";
        return left.Length == 0 ? new() : Keep(left) is { } l ? new() { l } : new();
    }

    private string? Keep(string line)
    {
        var rest = line; var said = ""; var hid = false;
        while (true)
        {
            if (thinking)
            {
                hid = true;
                var end = rest.IndexOf("</think>", StringComparison.Ordinal);
                if (end < 0) break;
                thinking = false; rest = rest[(end + 8)..];
            }
            else if (rest.IndexOf("<think>", StringComparison.Ordinal) is var start and >= 0)
            {
                said += rest[..start]; thinking = true; rest = rest[(start + 7)..];
            }
            else if (rest.IndexOf("</think>", StringComparison.Ordinal) is var close and >= 0)
            {
                // Some models leave out the opening mark.
                hid = true; said = ""; rest = rest[(close + 8)..];
            }
            else { said += rest; break; }
        }
        return hid && Text.TrimSpaces(said).Length == 0 ? null : said;
    }
}
