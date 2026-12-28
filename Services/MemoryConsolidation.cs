using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Curia.Models;

namespace Curia.Services;

public sealed record ConsolidationCandidate(MemoryEntry Keep, MemoryEntry Fold, string Reason)
{
    public string Label =>
        $"{Keep.Note.RequestId} v{Keep.Version} [{Keep.State}] + {Fold.Note.RequestId} v{Fold.Version} [{Fold.State}] · {Reason} · {Keep.Text} / {Fold.Text}";
}

public sealed partial class MemoryService
{
    // Deliberately small, explicit domain vocabulary. Matching is deterministic and local only.
    private static readonly string[][] DomainSynonymGroups =
    [
        ["meeting", "meetings", "会議", "ミーティング", "打ち合わせ", "打合せ"],
        ["deadline", "deadlines", "due", "期限", "締切", "締め切り", "納期"],
        ["task", "tasks", "todo", "todos", "タスク", "課題"],
        ["repository", "repositories", "repo", "repos", "リポジトリ", "レポジトリ"],
        ["deploy", "deploys", "deployment", "deployments", "デプロイ", "デプロイメント"],
        ["release", "releases", "リリース"],
        ["client", "clients", "customer", "customers", "顧客", "クライアント"],
        ["bug", "bugs", "defect", "defects", "不具合", "バグ"],
        ["document", "documents", "doc", "docs", "ドキュメント", "資料", "文書"],
        ["schedule", "schedules", "calendar", "calendars", "スケジュール", "予定", "カレンダー"],
        ["owner", "owners", "assignee", "assignees", "担当", "担当者", "オーナー"],
        ["config", "configs", "configuration", "configurations", "設定", "コンフィグ"],
        ["test", "tests", "testing", "tested", "テスト", "試験"],
        ["error", "errors", "failure", "failures", "エラー", "障害", "失敗"],
        ["decision", "decisions", "決定"],
        ["rule", "rules", "ルール", "規約", "ポリシー", "方針"],
        ["workflow", "workflows", "ワークフロー", "手順"],
        ["requirement", "requirements", "要件"],
        ["version", "versions", "バージョン"],
        ["environment", "environments", "env", "環境"],
        ["production", "prod", "本番"],
        ["staging", "ステージング"],
        ["review", "reviews", "レビュー"],
        ["approval", "approvals", "承認"],
        ["priority", "priorities", "優先度"]
    ];

    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "the","a","an","and","or","but","to","of","in","on","at","for","with","from","by","as",
        "is","are","was","were","be","been","being","am","do","does","did","this","that","these","those",
        "it","its","we","you","they","he","she","them","our","your","their","my","me","us",
        "will","would","should","can","could","may","might","must","shall","has","have","had",
        "not","no","never","without","none","neither","nor","cannot","into","about","after","before",
        "over","under","than","then","so","if","when","while","which","who","whom","what","where",
        "why","how","all","any","each","every","some","such","only","also","very","just","more","most",
        "other","another","same","new","old","up","down","out","off","per","via",
        "don","doesn","didn","isn","aren","wasn","weren","won","couldn","shouldn","wouldn","hasn",
        "haven","hadn","mustn","needn","ain","let","dont","cant","wont","isnt","arent","wasnt",
        "werent","doesnt","didnt","shouldnt","wouldnt","couldnt","hasnt","havent","hadnt","mustnt"
    };

    private static readonly Dictionary<string, string> EnglishSynonyms = BuildEnglishSynonyms();

    private static readonly (string Term, string Canonical)[] JapaneseSynonyms = BuildJapaneseSynonyms();

    private static readonly Regex WordPattern = new("[a-z0-9]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex JapaneseRun = new(@"[\u3040-\u30ff\u3400-\u4dbf\u4e00-\u9fff]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex NumberPattern = new(@"\d+(?:,\d{3})*(?:\.\d+)?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex EnglishNegation = new(
        @"(?i)(?:\b(?:not|no|never|without|none|neither|nor|cannot|dont|cant|wont|isnt|arent|wasnt|werent|doesnt|didnt|shouldnt|wouldnt|couldnt|hasnt|havent|hadnt|mustnt)\b|\b\w+n['’]t\b)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex JapaneseNegation = new(
        @"(ない|無い|ません|なし|無し|不可|禁止|不要|しなく|しない|やらない|できない|ではない|ではありません|なくて|なく|未定|未完了|未実施|未対応|未確認|未解決)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly record struct ConsolidationMatch(bool Match, bool Conflict, string Reason);

    private static Dictionary<string, string> BuildEnglishSynonyms()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < DomainSynonymGroups.Length; i++)
            foreach (var term in DomainSynonymGroups[i])
                if (term.All(char.IsAscii))
                    map[term] = "g:" + i.ToString(CultureInfo.InvariantCulture);
        return map;
    }

    private static (string Term, string Canonical)[] BuildJapaneseSynonyms()
    {
        var list = new List<(string Term, string Canonical)>();
        for (var i = 0; i < DomainSynonymGroups.Length; i++)
            foreach (var term in DomainSynonymGroups[i])
                if (!term.All(char.IsAscii))
                    list.Add((term, "g:" + i.ToString(CultureInfo.InvariantCulture)));
        return list.OrderByDescending(x => x.Term.Length).ThenBy(x => x.Term, StringComparer.Ordinal).ToArray();
    }

    private static HashSet<string> Tokenize(string text)
    {
        var value = text.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        var tokens = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (term, canonical) in JapaneseSynonyms)
        {
            if (!value.Contains(term, StringComparison.Ordinal)) continue;
            value = value.Replace(term, " ", StringComparison.Ordinal);
            tokens.Add(canonical);
        }
        foreach (Match match in WordPattern.Matches(value))
        {
            var word = match.Value;
            if (word.Length < 2 || word.All(char.IsDigit)) continue;
            if (StopWords.Contains(word)) continue;
            tokens.Add(EnglishSynonyms.TryGetValue(word, out var canonical) ? canonical : "w:" + word);
        }
        foreach (Match match in JapaneseRun.Matches(value))
        {
            var run = match.Value;
            if (run.Length == 1)
            {
                tokens.Add("j:" + run);
                continue;
            }
            for (var i = 0; i < run.Length - 1; i++)
                tokens.Add("j:" + run.Substring(i, 2));
        }
        return tokens;
    }

    private static HashSet<string> Numbers(string text)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in NumberPattern.Matches(text.Normalize(NormalizationForm.FormKC)))
        {
            var raw = match.Value.Replace(",", "");
            if (decimal.TryParse(raw, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
            {
                set.Add(number.ToString("0.############################", CultureInfo.InvariantCulture));
                continue;
            }
            var trimmed = raw.TrimStart('0');
            if (trimmed.Length == 0 || trimmed.StartsWith('.')) trimmed = "0" + trimmed;
            set.Add(trimmed);
        }
        return set;
    }

    private static bool Negated(string text) => EnglishNegation.IsMatch(text) || JapaneseNegation.IsMatch(text);

    private static ConsolidationMatch Analyze(MemoryEntry keep, MemoryEntry fold)
    {
        var keepText = keep.Text;
        var foldText = fold.Text;
        var keepTokens = Tokenize(keepText);
        var foldTokens = Tokenize(foldText);
        var intersection = keepTokens.Count(foldTokens.Contains);
        var union = keepTokens.Count + foldTokens.Count - intersection;
        var minimum = Math.Min(keepTokens.Count, foldTokens.Count);
        var jaccard = union == 0 ? 0 : (double)intersection / union;
        var contain = minimum == 0 ? 0 : (double)intersection / minimum;
        var duplicate = Normalize(keepText) == Normalize(foldText);
        var sharedEvidence = keep.Note.Evidence.Intersect(fold.Note.Evidence, StringComparer.OrdinalIgnoreCase).ToArray();
        var sameTask = keep.Note.Task != null && keep.Note.Task == fold.Note.Task;
        var strong = duplicate ||
            intersection >= 2 && (jaccard >= 0.30 || contain >= 0.55) ||
            intersection >= 1 && minimum <= 2 && contain >= 0.80;
        var related = (sameTask || sharedEvidence.Length > 0) &&
            intersection >= 1 && (jaccard >= 0.15 || contain >= 0.30);
        if (!strong && !related) return new(false, false, "");

        var keepNumbers = Numbers(keepText);
        var foldNumbers = Numbers(foldText);
        var numberConflict = keepNumbers.Count > 0 && foldNumbers.Count > 0 && !keepNumbers.SetEquals(foldNumbers);
        var negationConflict = Negated(keepText) != Negated(foldText);
        var parts = new List<string>
        {
            duplicate ? "Duplicate wording" : $"Similar text {(int)Math.Round(Math.Max(jaccard, contain) * 100)}%"
        };
        if (sameTask) parts.Add($"same task {keep.Note.Task!.Source} {keep.Note.Task.Id}");
        if (sharedEvidence.Length > 0) parts.Add("shared evidence " + string.Join(", ", sharedEvidence));
        if (keepTokens.Any(t => t.StartsWith("g:", StringComparison.Ordinal) && foldTokens.Contains(t)))
            parts.Add("domain synonym match");
        if (negationConflict) parts.Add("Conflict: negation differs");
        if (numberConflict)
            parts.Add("Conflict: numbers differ (" +
                string.Join(", ", keepNumbers.OrderBy(x => x, StringComparer.Ordinal)) + " vs " +
                string.Join(", ", foldNumbers.OrderBy(x => x, StringComparer.Ordinal)) + ")");
        return new(true, numberConflict || negationConflict, string.Join(" · ", parts));
    }

    private static int StateRank(string state) => state switch
    {
        "Approved" => 0,
        "Review" => 1,
        "Daily" => 2,
        _ => 3
    };

    private static int CompareEntries(MemoryEntry left, MemoryEntry right)
    {
        var rank = StateRank(left.State).CompareTo(StateRank(right.State));
        if (rank != 0) return rank;
        var time = right.Received.CompareTo(left.Received);
        if (time != 0) return time;
        return string.CompareOrdinal(left.Note.RequestId, right.Note.RequestId);
    }

    public static List<ConsolidationCandidate> FindCandidates(MemorySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var blocked = snapshot.Entries
            .Where(e => e.Note.Supersedes != null && e.State is not ("Rejected" or "Excluded" or "Superseded"))
            .Select(e => e.Note.Supersedes!)
            .ToHashSet(StringComparer.Ordinal);
        var active = snapshot.Entries
            .Where(e => (e.State is "Daily" or "Review" or "Approved") &&
                e.Note.Supersedes == null && !blocked.Contains(e.Note.RequestId))
            .ToList();
        active.Sort(CompareEntries);
        var result = new List<ConsolidationCandidate>();
        for (var i = 0; i < active.Count; i++)
        for (var j = i + 1; j < active.Count; j++)
        {
            var keep = active[i];
            var fold = active[j];
            if (keep.Note.RequestId == fold.Note.RequestId) continue;
            if (keep.Note.Scope != fold.Note.Scope) continue;
            if (keep.Note.Task != fold.Note.Task) continue;
            var match = Analyze(keep, fold);
            if (match.Match) result.Add(new ConsolidationCandidate(keep, fold, match.Reason));
        }
        return result;
    }

    public MemorySnapshot Consolidate(ProjectInfo project, string ws, ConsolidationCandidate candidate, string mergedText)
    {
        lock (_gate)
        {
            ArgumentNullException.ThrowIfNull(project);
            if (candidate?.Keep is null || candidate.Fold is null)
                throw new IOException("Invalid consolidation candidate.");
            if (!Safe(mergedText, 600))
                throw new IOException("Enter a short merged statement without secrets.");
            var merged = mergedText.Trim();
            var folder = Folder(project, ws);
            var scope = new MemoryScope(project.Name, ws);
            var options = Load(CollaborationPaths.Child(folder, "options.json"), new MemoryOptions(project.Path));
            if (!options.Enabled) throw new IOException("Connection disabled.");
            var data = CollaborationPaths.Child(folder, "ledger.json");
            var ledger = Load(data, new Ledger());
            var keep = candidate.Keep;
            var fold = candidate.Fold;
            if (!ValidId(keep.Note.RequestId) || !ValidId(fold.Note.RequestId) ||
                keep.Note.RequestId == fold.Note.RequestId)
                throw new IOException("Invalid consolidation candidate.");
            if (keep.Note.Scope != scope || fold.Note.Scope != scope)
                throw new IOException("Out-of-scope memory.");
            if (keep.Note.Supersedes != null || fold.Note.Supersedes != null)
                throw new IOException("Explicit corrections cannot be consolidated.");
            if (keep.Note.Task != fold.Note.Task)
                throw new IOException("Cannot consolidate different tasks.");
            var targeted = ledger.Entries.Any(e =>
                e.Note.RequestId != keep.Note.RequestId && e.Note.RequestId != fold.Note.RequestId &&
                e.Note.Supersedes is { } supersedes &&
                (supersedes == keep.Note.RequestId || supersedes == fold.Note.RequestId) &&
                e.State is not ("Rejected" or "Excluded" or "Superseded"));
            if (targeted) throw new IOException("Memory is targeted by an explicit correction.");

            var mergeId = "consolidate-" +
                TaskRow.Hash($"{keep.Note.RequestId}|{keep.Version}|{fold.Note.RequestId}|{fold.Version}")[..32];
            var existing = ledger.Entries.FirstOrDefault(e => e.Note.RequestId == mergeId);
            if (existing != null)
            {
                if (existing.State != "Approved")
                    throw new IOException("Closed record.");
                if (existing.Text != merged)
                    throw new IOException("Already consolidated with different text.");
                var existingKeep = ledger.Entries.FirstOrDefault(e => e.Note.RequestId == keep.Note.RequestId);
                var existingFold = ledger.Entries.FirstOrDefault(e => e.Note.RequestId == fold.Note.RequestId);
                if (existingKeep == null || existingFold == null ||
                    existingKeep.State != "Superseded" || existingFold.State != "Superseded" ||
                    existingKeep.Version != keep.Version + 1 ||
                    existingFold.Version != fold.Version + 1)
                    throw new IOException("Consolidation state changed.");
                Wake();
                return Refresh(project, ws);
            }
            if (ledger.History.Any(e => e.Note.RequestId == mergeId) || ledger.Receipts.ContainsKey(mergeId))
                throw new IOException("Closed record.");

            var keepIndex = ledger.Entries.FindIndex(e => e.Note.RequestId == keep.Note.RequestId);
            var foldIndex = ledger.Entries.FindIndex(e => e.Note.RequestId == fold.Note.RequestId);
            if (keepIndex < 0 || foldIndex < 0)
                throw new IOException("Memory changed. Refresh before consolidating.");
            var keepLive = ledger.Entries[keepIndex];
            var foldLive = ledger.Entries[foldIndex];
            if (keepLive.Version != keep.Version || foldLive.Version != fold.Version)
                throw new IOException("Memory changed. Refresh before consolidating.");
            if (keepLive.State is not ("Daily" or "Review" or "Approved") ||
                foldLive.State is not ("Daily" or "Review" or "Approved"))
                throw new IOException("Closed or stale record.");
            if (keepLive.Note.Scope != scope || foldLive.Note.Scope != scope)
                throw new IOException("Out-of-scope memory.");
            if (keepLive.Note.Supersedes != null || foldLive.Note.Supersedes != null)
                throw new IOException("Explicit corrections cannot be consolidated.");
            if (keepLive.Note.Task != foldLive.Note.Task)
                throw new IOException("Cannot consolidate different tasks.");
            if (Analyze(keepLive, foldLive).Conflict)
                throw new IOException("Conflicting statements cannot be consolidated.");

            string[] keepEvidence, foldEvidence;
            try
            {
                keepEvidence = Check(keepLive.Note, scope, options.AllRoots());
                foldEvidence = Check(foldLive.Note, scope, options.AllRoots());
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
            {
                throw new IOException("Record or evidence changed. Refresh before consolidating.", ex);
            }
            if (keepEvidence.Contains("missing") || !keepEvidence.SequenceEqual(keepLive.EvidenceVersions) ||
                foldEvidence.Contains("missing") || !foldEvidence.SequenceEqual(foldLive.EvidenceVersions))
                throw new IOException("Evidence changed. Refresh before consolidating.");

            var evidence = keepLive.Note.Evidence.Concat(foldLive.Note.Evidence)
                .Distinct(StringComparer.Ordinal).Take(8).ToArray();
            var note = new MemoryEvent(1, mergeId, "handoff", keepLive.Note.Source, scope, merged,
                keepLive.Note.Verification == "verified" && foldLive.Note.Verification == "verified"
                    ? "verified" : "reported",
                evidence, null, keepLive.Note.Task);
            string[] mergedEvidence;
            try { mergedEvidence = Check(note, scope, options.AllRoots()); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
            {
                throw new IOException("Invalid consolidated record.", ex);
            }
            if (mergedEvidence.Contains("missing"))
                throw new IOException("Evidence changed. Refresh before consolidating.");

            var category = keepLive.Category ?? foldLive.Category ?? "Fact";
            ledger.History.Add(keepLive);
            ledger.History.Add(foldLive);
            ledger.Entries[keepIndex] = keepLive with { State = "Superseded", Version = keepLive.Version + 1 };
            ledger.Entries[foldIndex] = foldLive with { State = "Superseded", Version = foldLive.Version + 1 };
            ledger.Entries.Add(new MemoryEntry(note, DateTimeOffset.Now, "Approved", 1, mergedEvidence, category));
            Store(data, ledger);
            Wake();
            return Refresh(project, ws);
        }
    }
}
