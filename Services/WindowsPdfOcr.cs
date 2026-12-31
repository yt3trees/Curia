using System.IO;
using System.Text;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Curia.Services;

/// <summary>Windows 標準の OCR で PDF の文字を読む。起動時に PdfText.Extractor へ登録する。</summary>
public static class WindowsPdfOcr
{
    private const int MaxPdfOcrPages = 20;

    public static async Task<string> ExtractAsync(string filePath, CancellationToken cancellationToken)
    {
        try
        {
            var storageFile = await StorageFile.GetFileFromPathAsync(filePath);
            var pdf = await PdfDocument.LoadFromFileAsync(storageFile);
            if (pdf.PageCount == 0)
                return $"[PDF file: {Path.GetFileName(filePath)} — no pages found.]";

            var engine = OcrEngine.TryCreateFromUserProfileLanguages()
                         ?? OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("en-US"));
            if (engine == null)
                return $"[PDF file: {Path.GetFileName(filePath)} — OCR engine is unavailable on this Windows environment. Please convert to .md or .txt first.]";

            var pageLimit = (uint)Math.Min((int)pdf.PageCount, MaxPdfOcrPages);
            var sb = new StringBuilder();
            sb.AppendLine($"# OCR Extracted Text ({Path.GetFileName(filePath)})");
            sb.AppendLine();

            for (uint i = 0; i < pageLimit; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                using var page = pdf.GetPage(i);
                using var renderStream = new InMemoryRandomAccessStream();
                var renderOptions = BuildRenderOptions(page.Size);
                await page.RenderToStreamAsync(renderStream, renderOptions);
                renderStream.Seek(0);

                var decoder = await BitmapDecoder.CreateAsync(renderStream);
                using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
                var result = await engine.RecognizeAsync(bitmap);
                var text = (result?.Text ?? string.Empty).Trim();

                sb.AppendLine($"## Page {i + 1}");
                if (string.IsNullOrWhiteSpace(text))
                    sb.AppendLine("(no text recognized)");
                else
                    sb.AppendLine(text);
                sb.AppendLine();
            }

            if (pdf.PageCount > pageLimit)
            {
                sb.AppendLine($"[Truncated: OCR processed first {pageLimit} pages out of {pdf.PageCount}.]");
            }

            var extracted = sb.ToString().Trim();
            if (string.IsNullOrWhiteSpace(extracted))
                return $"[PDF file: {Path.GetFileName(filePath)} — OCR completed but no text was recognized.]";

            return extracted;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return $"[PDF file: {Path.GetFileName(filePath)} — OCR failed: {ex.Message}. Please convert to .md or .txt first.]";
        }
    }

    private static PdfPageRenderOptions BuildRenderOptions(Windows.Foundation.Size pageSize)
    {
        const double scale = 2.0;
        var width = (uint)Math.Max(1, Math.Round(pageSize.Width * scale));
        var height = (uint)Math.Max(1, Math.Round(pageSize.Height * scale));
        return new PdfPageRenderOptions
        {
            DestinationWidth = width,
            DestinationHeight = height
        };
    }
}
