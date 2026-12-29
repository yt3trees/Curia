using System.IO;
using System.Text;
using System.Text.Json;
using Curia.Models;

namespace Curia.Services;

public sealed partial class MemoryService
{
    /// <summary>Days a rejected, excluded or superseded record stays in the ledger.</summary>
    public const int ClosedRetentionDays = 90;

    private sealed class ClosedArchive
    {
        public List<MemoryEntry> Entries { get; set; } = [];
        public List<MemoryEntry> History { get; set; } = [];
    }

    /// <summary>
    /// Moves old closed records and their earlier versions to one file per month.
    /// The archive is written before the ledger drops anything, so an interrupted run only repeats the copy.
    /// </summary>
    private static void ArchiveClosed(string folder, Ledger ledger, DateTimeOffset now)
    {
        // Records closed since the last refresh, or before this date was kept, start counting now.
        for (var i = 0; i < ledger.Entries.Count; i++)
            if (ledger.Entries[i] is { State: "Rejected" or "Excluded" or "Superseded" or "Stale", Closed: null } closed)
                ledger.Entries[i] = closed with { Closed = now };

        var months = ledger.Entries.Where(e => e.Closed is { } at && at < now.AddDays(-ClosedRetentionDays))
            .GroupBy(e => e.Closed!.Value.ToString("yyyy-MM")).ToList();
        foreach (var month in months)
        {
            var ids = month.Select(e => e.Note.RequestId).ToHashSet();
            try
            {
                var path = CollaborationPaths.Child(folder, "archive/" + month.Key + ".json");
                var archive = Load(path, new ClosedArchive());
                Merge(archive.Entries, month);
                Merge(archive.History, ledger.History.Where(e => ids.Contains(e.Note.RequestId)));
                Store(path, archive);
                Generate(folder, "history/closed-" + month.Key + ".md", Readable(month.Key, archive));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                // Keep these records in the ledger and try again on the next refresh.
                System.Diagnostics.Debug.WriteLine($"[MemoryService] Archive {month.Key} skipped: {ex.Message}");
                continue;
            }
            // The receipts keep an archived request ID from being accepted again.
            foreach (var entry in month) ledger.Receipts.TryAdd(entry.Note.RequestId, NoteHash(entry.Note));
            ledger.Entries.RemoveAll(e => ids.Contains(e.Note.RequestId));
            ledger.History.RemoveAll(e => ids.Contains(e.Note.RequestId));
        }
    }

    private static void Merge(List<MemoryEntry> target, IEnumerable<MemoryEntry> items)
    {
        foreach (var item in items)
            if (!target.Any(e => e.Note.RequestId == item.Note.RequestId && e.Version == item.Version))
                target.Add(item);
    }

    private static string Readable(string month, ClosedArchive archive)
    {
        var body = new StringBuilder("# Closed records " + month + "\n");
        foreach (var e in archive.Entries) body.AppendLine(Describe(e with { Category = null }));
        if (archive.History.Count > 0) body.AppendLine("\n## Earlier versions");
        foreach (var e in archive.History) body.AppendLine(Describe(e));
        return body.ToString();
    }
}
