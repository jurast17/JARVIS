using System.Drawing;
using System.Drawing.Imaging;
using JARVIS.Core;

namespace JARVIS.App;

/// <summary>
/// In-place window / region translator: runs local WinRT OCR to get exact line boxes,
/// asks JARVIS's fast background LLM for concise translations, and renders sleek translucent
/// Liquid-Glass translated pills directly over foreign text on <see cref="AnnotationOverlay"/>.
/// </summary>
internal static class ScreenTranslator
{
    public static async Task<string> TranslateAsync(
        Front front,
        RectD? customRegion,
        string targetLang,
        Func<string, CancellationToken, Task<string>> askModelAsync,
        Action<RectD, string> renderPill,
        Action clearOverlays,
        CancellationToken ct)
    {
        if (ScreenLook.Secret(front.Exe))
            throw new Miss("I never read or translate password apps.");

        RectD area;
        if (customRegion is { } cr && cr.Width >= 16 && cr.Height >= 16)
        {
            area = cr;
        }
        else
        {
            var r = Native.FrameRect(front.Hwnd);
            area = new RectD(r.Left, r.Top, Math.Max(0, r.Right - r.Left), Math.Max(0, r.Bottom - r.Top));
        }
        if (area.Width < 16 || area.Height < 16)
            throw new Miss("No visible window area to translate.");

        var ocrLines = await Task.Run(() =>
        {
            int w = (int)Math.Round(area.Width);
            int h = (int)Math.Round(area.Height);
            using var raw = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(raw))
                g.CopyFromScreen((int)Math.Round(area.X), (int)Math.Round(area.Y), 0, 0, new Size(w, h), CopyPixelOperation.SourceCopy);

            var scale = Math.Min(1.0, 1440.0 / Math.Max(w, h));
            var cw = Math.Max(16, (int)Math.Round(w * scale));
            var ch = Math.Max(16, (int)Math.Round(h * scale));
            using var scaled = cw == w && ch == h ? null : new Bitmap(raw, new Size(cw, ch));
            return OcrFallback.RecognizeBitmap(scaled ?? raw, area);
        }, ct).ConfigureAwait(false);

        var blocks = new List<OcrTextBlock>();
        int idx = 1;
        foreach (var (text, box) in ocrLines)
        {
            if (!ScreenTranslation.NeedsTranslation(text, targetLang)) continue;
            blocks.Add(new OcrTextBlock(idx++, text, box));
            if (blocks.Count >= 35) break;
        }

        if (blocks.Count == 0)
            return $"No foreign text needing translation to '{targetLang}' was found on {front.Name}.";

        var prompt = ScreenTranslation.BuildTranslationPrompt(blocks, targetLang);
        var reply = await askModelAsync(prompt, ct).ConfigureAwait(false);
        var translated = ScreenTranslation.ParseTranslationLines(reply, blocks);
        if (translated.Count == 0)
            return "Could not parse translations for the visible text.";

        clearOverlays();
        foreach (var tb in translated)
            renderPill(tb.Box, tb.Translated);

        return $"Translated {translated.Count} text block(s) to {targetLang} on {front.Name}.";
    }
}
