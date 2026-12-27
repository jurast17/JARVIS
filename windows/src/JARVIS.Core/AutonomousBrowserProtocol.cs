using System.Text;
using System.Text.Json;

namespace JARVIS.Core;

public sealed record BrowserElement(
    int Index,
    string Tag,
    string Role,
    string Text,
    string Type,
    string Placeholder,
    string Href);

public sealed record BrowserPageSnapshot(
    string Url,
    string Title,
    IReadOnlyList<BrowserElement> Elements,
    string TextPreview);

/// <summary>
/// Pure JavaScript DOM-interaction generators and snapshot parser for JARVIS's
/// persistent off-screen autonomous WebView2 browser.
/// </summary>
public static class AutonomousBrowserProtocol
{
    public static string BuildDomExtractScript(int maxElements = 60, int maxText = 1600)
    {
        maxElements = Math.Clamp(maxElements, 10, 120);
        maxText = Math.Clamp(maxText, 200, 6000);
        return $$"""
        (() => {
          document.querySelectorAll('[data-jarvis-id]').forEach(el => el.removeAttribute('data-jarvis-id'));
          const sel = 'a[href], button, input:not([type=hidden]), textarea, select, [role="button"], [role="link"], [role="textbox"], [role="searchbox"], [role="combobox"], [role="tab"], [contenteditable="true"]';
          const out = [];
          const nodes = document.querySelectorAll(sel);
          let idx = 1;
          for (const el of nodes) {
            if (idx > {{maxElements}}) break;
            const r = el.getBoundingClientRect();
            if (r.width < 3 || r.height < 3) continue;
            const st = window.getComputedStyle(el);
            if (st.display === 'none' || st.visibility === 'hidden' || parseFloat(st.opacity || '1') === 0) continue;
            el.setAttribute('data-jarvis-id', String(idx));
            const tag = (el.tagName || '').toLowerCase();
            const role = (el.getAttribute('role') || '').toLowerCase();
            const rawText = (el.innerText || el.value || el.getAttribute('aria-label') || el.getAttribute('title') || el.getAttribute('alt') || '').replace(/\s+/g, ' ').trim();
            const type = (el.getAttribute('type') || '').toLowerCase();
            const placeholder = (el.getAttribute('placeholder') || '').replace(/\s+/g, ' ').trim();
            const href = tag === 'a' ? (el.getAttribute('href') || '').slice(0, 120) : '';
            out.push({
              index: idx,
              tag,
              role,
              text: rawText.slice(0, 90),
              type,
              placeholder: placeholder.slice(0, 70),
              href
            });
            idx++;
          }
          const bodyText = (document.body ? document.body.innerText : '').replace(/[ \t]+/g, ' ').replace(/\n{3,}/g, '\n\n').trim().slice(0, {{maxText}});
          return JSON.stringify({
            url: location.href,
            title: (document.title || '').slice(0, 160),
            elements: out,
            textPreview: bodyText
          });
        })()
        """;
    }

    public static string BuildClickScript(int id) =>
        $$"""
        (() => {
          const el = document.querySelector('[data-jarvis-id="{{id}}"]');
          if (!el) return 'not_found';
          el.scrollIntoView({ behavior: 'instant', block: 'center', inline: 'center' });
          try { el.focus({ preventScroll: true }); } catch {}
          el.click();
          return 'ok';
        })()
        """;

    public static string BuildTypeScript(int id, string text, bool submit)
    {
        var jsonText = JsonSerializer.Serialize(text ?? "");
        var submitFlag = submit ? "true" : "false";
        return $$"""
        (() => {
          const el = document.querySelector('[data-jarvis-id="{{id}}"]');
          if (!el) return 'not_found';
          el.scrollIntoView({ behavior: 'instant', block: 'center' });
          el.focus();
          const val = {{jsonText}};
          const tag = (el.tagName || '').toLowerCase();
          if (tag === 'input' || tag === 'textarea') {
            const proto = tag === 'textarea' ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
            const setter = Object.getOwnPropertyDescriptor(proto, 'value')?.set;
            if (setter) setter.call(el, val);
            else el.value = val;
            el.dispatchEvent(new Event('input', { bubbles: true }));
            el.dispatchEvent(new Event('change', { bubbles: true }));
          } else {
            el.innerText = val;
            el.dispatchEvent(new Event('input', { bubbles: true }));
          }
          if ({{submitFlag}}) {
            el.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', code: 'Enter', keyCode: 13, which: 13, bubbles: true }));
            el.dispatchEvent(new KeyboardEvent('keyup', { key: 'Enter', code: 'Enter', keyCode: 13, which: 13, bubbles: true }));
            if (el.form && typeof el.form.requestSubmit === 'function') {
              try { el.form.requestSubmit(); } catch {}
            } else if (el.form) {
              try { el.form.submit(); } catch {}
            }
          }
          return 'ok';
        })()
        """;
    }

