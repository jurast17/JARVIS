using System.Text;

namespace JARVIS.Core;

/// <summary>
/// Fast, allocation-light post-STT vocabulary and wake-word normalizer for bilingual (EN + UA) voice commands.
/// Fixes common Parakeet/Whisper mishears for wake words in wake position, exact multi-word app splits,
/// and installed app names following command verbs without mangling ordinary dictation.
/// </summary>
public static class VocabNormalizer
{
    private readonly record struct Token(int Start, int Length);
    private readonly record struct Replacement(int Start, int Length, string Text);
    private readonly record struct VocabEntry(string Original, string Key, string PhoneticKey);

    private static readonly HashSet<string> WakeGreetings = new(StringComparer.OrdinalIgnoreCase)
    {
        "hey", "hi", "okay", "ok", "yo",
        "ей", "привіт", "окей", "ок", "слухай"
    };

    private static readonly Dictionary<string, string> WakeVariants = new(StringComparer.OrdinalIgnoreCase)
    {
        ["jarvis"] = "Jarvis",
        ["jarves"] = "Jarvis",
        ["jarvas"] = "Jarvis",
        ["jarvus"] = "Jarvis",
        ["jarviss"] = "Jarvis",
        ["jarvis's"] = "Jarvis",
        ["jarvis\u2019s"] = "Jarvis",
        ["jarvis'"] = "Jarvis",
        ["jarvis\u2019"] = "Jarvis",
        ["jarves's"] = "Jarvis",
        ["jarvas's"] = "Jarvis",
        ["jarwis"] = "Jarvis",
        ["jarvys"] = "Jarvis",
        ["jarvice"] = "Jarvis",
        ["джарвіс"] = "Джарвіс",
        ["джервіс"] = "Джарвіс",
        ["джарвис"] = "Джарвіс",
        ["джервис"] = "Джарвіс",
        ["джервісе"] = "Джарвіс",
    };

    /// <summary>Unambiguous multi-word splits of well-known app names, normalized anywhere in the transcript.</summary>
    private static readonly Dictionary<string, string> KnownTwoWordSplits = new(StringComparer.OrdinalIgnoreCase)
    {
        ["cap cut"] = "CapCut",
        ["кап кат"] = "CapCut",
        ["кеп кат"] = "CapCut",
        ["anti gravity"] = "Antigravity",
        ["анти гравіті"] = "Antigravity",
        ["анті гравіті"] = "Antigravity",
        ["vs code"] = "VS Code",
        ["вс код"] = "VS Code",
        ["wac os"] = "WacOS",
        ["wack os"] = "WacOS",
        ["вак ос"] = "WacOS",
        ["obs studio"] = "OBS Studio",
        ["обс студіо"] = "OBS Studio",
        ["обс студио"] = "OBS Studio",
        ["chat gpt"] = "ChatGPT",
        ["чат джпт"] = "ChatGPT",
        ["чат гпт"] = "ChatGPT",
        ["you tube"] = "YouTube",
        ["ю туб"] = "YouTube",
        ["note pad"] = "Notepad",
        ["power point"] = "PowerPoint",
    };

    private static readonly Dictionary<string, string> KnownThreeWordSplits = new(StringComparer.OrdinalIgnoreCase)
    {
        ["v s code"] = "VS Code",
        ["o b s studio"] = "OBS Studio",
    };

