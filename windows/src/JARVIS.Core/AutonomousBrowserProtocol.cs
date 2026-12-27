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
    private const string FindElementHelperJs = """
        const findEl = (id) => {
          const cached = window.__jarvisEls && window.__jarvisEls[id];
          if (cached && cached.isConnected) return cached;
          const q = '[data-jarvis-id="' + id + '"]';
          const walk = (root, depth) => {
            if (!root || depth > 8) return null;
            try {
              const direct = root.querySelector(q);
              if (direct) return direct;
            } catch {}
            let all = [];
            try { all = root.querySelectorAll('*'); } catch { return null; }
            for (const el of all) {
              if (el.shadowRoot) {
                const hit = walk(el.shadowRoot, depth + 1);
                if (hit) return hit;
              }
              if ((el.tagName || '').toLowerCase() === 'iframe') {
                try {
                  if (el.contentDocument) {
                    const hit = walk(el.contentDocument, depth + 1);
                    if (hit) return hit;
                  }
                } catch {}
              }
            }
            return null;
          };
          return walk(document, 0);
        };
        """;

    public static string BuildDomExtractScript(int maxElements = 80, int maxText = 1600)
    {
        maxElements = Math.Clamp(maxElements, 10, 120);
        maxText = Math.Clamp(maxText, 200, 6000);
        return $$"""
        (() => {
          const sel = 'a[href], button, input:not([type=hidden]), textarea, select, [role="button"], [role="link"], [role="textbox"], [role="searchbox"], [role="combobox"], [role="tab"], [contenteditable="true"]';
          const vw = window.innerWidth || (document.documentElement ? document.documentElement.clientWidth : 0) || 1280;
          const vh = window.innerHeight || (document.documentElement ? document.documentElement.clientHeight : 0) || 720;
          const visitedRoots = new Set();
          const seenEls = new Set();
          const candidates = [];
          let docOrder = 0;

          const clearIds = (root, depth) => {
            if (!root || depth > 8 || visitedRoots.has(root)) return;
            visitedRoots.add(root);
            try {
              root.querySelectorAll('[data-jarvis-id]').forEach(el => el.removeAttribute('data-jarvis-id'));
              const all = root.querySelectorAll('*');
              for (const el of all) {
                if (el.shadowRoot) clearIds(el.shadowRoot, depth + 1);
                if ((el.tagName || '').toLowerCase() === 'iframe') {
                  try {
                    if (el.contentDocument) clearIds(el.contentDocument, depth + 1);
                  } catch {}
                }
              }
            } catch {}
          };

          const collect = (root, ox, oy, depth) => {
            if (!root || depth > 8) return;
            let matches = [];
            try { matches = root.querySelectorAll(sel); } catch {}
            for (const el of matches) {
              if (seenEls.has(el)) continue;
              seenEls.add(el);
              let r;
              try { r = el.getBoundingClientRect(); } catch { continue; }
              if (r.width < 3 || r.height < 3) continue;
              const win = (el.ownerDocument && el.ownerDocument.defaultView) || window;
              let st;
              try { st = win.getComputedStyle(el); } catch { continue; }
              if (st.display === 'none' || st.visibility === 'hidden' || parseFloat(st.opacity || '1') === 0) continue;
              const top = r.top + oy;
              const bottom = r.bottom + oy;
              const left = r.left + ox;
              const right = r.right + ox;
              const inViewport = bottom > 0 && top < vh && right > 0 && left < vw;
              const distY = inViewport ? 0 : (bottom <= 0 ? -bottom : top - vh);
              candidates.push({ el, inViewport, top, left, distY, order: docOrder++ });
            }

            let all = [];
            try { all = root.querySelectorAll('*'); } catch { return; }
            for (const el of all) {
              if (el.shadowRoot) collect(el.shadowRoot, ox, oy, depth + 1);
              if ((el.tagName || '').toLowerCase() === 'iframe') {
                try {
                  const frameDoc = el.contentDocument;
                  if (frameDoc) {
                    const fr = el.getBoundingClientRect();
                    if (fr.width >= 3 && fr.height >= 3) {
                      collect(frameDoc, ox + fr.left, oy + fr.top, depth + 1);
                    }
                  }
                } catch {}
              }
            }
          };

          clearIds(document, 0);
          collect(document, 0, 0, 0);

          candidates.sort((a, b) => {
            if (a.inViewport !== b.inViewport) return a.inViewport ? -1 : 1;
            if (a.inViewport) {
              const band = Math.round(a.top / 16) - Math.round(b.top / 16);
              if (band !== 0) return band;
              const dx = a.left - b.left;
              if (Math.abs(dx) > 4) return dx;
              return a.order - b.order;
            }
            const dd = a.distY - b.distY;
            if (Math.abs(dd) > 24) return dd;
            return a.order - b.order;
          });

          const limit = Math.min(candidates.length, {{maxElements}});
          const out = [];
          const elMap = Object.create(null);
          for (let i = 0; i < limit; i++) {
            const idx = i + 1;
            const c = candidates[i];
            const el = c.el;
            try { el.setAttribute('data-jarvis-id', String(idx)); } catch {}
            elMap[idx] = el;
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
              href,
              inViewport: c.inViewport
            });
          }
          window.__jarvisEls = elMap;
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
          {{FindElementHelperJs}}
          const el = findEl({{id}});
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
          {{FindElementHelperJs}}
          const el = findEl({{id}});
          if (!el) return 'not_found';
          el.scrollIntoView({ behavior: 'instant', block: 'center' });
          el.focus();
          const val = {{jsonText}};
          const tag = (el.tagName || '').toLowerCase();
          const win = (el.ownerDocument && el.ownerDocument.defaultView) || window;
          if (tag === 'input' || tag === 'textarea') {
            const proto = tag === 'textarea' ? win.HTMLTextAreaElement.prototype : win.HTMLInputElement.prototype;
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
          {{FindElementHelperJs}}
          const el = findEl({{id}});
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