    public static string BuildSelectScript(int id, string value)
    {
        var jsonVal = JsonSerializer.Serialize(value ?? "");
        return $$"""
        (() => {
          const el = document.querySelector('[data-jarvis-id="{{id}}"]');
          if (!el || (el.tagName || '').toLowerCase() !== 'select') return 'not_found';
          const want = {{jsonVal}}.trim().toLowerCase();
          let matched = null;
          for (const opt of el.options) {
            if ((opt.value || '').trim().toLowerCase() === want || (opt.text || '').trim().toLowerCase() === want) {
              matched = opt; break;
            }
          }
          if (!matched) {
            for (const opt of el.options) {
              if ((opt.text || '').toLowerCase().includes(want) || (opt.value || '').toLowerCase().includes(want)) {
                matched = opt; break;
              }
            }
          }
          if (!matched) return 'option_not_found';
          el.value = matched.value;
          el.dispatchEvent(new Event('input', { bubbles: true }));
          el.dispatchEvent(new Event('change', { bubbles: true }));
          return 'ok:' + matched.text;
        })()
        """;
    }

    public static string BuildScrollScript(int deltaY) =>
        $"(() => {{ window.scrollBy({{ top: {deltaY}, behavior: 'instant' }}); return String(Math.round(window.scrollY)); }})()";

    public static string BuildExtractTextScript(string? cssSelector, int maxChars = 2400)
    {
        maxChars = Math.Clamp(maxChars, 200, 8000);
        if (string.IsNullOrWhiteSpace(cssSelector))
            return $"(() => (document.body ? document.body.innerText : '').replace(/\\s+/g, ' ').trim().slice(0, {maxChars}))()";
        var jsonSel = JsonSerializer.Serialize(cssSelector.Trim());
        return $$"""
        (() => {
          try {
            const el = document.querySelector({{jsonSel}});
            if (!el) return '';
            return (el.innerText || el.textContent || '').replace(/\s+/g, ' ').trim().slice(0, {{maxChars}});
          } catch { return ''; }
        })()
        """;
    }

    public static BrowserPageSnapshot? ParseSnapshotJson(string? rawScriptResult)
    {
        if (string.IsNullOrWhiteSpace(rawScriptResult)) return null;
        string inner = rawScriptResult.Trim();
        try
        {
            // WebView2 ExecuteScriptAsync returns a JSON-encoded string when JS returns JSON.stringify(...).
            if (inner.StartsWith('"'))
                inner = JsonSerializer.Deserialize<string>(inner) ?? "";
            if (!inner.TrimStart().StartsWith('{')) return null;

            using var doc = JsonDocument.Parse(inner);
            var root = doc.RootElement;
            var url = GetStr(root, "url");
            var title = GetStr(root, "title");
            var textPreview = GetStr(root, "textPreview");
            var elems = new List<BrowserElement>();
            if (root.TryGetProperty("elements", out var elArr) && elArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in elArr.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var index = item.TryGetProperty("index", out var iEl) && iEl.ValueKind == JsonValueKind.Number ? iEl.GetInt32() : 0;
                    if (index <= 0) continue;
                    elems.Add(new BrowserElement(
                        index,
                        GetStr(item, "tag"),
                        GetStr(item, "role"),
                        GetStr(item, "text"),
                        GetStr(item, "type"),
                        GetStr(item, "placeholder"),
                        GetStr(item, "href")));
                }
            }
            return new BrowserPageSnapshot(url, title, elems, textPreview);
        }
        catch { return null; }
    }

    public static string FormatSnapshot(BrowserPageSnapshot snap)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"URL: {snap.Url}");
        if (!string.IsNullOrWhiteSpace(snap.Title))
            sb.AppendLine($"Title: {snap.Title}");
        sb.AppendLine($"Interactive elements ({snap.Elements.Count}):");
        foreach (var e in snap.Elements)
        {
            var kind = e.Role.Length > 0 ? e.Role : (e.Type.Length > 0 ? $"{e.Tag}({e.Type})" : e.Tag);
            var label = e.Text.Length > 0 ? e.Text : e.Placeholder;
            sb.Append($"  [{e.Index}] {kind}");
            if (label.Length > 0) sb.Append($" \"{label.Replace('"', '\'')}\"");
            if (e.Href.Length > 0 && e.Href != "#") sb.Append($" -> {e.Href}");
            sb.AppendLine();
        }
        if (!string.IsNullOrWhiteSpace(snap.TextPreview))
        {
            sb.AppendLine("Page text:");
            sb.Append(Core.Text.Prefix(snap.TextPreview.Trim(), 1400));
        }
        return sb.ToString().TrimEnd();
    }

    private static string GetStr(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String
            ? (el.GetString() ?? "")
            : "";
}