    private static readonly HashSet<string> OneWordCommandVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "open", "close", "focus", "watch", "launch",
        "відкрий", "відкрити", "закрий", "закрити", "запусти", "запустити"
    };

    private static readonly HashSet<string> TwoWordCommandVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "switch to", "focus on",
        "перемкни на", "перемкнись на", "переключи на", "переключись на", "перейди на",
        "стеж за", "слідкуй за"
    };

    private static readonly HashSet<string> ClauseStoppers = new(StringComparer.OrdinalIgnoreCase)
    {
        "and", "then", "or", "but", "please", "now", "because", "when", "while", "if",
        "і", "та", "або", "але", "щоб", "бо", "будь", "ласка", "зараз", "потім", "коли", "якщо"
    };

    /// <summary>Cyrillic spoken app names mapped to collapsed Latin keys when resolving against <c>vocabulary</c>.</summary>
    private static readonly Dictionary<string, string> CyrillicAppAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["капкат"] = "capcut",
        ["кепкат"] = "capcut",
        ["хром"] = "chrome",
        ["блокнот"] = "notepad",
        ["калькулятор"] = "calculator",
        ["пейнт"] = "paint",
        ["провідник"] = "fileexplorer",
        ["ютуб"] = "youtube",
        ["спотіфай"] = "spotify",
        ["спотифай"] = "spotify",
        ["діскорд"] = "discord",
        ["дискорд"] = "discord",
        ["телеграм"] = "telegram",
        ["обсідіан"] = "obsidian",
        ["обсидіан"] = "obsidian",
        ["обсидиан"] = "obsidian",
        ["вакос"] = "wacos",
        ["антігравіті"] = "antigravity",
        ["антигравіті"] = "antigravity",
        ["вотсап"] = "whatsapp",
        ["вайбер"] = "viber",
        ["зум"] = "zoom",
        ["стім"] = "steam",
        ["фотошоп"] = "photoshop",
    };

    /// <summary>Common English and Ukrainian words guarded against fuzzy (distance &gt;= 1) rewrites.</summary>
    private static readonly HashSet<string> CommonWords = new(StringComparer.OrdinalIgnoreCase)
    {
        // English common 4+ char words frequently used after open/close/focus/watch/switch to
        "about", "after", "again", "all", "also", "always", "another", "back", "bank", "base", "best", "black",
        "blue", "book", "books", "browser", "build", "call", "card", "care", "case", "chart", "chat", "check",
        "city", "clean", "clear", "click", "client", "clock", "close", "club", "code", "cold", "color", "come",
        "cool", "copy", "core", "cost", "could", "count", "cover", "craft", "crash", "cross", "daily", "dark",
        "data", "date", "days", "deal", "debug", "deep", "desk", "document", "done", "door", "down", "draft",
        "draw", "drive", "drop", "each", "early", "easy", "edit", "else", "email", "empty", "enter", "error",
        "even", "event", "ever", "every", "exact", "extra", "face", "fact", "fail", "fall", "fast", "feel",
        "field", "file", "files", "final", "find", "fine", "fire", "first", "five", "flash", "floor", "flow",
        "focus", "folder", "folders", "food", "force", "form", "found", "four", "frame", "free", "fresh", "from",
        "front", "full", "game", "games", "gate", "gift", "give", "glass", "good", "grade", "graph", "gray",
        "great", "green", "group", "grow", "guard", "guess", "guide", "half", "hall", "hand", "happy", "hard",
        "have", "head", "hear", "heat", "heavy", "hello", "help", "here", "high", "hold", "home", "hope", "host",
        "hour", "house", "huge", "idea", "image", "index", "input", "into", "issue", "item", "join", "jump",
        "just", "keep", "kind", "knew", "know", "label", "land", "large", "last", "late", "layer", "lead",
        "learn", "leave", "left", "less", "letter", "level", "life", "light", "like", "limit", "line", "link",
        "list", "live", "load", "local", "lock", "logic", "long", "look", "lose", "loss", "lost", "loud", "love",
        "lower", "made", "mail", "main", "major", "make", "many", "mark", "match", "maybe", "mean", "media",
        "meet", "menu", "message", "might", "mind", "mine", "minor", "miss", "mode", "model", "money", "month",
        "more", "morning", "most", "mouse", "move", "movie", "much", "music", "must", "name", "near", "need",
        "never", "news", "next", "nice", "night", "nine", "node", "none", "north", "note", "notes", "offer",
        "often", "only", "open", "order", "other", "outer", "owner", "page", "pair", "panel", "paper", "park",
        "part", "party", "pass", "past", "patch", "path", "pause", "peace", "phase", "phone", "photo", "photos",
        "pick", "piece", "place", "plain", "plan", "plane", "plant", "play", "please", "plot", "plus", "point",
        "port", "post", "power", "press", "price", "print", "prize", "project", "proof", "prove", "pull", "push",
        "quick", "quiet", "quite", "radio", "raise", "range", "rapid", "rate", "reach", "read", "ready", "real",
        "really", "reply", "report", "reset", "rest", "right", "ring", "rise", "risk", "road", "rock", "role",
        "roll", "room", "root", "round", "route", "rule", "safe", "said", "same", "save", "scale", "scene",
        "scope", "score", "screen", "script", "search", "seat", "second", "seem", "self", "send", "sense",
        "server", "serve", "settings", "seven", "shall", "shape", "share", "sharp", "sheet", "shell", "shift",
        "ship", "shop", "short", "should", "show", "shut", "side", "sight", "sign", "since", "site", "size",
        "skill", "sleep", "slide", "slow", "small", "smart", "smile", "solid", "solve", "some", "song", "soon",
        "sorry", "sort", "sound", "south", "space", "speak", "speed", "spend", "split", "sport", "spot", "staff",
        "stage", "stand", "star", "start", "state", "stay", "step", "stick", "still", "stock", "stone", "stop",
        "store", "story", "strip", "study", "stuff", "style", "such", "suite", "super", "sure", "switch", "system",
        "table", "take", "talk", "task", "team", "teams", "tell", "term", "test", "text", "than", "thank",
        "thanks", "that", "their", "them", "theme", "then", "there", "these", "they", "thing", "things", "think",
        "third", "this", "those", "three", "throw", "tight", "time", "times", "title", "today", "told", "tone",
        "took", "tool", "tools", "topic", "total", "touch", "tour", "tower", "town", "track", "trade", "train",
        "tree", "trend", "trial", "tried", "trip", "true", "trust", "truth", "tube", "tune", "turn", "twice",
        "type", "under", "unit", "unity", "until", "upper", "usage", "used", "user", "usual", "valid", "value",
        "very", "video", "videos", "view", "visit", "voice", "vote", "wait", "wake", "walk", "wall", "want",
        "warm", "warn", "watch", "water", "wave", "weak", "wear", "week", "well", "went", "were", "west", "what",
        "wheel", "when", "where", "which", "while", "white", "whole", "whose", "wide", "will", "wind", "window",
        "windows", "wire", "wise", "wish", "with", "woman", "wood", "word", "words", "work", "world", "worry",
        "worse", "worst", "worth", "would", "wrap", "write", "wrong", "wrote", "yard", "yeah", "year", "years",
        "young", "your", "zero", "zone",
        // Ukrainian common words
        "файл", "файли", "файлу", "файлом", "папка", "папку", "папкою", "вікно", "вікна", "вікном", "екран",
        "екраном", "текст", "лист", "листи", "листа", "фото", "відео", "музика", "музику", "пісню", "пісня",
        "сайт", "сайту", "сторінку", "сторінка", "документ", "звіт", "проєкт", "проект", "код", "роботу",
        "робота", "двері", "пошту", "пошта", "карти", "книгу", "ігри", "новини", "погоду", "дату", "список",
        "таблицю", "повідомлення", "меню", "систему", "панель", "диск", "мережу", "звук", "голос", "зображення",
        "картинку", "нотатки", "замітки", "вкладку", "історію", "завантаження", "кошик", "робочий", "стіл",
        "будь", "ласка", "мені", "мене", "моє", "мою", "мій", "цей", "цю", "той", "новий", "нову", "нове",
        "старий", "останній", "перший", "другий", "інший", "далі", "назад", "вперед", "вгору", "вниз", "тут",
        "там", "зараз", "потім", "швидко", "тихо", "голосно", "добре", "погано", "треба", "можна", "хочу",
        "буду", "знайди", "покажи", "скажи", "напиши", "прочитай", "збережи", "видали", "час", "година",
    };

    /// <summary>
    /// Normalizes wake-word mishears (in wake position), known multi-word app splits, and installed app names
    /// following command verbs. Zero allocations on empty/short input.
    /// </summary>
    public static string Normalize(string transcript, IReadOnlyList<string>? vocabulary = null)
    {
        if (string.IsNullOrEmpty(transcript) || transcript.Length < 3)
            return transcript ?? string.Empty;

        bool hasNonSpace = false;
        for (int i = 0; i < transcript.Length; i++)
        {
            if (!char.IsWhiteSpace(transcript[i])) { hasNonSpace = true; break; }
        }
        if (!hasNonSpace) return transcript;

        var tokens = Tokenize(transcript);
        if (tokens.Count == 0) return transcript;

        List<Replacement>? replacements = null;
        bool[]? claimed = null;

        void AddReplacement(int tokenStartIdx, int tokenCount, string replacement)
        {
            int start = tokens[tokenStartIdx].Start;
            var last = tokens[tokenStartIdx + tokenCount - 1];
            int length = (last.Start + last.Length) - start;
            if (transcript.AsSpan(start, length).SequenceEqual(replacement.AsSpan())) return;

            replacements ??= new List<Replacement>(4);
            claimed ??= new bool[tokens.Count];
            replacements.Add(new Replacement(start, length, replacement));
            for (int k = 0; k < tokenCount; k++) claimed[tokenStartIdx + k] = true;
        }

        // 1. Wake-word normalization (only in wake position: token 0, or token 1 after a greeting).
        int wakeIdx = 0;
        if (tokens.Count >= 2 && IsGreeting(transcript, tokens[0]) && IsWakeSeparator(transcript, tokens[0], tokens[1]))
            wakeIdx = 1;

        var wakeWord = Slice(transcript, tokens[wakeIdx]);
        if (WakeVariants.TryGetValue(wakeWord, out var canonicalWake))
            AddReplacement(wakeIdx, 1, canonicalWake);

        // 2. Exact known multi-word splits (safe anywhere in the transcript).
        for (int i = 0; i < tokens.Count; i++)
        {
            if (claimed is not null && claimed[i]) continue;

            if (i + 2 < tokens.Count
                && (claimed is null || (!claimed[i + 1] && !claimed[i + 2]))
                && IsSimpleSeparator(transcript, tokens[i], tokens[i + 1])
                && IsSimpleSeparator(transcript, tokens[i + 1], tokens[i + 2]))
            {
                var tri = string.Concat(Slice(transcript, tokens[i]), " ", Slice(transcript, tokens[i + 1]), " ", Slice(transcript, tokens[i + 2]));
                if (KnownThreeWordSplits.TryGetValue(tri, out var split3))
                {
                    AddReplacement(i, 3, split3);
                    i += 2;
                    continue;
                }
            }

            if (i + 1 < tokens.Count
                && (claimed is null || !claimed[i + 1])
                && IsSimpleSeparator(transcript, tokens[i], tokens[i + 1]))
            {
                var bi = string.Concat(Slice(transcript, tokens[i]), " ", Slice(transcript, tokens[i + 1]));
                if (KnownTwoWordSplits.TryGetValue(bi, out var split2))
                {
                    AddReplacement(i, 2, split2);
                    i += 1;
                }
            }
        }

        // 3. Command-verb-scoped installed app normalization from vocabulary.
        if (vocabulary is { Count: > 0 })
        {
            List<VocabEntry>? preparedVocab = null;

            for (int i = 0; i < tokens.Count; i++)
            {
                if (claimed is not null && claimed[i]) continue;

                int verbLen = MatchCommandVerb(transcript, tokens, i, claimed);
                if (verbLen == 0) continue;

                int verbEnd = i + verbLen - 1;
                int targetStart = verbEnd + 1;
                if (targetStart >= tokens.Count) break;
                if (!IsSimpleSeparator(transcript, tokens[verbEnd], tokens[targetStart])) continue;
                if (claimed is not null && claimed[targetStart]) continue;

                preparedVocab ??= PrepareVocabulary(vocabulary);
                if (preparedVocab.Count == 0) break;

                // Try starting directly after verb; if no match and first word is optional article ("the"/"my"), try after it.
                if (TryMatchVocabPhrase(transcript, tokens, targetStart, claimed, preparedVocab, out int matchedLen, out string matchedName))
                {
                    AddReplacement(targetStart, matchedLen, matchedName);
                    i = targetStart + matchedLen - 1;
                }
                else if (targetStart + 1 < tokens.Count
                    && IsOptionalArticle(transcript, tokens[targetStart])
                    && IsSimpleSeparator(transcript, tokens[targetStart], tokens[targetStart + 1])
                    && (claimed is null || !claimed[targetStart + 1])
                    && TryMatchVocabPhrase(transcript, tokens, targetStart + 1, claimed, preparedVocab, out matchedLen, out matchedName))
                {
                    AddReplacement(targetStart + 1, matchedLen, matchedName);
                    i = targetStart + matchedLen;
                }
                else
                {
                    i = verbEnd;
                }
            }
        }

        if (replacements is null || replacements.Count == 0) return transcript;

        if (replacements.Count > 1)
            replacements.Sort((a, b) => a.Start.CompareTo(b.Start));

        var sb = new StringBuilder(transcript.Length + 16);
        int cursor = 0;
        foreach (var r in replacements)
        {
            if (r.Start < cursor) continue; // Defensive overlap guard
            if (r.Start > cursor) sb.Append(transcript, cursor, r.Start - cursor);
            sb.Append(r.Text);
            cursor = r.Start + r.Length;
        }
        if (cursor < transcript.Length) sb.Append(transcript, cursor, transcript.Length - cursor);
        return sb.ToString();
    }

    private static List<Token> Tokenize(string s)
    {
        var list = new List<Token>(Math.Min(32, s.Length / 3 + 2));
        int i = 0, n = s.Length;
        while (i < n)
        {
            while (i < n && !char.IsLetterOrDigit(s[i])) i++;
            if (i >= n) break;
            int start = i;
            while (i < n)
            {
                char c = s[i];
                if (char.IsLetterOrDigit(c))
                {
                    i++;
                }
                else if (c is '\'' or '\u2019' or '\u02BC' && i + 1 < n && char.IsLetter(s[i + 1]))
                {
                    i++;
                }
                else
                {
                    break;
                }
            }
            list.Add(new Token(start, i - start));
        }
        return list;
    }

    private static string Slice(string s, Token t) => s.Substring(t.Start, t.Length);

    private static bool IsGreeting(string s, Token t) => WakeGreetings.Contains(Slice(s, t));

    private static bool IsOptionalArticle(string s, Token t)
    {
        var span = s.AsSpan(t.Start, t.Length);
        return span.Equals("the", StringComparison.OrdinalIgnoreCase)
            || span.Equals("my", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsWakeSeparator(string s, Token a, Token b)
    {
        int start = a.Start + a.Length;
        for (int i = start; i < b.Start; i++)
        {
            char c = s[i];
            if (!char.IsWhiteSpace(c) && c is not ',' and not '!' and not ':') return false;
        }
        return true;
    }

    private static bool IsSimpleSeparator(string s, Token a, Token b)
    {
        int start = a.Start + a.Length;
        for (int i = start; i < b.Start; i++)
        {
            char c = s[i];
            if (!char.IsWhiteSpace(c) && c != '-') return false;
        }
        return true;
    }

    private static int MatchCommandVerb(string s, List<Token> tokens, int idx, bool[]? claimed)
    {
        if (idx + 1 < tokens.Count
            && (claimed is null || !claimed[idx + 1])
            && IsSimpleSeparator(s, tokens[idx], tokens[idx + 1]))
        {
            var two = string.Concat(Slice(s, tokens[idx]), " ", Slice(s, tokens[idx + 1]));
            if (TwoWordCommandVerbs.Contains(two)) return 2;
        }
        return OneWordCommandVerbs.Contains(Slice(s, tokens[idx])) ? 1 : 0;
    }

    private static List<VocabEntry> PrepareVocabulary(IReadOnlyList<string> vocabulary)
    {
        var entries = new List<VocabEntry>(vocabulary.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < vocabulary.Count; i++)
        {
            var raw = vocabulary[i]?.Trim();
            if (string.IsNullOrEmpty(raw) || raw.Length < 2) continue;
            var key = ToComparisonKey(raw, out _);
            if (key.Length < 2 || !seen.Add(key)) continue;
            entries.Add(new VocabEntry(raw, key, PhoneticFold(key)));
        }
        return entries;
    }

    private static bool TryMatchVocabPhrase(
        string transcript,
        List<Token> tokens,
        int startIdx,
        bool[]? claimed,
        List<VocabEntry> vocab,
        out int matchedLen,
        out string matchedName)
    {
        matchedLen = 0;
        matchedName = string.Empty;

        // Determine maximum contiguous candidate length (up to 3 tokens) stopping at punctuation/clauses.
        int maxLen = 1;
        while (maxLen < 3 && startIdx + maxLen < tokens.Count)
        {
            int nextIdx = startIdx + maxLen;
            if (claimed is not null && claimed[nextIdx]) break;
            if (!IsSimpleSeparator(transcript, tokens[nextIdx - 1], tokens[nextIdx])) break;
            if (ClauseStoppers.Contains(Slice(transcript, tokens[nextIdx]))) break;
            maxLen++;
        }

        // Prefer longest phrase match first (e.g., "OBS Studio" over "OBS").
        for (int len = maxLen; len >= 1; len--)
        {
            if (len == 1 && ClauseStoppers.Contains(Slice(transcript, tokens[startIdx]))) continue;

            int spanStart = tokens[startIdx].Start;
            var last = tokens[startIdx + len - 1];
            string rawPhrase = transcript.Substring(spanStart, (last.Start + last.Length) - spanStart);

            bool allCommon = true;
            for (int k = 0; k < len; k++)
            {
                if (!CommonWords.Contains(Slice(transcript, tokens[startIdx + k])))
                {
                    allCommon = false;
                    break;
                }
            }

            if (TryFindBestVocab(rawPhrase, allCommon, vocab, out string best))
            {
                matchedLen = len;
                matchedName = best;
                return true;
            }
        }

        return false;
    }

    private static bool TryFindBestVocab(string rawPhrase, bool isCommonWord, List<VocabEntry> vocab, out string bestMatch)
    {
        bestMatch = string.Empty;
        string key = ToComparisonKey(rawPhrase, out bool hasCyrillic);
        if (key.Length < 2) return false;

        // 1. Check exact Cyrillic app alias (e.g., "капкат" -> "capcut", "хром" -> "chrome").
        if (hasCyrillic)
        {
            var trimmedLower = rawPhrase.Trim().ToLowerInvariant();
            if (TryResolveCyrillicAlias(trimmedLower, vocab, out bestMatch)) return true;

            // Handle Ukrainian instrumental suffix (-ом / -ем / -єм), e.g., "стеж за капкатом" / "стеж за телеграмом".
            if (TryStripUkrainianInstrumental(trimmedLower, out var stem) && !CommonWords.Contains(stem))
            {
                if (TryResolveCyrillicAlias(stem, vocab, out bestMatch)) return true;
                if (TryMatchKeyAgainstVocab(ToComparisonKey(stem, out _), hasCyrillic: true, isCommonWord, vocab, out bestMatch))
                    return true;
            }
        }

        return TryMatchKeyAgainstVocab(key, hasCyrillic, isCommonWord, vocab, out bestMatch);
    }

    private static bool TryResolveCyrillicAlias(string lowerCyrillic, List<VocabEntry> vocab, out string bestMatch)
    {
        bestMatch = string.Empty;
        if (!CyrillicAppAliases.TryGetValue(lowerCyrillic, out var aliasKey)) return false;

        // Exact key match in vocabulary first.
        for (int i = 0; i < vocab.Count; i++)
        {
            if (vocab[i].Key.Equals(aliasKey, StringComparison.Ordinal))
            {
                bestMatch = vocab[i].Original;
                return true;
            }
        }

        // Well-known suffix match (e.g., "chrome" -> "Google Chrome").
        if (aliasKey == "chrome")
        {
            for (int i = 0; i < vocab.Count; i++)
            {
                if (vocab[i].Key.Equals("googlechrome", StringComparison.Ordinal))
                {
                    bestMatch = vocab[i].Original;
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryStripUkrainianInstrumental(string word, out string stem)
    {
        stem = string.Empty;
        if (word.Length < 6) return false;
        if (word.EndsWith("ом", StringComparison.Ordinal)
            || word.EndsWith("ем", StringComparison.Ordinal)
            || word.EndsWith("єм", StringComparison.Ordinal))
        {
            stem = word[..^2];
            return stem.Length >= 4;
        }
        return false;
    }

    private static bool TryMatchKeyAgainstVocab(
        string key,
        bool hasCyrillic,
        bool isCommonWord,
        List<VocabEntry> vocab,
        out string bestMatch)
    {
        bestMatch = string.Empty;
        string phoneticKey = hasCyrillic ? PhoneticFold(key) : key;

        int bestDist = int.MaxValue;
        int bestLenDiff = int.MaxValue;
        string? winner = null;

        for (int i = 0; i < vocab.Count; i++)
        {
            var entry = vocab[i];

            // Exact match (case/space-collapsed or exact Cyrillic phonetic transliteration).
            if (key.Equals(entry.Key, StringComparison.Ordinal)
                || (hasCyrillic && key.Length >= 3 && phoneticKey.Equals(entry.PhoneticKey, StringComparison.Ordinal)))
            {
                bestMatch = entry.Original;
                return true;
            }

            // Strict guard: never fuzzily rewrite common English/Ukrainian words.
            if (isCommonWord) continue;

            ReadOnlySpan<char> a = hasCyrillic ? phoneticKey.AsSpan() : key.AsSpan();
            ReadOnlySpan<char> b = hasCyrillic ? entry.PhoneticKey.AsSpan() : entry.Key.AsSpan();

            int minLen = Math.Min(a.Length, b.Length);
            int maxDist = minLen >= 7 ? 2 : minLen >= 4 ? 1 : 0;
            if (maxDist == 0) continue;

            int lenDiff = Math.Abs(a.Length - b.Length);
            if (lenDiff > maxDist) continue;

            // For 4-6 char words, require matching first character (or adjacent transposition / phonetic equiv).
            if (minLen <= 6 && !FirstCharCompatible(a, b)) continue;

            int limit = Math.Min(maxDist, bestDist);
            int dist = DamerauLevenshtein(a, b, limit);
            if (dist <= maxDist && (dist < bestDist || (dist == bestDist && lenDiff < bestLenDiff)))
            {
                bestDist = dist;
                bestLenDiff = lenDiff;
                winner = entry.Original;
            }
        }

        if (winner is not null)
        {
            bestMatch = winner;
            return true;
        }
        return false;
    }

    private static bool FirstCharCompatible(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        if (a.Length == 0 || b.Length == 0) return false;
        if (a[0] == b[0]) return true;
        if (a.Length >= 2 && b.Length >= 2 && a[0] == b[1] && a[1] == b[0]) return true;
        return (a[0], b[0]) is ('c', 'k') or ('k', 'c') or ('w', 'v') or ('v', 'w') or ('f', 'p') or ('p', 'f');
    }

    /// <summary>
    /// Converts a word/phrase into a lowercase alphanumeric Latin comparison key, transliterating Ukrainian/Cyrillic
    /// characters via a lightweight lookup table.
    /// </summary>
    public static string ToComparisonKey(string text, out bool hasCyrillic)
    {
        hasCyrillic = false;
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = char.ToLowerInvariant(text[i]);
            if (c is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                sb.Append(c);
            }
            else if (c is >= '\u0400' and <= '\u04FF')
            {
                hasCyrillic = true;
                AppendCyrillicTranslit(sb, c);
            }
        }
        return sb.ToString();
    }

    private static void AppendCyrillicTranslit(StringBuilder sb, char c)
    {
        switch (c)
        {
            case 'а': sb.Append('a'); break;
            case 'б': sb.Append('b'); break;
            case 'в': sb.Append('v'); break;
            case 'г': case 'ґ': sb.Append('g'); break;
            case 'д': sb.Append('d'); break;
            case 'е': case 'э': sb.Append('e'); break;
            case 'є': sb.Append("ye"); break;
            case 'ж': sb.Append("zh"); break;
            case 'з': sb.Append('z'); break;
            case 'и': case 'і': sb.Append('i'); break;
            case 'ї': sb.Append("yi"); break;
            case 'й': case 'ы': sb.Append('y'); break;
            case 'к': sb.Append('k'); break;
            case 'л': sb.Append('l'); break;
            case 'м': sb.Append('m'); break;
            case 'н': sb.Append('n'); break;
            case 'о': sb.Append('o'); break;
            case 'п': sb.Append('p'); break;
            case 'р': sb.Append('r'); break;
            case 'с': sb.Append('s'); break;
            case 'т': sb.Append('t'); break;
            case 'у': sb.Append('u'); break;
            case 'ф': sb.Append('f'); break;
            case 'х': sb.Append('h'); break;
            case 'ц': sb.Append("ts"); break;
            case 'ч': sb.Append("ch"); break;
            case 'ш': sb.Append("sh"); break;
            case 'щ': sb.Append("shch"); break;
            case 'ю': sb.Append("yu"); break;
            case 'я': sb.Append("ya"); break;
            case 'ё': sb.Append("yo"); break;
            case 'ь': case 'ъ': break;
        }
    }

    /// <summary>Gentle phonetic folding used only for Cyrillic-transliterated comparisons (c→k, w→v, ph→f).</summary>
    private static string PhoneticFold(string latinKey)
    {
        var sb = new StringBuilder(latinKey.Length);
        for (int i = 0; i < latinKey.Length; i++)
        {
            char c = latinKey[i];
            if (c == 'p' && i + 1 < latinKey.Length && latinKey[i + 1] == 'h')
            {
                sb.Append('f');
                i++;
            }
            else if (c == 'w')
            {
                sb.Append('v');
            }
            else if (c == 'c' && (i + 1 >= latinKey.Length || latinKey[i + 1] is not ('h' or 'e' or 'i' or 'y')))
            {
                sb.Append('k');
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// Bounded Optimal String Alignment (Damerau-Levenshtein) distance using stack allocation with early exit.
    /// Returns <paramref name="maxDistance"/> + 1 when the true distance exceeds <paramref name="maxDistance"/>.
    /// </summary>
    public static int DamerauLevenshtein(ReadOnlySpan<char> a, ReadOnlySpan<char> b, int maxDistance)
    {
        int n = a.Length, m = b.Length;
        if (Math.Abs(n - m) > maxDistance) return maxDistance + 1;
        if (n == 0) return m <= maxDistance ? m : maxDistance + 1;
        if (m == 0) return n <= maxDistance ? n : maxDistance + 1;
        if (m > 64) return maxDistance + 1; // App names are short; guard stackalloc bound.

        int width = m + 1;
        Span<int> prev2 = stackalloc int[width];
        Span<int> prev1 = stackalloc int[width];
        Span<int> curr = stackalloc int[width];

        for (int j = 0; j <= m; j++) prev1[j] = j;

        for (int i = 1; i <= n; i++)
        {
            curr[0] = i;
            int rowMin = curr[0];
            char ca = a[i - 1];

            for (int j = 1; j <= m; j++)
            {
                char cb = b[j - 1];
                int cost = ca == cb ? 0 : 1;
                int val = Math.Min(
                    Math.Min(prev1[j] + 1, curr[j - 1] + 1),
                    prev1[j - 1] + cost);

                if (i > 1 && j > 1 && ca == b[j - 2] && a[i - 2] == cb)
                {
                    int trans = prev2[j - 2] + 1;
                    if (trans < val) val = trans;
                }

                curr[j] = val;
                if (val < rowMin) rowMin = val;
            }

            if (rowMin > maxDistance) return maxDistance + 1;

            prev1.CopyTo(prev2);
            curr.CopyTo(prev1);
        }

        return prev1[m];
    }
}
