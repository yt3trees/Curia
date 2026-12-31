namespace Curia.Platform;

/// <summary>PDF から文字を取り出す。実装は OS ごとに起動時に登録する。</summary>
public static class PdfText
{
    public static Func<string, CancellationToken, Task<string>>? Extractor { get; set; }

    public static Task<string> ExtractAsync(string path, CancellationToken ct)
        => Extractor?.Invoke(path, ct)
           ?? Task.FromResult($"[PDF file: {Path.GetFileName(path)} — text extraction is not available. Please convert to .md or .txt first.]");
}
