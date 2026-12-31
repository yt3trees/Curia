using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Curia.Mac.Services;

/// <summary>macOS の PDFKit で PDF の文字を読み、文字がないページは Vision で OCR する (osascript の JXA)。</summary>
internal static class MacPdfText
{
    private const int MaxPages = 20;

    // 引数: PDF のパス、ページ数の上限。結果は JSON で返す
    private const string Script = """
        ObjC.import('Foundation');
        ObjC.import('AppKit');
        ObjC.import('Quartz');
        ObjC.import('Vision');

        function recognize(page, languages) {
            var bounds = page.boundsForBox($.kPDFDisplayBoxMediaBox);
            var side = Math.max(bounds.size.width, bounds.size.height) * 2;
            var image = page.thumbnailOfSizeForBox($.NSMakeSize(side, side), $.kPDFDisplayBoxMediaBox);
            var request = $.VNRecognizeTextRequest.alloc.init;
            request.recognitionLevel = $.VNRequestTextRecognitionLevelAccurate;
            request.usesLanguageCorrection = true;
            request.recognitionLanguages = $(languages);
            var handler = $.VNImageRequestHandler.alloc.initWithDataOptions(image.TIFFRepresentation, $({}));
            if (!handler.performRequestsError($([request]), null)) return null;
            var results = request.results;
            var lines = [];
            for (var i = 0; i < results.count; i++) {
                var candidates = results.objectAtIndex(i).topCandidates(1);
                if (candidates.count > 0) lines.push(ObjC.unwrap(candidates.objectAtIndex(0).string));
            }
            return lines.join('\n');
        }

        function run(argv) {
            var doc = $.PDFDocument.alloc.initWithURL($.NSURL.fileURLWithPath(argv[0]));
            if (doc.isNil()) return JSON.stringify({ error: 'could not open the document' });
            if (doc.isLocked) return JSON.stringify({ error: 'the document is password protected' });

            var count = Number(doc.pageCount);
            var limit = Math.min(count, Number(argv[1]));
            var pages = [];
            for (var i = 0; i < limit; i++) {
                var page = doc.pageAtIndex(i);
                var text = (ObjC.unwrap(page.string) || '').trim();
                if (!text) {
                    // 日本語を扱えない macOS では英語だけでやり直す
                    var recognized = recognize(page, ['ja-JP', 'en-US']);
                    if (recognized === null) recognized = recognize(page, ['en-US']);
                    if (recognized === null) return JSON.stringify({ error: 'text recognition failed on page ' + (i + 1) });
                    text = recognized.trim();
                }
                pages.push(text);
            }
            return JSON.stringify({ count: count, pages: pages });
        }
        """;

    public static async Task<string> ExtractAsync(string path, CancellationToken ct)
    {
        var name = Path.GetFileName(path);
        if (!OperatingSystem.IsMacOS())
            return $"[PDF file: {name} — text extraction is not available. Please convert to .md or .txt first.]";

        try
        {
            ct.ThrowIfCancellationRequested();
            using var json = JsonDocument.Parse(await RunScriptAsync(Path.GetFullPath(path), ct));
            var root = json.RootElement;
            if (root.TryGetProperty("error", out var error))
                return Failed(name, error.GetString());

            var count = root.GetProperty("count").GetInt32();
            if (count == 0)
                return $"[PDF file: {name} — no pages found.]";

            var sb = new StringBuilder();
            sb.AppendLine($"# OCR Extracted Text ({name})");
            sb.AppendLine();
            var number = 0;
            foreach (var page in root.GetProperty("pages").EnumerateArray())
            {
                var text = page.GetString();
                sb.AppendLine($"## Page {++number}");
                sb.AppendLine(string.IsNullOrWhiteSpace(text) ? "(no text recognized)" : text);
                sb.AppendLine();
            }
            if (count > number)
                sb.AppendLine($"[Truncated: OCR processed first {number} pages out of {count}.]");
            return sb.ToString().Trim();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Failed(name, ex.Message);
        }
    }

    private static string Failed(string name, string? reason)
        => $"[PDF file: {name} — OCR failed: {reason}. Please convert to .md or .txt first.]";

    private static async Task<string> RunScriptAsync(string path, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("/usr/bin/osascript")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in new[] { "-l", "JavaScript", "-e", Script, "--", path, MaxPages.ToString() })
            psi.ArgumentList.Add(arg);

        using var process = Process.Start(psi) ?? throw new InvalidOperationException("failed to start osascript");
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(ct);
            var stderr = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            var output = await stdout;
            var errors = await stderr;
            if (process.ExitCode != 0) throw new InvalidOperationException(errors.Trim());
            return output;
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { /* すでに終了している */ }
            throw;
        }
    }
}
