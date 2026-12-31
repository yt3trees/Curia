using System.Net.Http;
using System.Text;
using Curia.Models;
using Ical.Net;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;

namespace Curia.Services;

/// <summary>
/// ICS (iCalendar) URL からカレンダーイベントを取得するサービス。
/// 新しい Outlook / Google Calendar など COM 非対応環境向けの代替手段。
/// </summary>
public class IcsCalendarService
{
    private static readonly HttpClient _http = new()
    {
        Timeout = TimeSpan.FromSeconds(60),
    };

    // ICS コンテンツキャッシュ (URL 単位、TTL 10分)
    private string? _cachedUrl;
    private string? _cachedContent;
    private DateTime _cachedAt = DateTime.MinValue;
    private const int CacheTtlSeconds = 600;

    /// <summary>
    /// 指定 URL の ICS を取得し、weekStart の週に重なるイベントを返す。
    /// 直近 10 分以内に同じ URL を取得済みの場合はキャッシュを利用する。
    /// 失敗時は空リストを返す (例外をスローしない)。
    /// </summary>
    public async Task<IReadOnlyList<OutlookEvent>> GetEventsForWeekAsync(
        string icsUrl, DateTime weekStart)
    {
        try
        {
            string icsContent;
            if (_cachedContent != null
                && _cachedUrl == icsUrl
                && (DateTime.Now - _cachedAt).TotalSeconds < CacheTtlSeconds)
            {
                icsContent = _cachedContent;
            }
            else
            {
                var bytes = await _http.GetByteArrayAsync(icsUrl);
                icsContent = DecodeIcsBytes(bytes);
                _cachedUrl     = icsUrl;
                _cachedContent = icsContent;
                _cachedAt      = DateTime.Now;
            }
            return ParseWeekEvents(icsContent, weekStart);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[IcsCalendarService] {ex.Message}");
            throw; // SettingsViewModel の TestIcs でエラー表示するため伝搬
        }
    }

    /// <summary>キャッシュを強制破棄する (設定変更時などに呼ぶ)。</summary>
    public void InvalidateCache()
    {
        _cachedUrl     = null;
        _cachedContent = null;
        _cachedAt      = DateTime.MinValue;
    }

    /// <summary>
    /// BOM を優先して実際のバイト列からエンコーディングを判定する。
    /// HttpClient の charset 自動判定 (レスポンスヘッダー依存) は実際の内容と食い違うことがあり、
    /// UTF-16 で配信された ICS を UTF-8 として読むと文字化けして Ical.Net のパースが失敗するため。
    /// </summary>
    private static string DecodeIcsBytes(byte[] bytes)
    {
        string text;
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        else if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            text = Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        else if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            text = Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        else
        {
            try
            {
                var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
                text = strictUtf8.GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                // BOM なしで UTF-8 として不正な場合、Exchange 系配信で見られる UTF-16 なしBOM を疑って再試行
                text = Encoding.Unicode.GetString(bytes);
            }
        }

        return SanitizeInvalidEscapes(StripInvalidControlChars(UnfoldLines(text)));
    }

    /// <summary>
    /// RFC 5545 の折り返し (CRLF + 単一の SPACE/TAB) をあらかじめ解除する。
    /// エスケープ (\n など) の途中で折り返されるケースがあるため、SanitizeInvalidEscapes より前に行う必要がある。
    /// </summary>
    private static string UnfoldLines(string text)
        => System.Text.RegularExpressions.Regex.Replace(text, "\r\n[ \t]|\n[ \t]", "");

    /// <summary>
    /// RFC 5545 は TAB/CR/LF 以外の C0 制御文字 (0x00-0x1F の一部) を許可しない。
    /// 実際の Exchange/Teams 配信では、元データの破損によりこうした生の制御文字が
    /// DESCRIPTION などの値に混入することがあり、Ical.Net のパースが失敗する原因になる。
    /// </summary>
    private static string StripInvalidControlChars(string text)
        => System.Text.RegularExpressions.Regex.Replace(text, "[\\x00-\\x08\\x0B\\x0C\\x0E-\\x1F]", "");

    /// <summary>
    /// RFC 5545 上有効なエスケープは \\ \; \, \N \n のみ。
    /// Microsoft/Teams 系の ICS 配信では、元データの破損 (絵文字や特殊記号が U+FFFD 等に潰れる)
    /// によって "\(" のような不正なエスケープが混入することがあり、Ical.Net はそのプロパティ行の
    /// パースに失敗して該当週の全イベント取得が失敗してしまう。孤立したバックスラッシュを二重化して
    /// リテラルなバックスラッシュとして扱われるようにし、他の正常なイベントの取得を壊さないようにする。
    /// 折り返し解除後の文字列に対して呼び出すこと。
    /// </summary>
    private static string SanitizeInvalidEscapes(string text)
    {
        var sb = new StringBuilder(text.Length + 16);
        for (int i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\\' && i + 1 < text.Length)
            {
                var next = text[i + 1];
                if (next is '\\' or ';' or ',' or 'N' or 'n')
                {
                    sb.Append(c).Append(next);
                    i++;
                    continue;
                }
                sb.Append('\\').Append('\\');
                continue;
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    internal static IReadOnlyList<OutlookEvent> ParseWeekEvents(
        string icsContent, DateTime weekStart)
    {
        var weekEnd  = weekStart.AddDays(7);
        var calendar = Calendar.Load(icsContent);
        var events   = new List<OutlookEvent>();
        if (calendar == null) return events.AsReadOnly();

        // RECURRENCE-ID による単回変更・キャンセルの元時刻を控えておき、
        // Ical.Net が独自 TZID 差などでマスター側の同回を抑制できなかった場合の二重表示を防ぐ。
        var overriddenKeys = new HashSet<(string Uid, DateTime UtcStart)>();
        foreach (var vEvent in calendar.Events)
        {
            if (vEvent.RecurrenceId != null && !string.IsNullOrEmpty(vEvent.Uid))
            {
                overriddenKeys.Add((vEvent.Uid, ToLocal(vEvent.RecurrenceId, calendar).ToUniversalTime()));
            }
        }

        // タイムゾーン差（最大 ±14h）および週境界跨ぎを取りこぼさないよう前後 1 日パディングする。
        var paddedStart = weekStart.AddDays(-1);
        var paddedEnd   = weekEnd.AddDays(1);
        var rangeStart  = new CalDateTime(paddedStart.Year, paddedStart.Month, paddedStart.Day, 0, 0, 0);
        var rangeEnd    = new CalDateTime(paddedEnd.Year, paddedEnd.Month, paddedEnd.Day, 0, 0, 0);

        var seenKeys = new HashSet<(string Uid, DateTime Start, DateTime End)>();

        try
        {
            var occurrences = calendar.GetOccurrences(rangeStart).TakeWhileBefore(rangeEnd);
            foreach (var occ in occurrences)
            {
                if (occ.Source is not CalendarEvent vEvent || vEvent.DtStart == null) continue;
                if (string.Equals(vEvent.Status, "CANCELLED", StringComparison.OrdinalIgnoreCase)) continue;
                if (occ.Period?.StartTime == null) continue;

                var start = ToLocal(occ.Period.StartTime, calendar);
                if (vEvent.RecurrenceId == null
                    && !string.IsNullOrEmpty(vEvent.Uid)
                    && overriddenKeys.Contains((vEvent.Uid, start.ToUniversalTime())))
                    continue;

                bool isAllDay = !vEvent.DtStart.HasTime;
                // Ical.Net 5 の Period.EndTime は長さで表された回では null になるので、計算済みの終了時刻を使う
                var end = occ.Period.EffectiveEndTime is { } endTime ? ToLocal(endTime, calendar) : start;
                if (end <= start) end = isAllDay ? start.AddDays(1) : start.AddHours(1);

                // 週と重なるか（複数日イベントや週跨ぎ予定を保持）
                if (start >= weekEnd || end <= weekStart) continue;

                if (!string.IsNullOrEmpty(vEvent.Uid) && !seenKeys.Add((vEvent.Uid, start, end)))
                    continue;

                AddEvent(events, vEvent, start, end, isAllDay);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[IcsCalendarService] GetOccurrences failed: {ex.Message}");
        }

        return events.AsReadOnly();
    }

    private static void AddEvent(
        List<OutlookEvent> result,
        CalendarEvent vEvent,
        DateTime start, DateTime end, bool isAllDay)
    {
        string? body = vEvent.Description;
        if (body?.Length > 4000) body = body[..4000];

        var ev = new OutlookEvent
        {
            EntryId      = $"{vEvent.Uid}_{start:yyyyMMddHHmm}",
            Subject      = vEvent.Summary ?? "(No title)",
            Start        = start,
            End          = end,
            IsAllDay     = isAllDay,
            Location     = string.IsNullOrWhiteSpace(vEvent.Location) ? null : vEvent.Location,
            CalendarName = "ICS",
            Body         = string.IsNullOrWhiteSpace(body) ? null : body,
        };
        var link = CalendarLinkService.TryExtractAsanaLink(body);
        if (link.HasValue) ev.LinkedAsanaGid = link.Value.Gid;
        result.Add(ev);
    }

    private static DateTime ToLocal(CalDateTime icalDt, Calendar? calendar)
    {
        var dt = icalDt.Value;
        if (!icalDt.HasTime)
            return DateTime.SpecifyKind(dt.Date, DateTimeKind.Local);

        if (icalDt.IsUtc)
            return DateTime.SpecifyKind(dt, DateTimeKind.Utc).ToLocalTime();

        // TZID 付きの場合は TimeZoneInfo → IANA 変換 → VTIMEZONE オフセットの順で解決
        if (!string.IsNullOrEmpty(icalDt.TzId))
        {
            if (TimeZoneInfo.TryFindSystemTimeZoneById(icalDt.TzId, out var tz)
                || TimeZoneInfo.TryFindSystemTimeZoneById(IanaToWindows(icalDt.TzId), out tz))
            {
                try
                {
                    return TimeZoneInfo.ConvertTimeToUtc(
                        DateTime.SpecifyKind(dt, DateTimeKind.Unspecified), tz).ToLocalTime();
                }
                catch { /* 無効な現地時刻(DSTギャップ等)は次候補へ */ }
            }

            var vtzOffset = TryResolveVTimeZoneOffset(icalDt.TzId, dt, calendar);
            if (vtzOffset.HasValue)
                return DateTime.SpecifyKind(dt - vtzOffset.Value, DateTimeKind.Utc).ToLocalTime();
        }

        return DateTime.SpecifyKind(dt, DateTimeKind.Local);
    }

    private static TimeSpan? TryResolveVTimeZoneOffset(string tzId, DateTime dt, Calendar? calendar)
    {
        if (calendar?.TimeZones == null || calendar.TimeZones.Count == 0)
            return null;

        var vtz = calendar.TimeZones.FirstOrDefault(
            t => string.Equals(t.TzId, tzId, StringComparison.OrdinalIgnoreCase));
        if (vtz == null)
            return null;

        DateTime? bestStart = null;
        TimeSpan? bestOffset = null;

        foreach (var info in vtz.TimeZoneInfos)
        {
            if (info.OffsetTo == null || info.Start == null)
                continue;

            var ruleStart = info.Start.Value;
            if (ruleStart > dt)
                continue;

            DateTime candidate = ruleStart;
            if (info.RecurrenceRules != null && info.RecurrenceRules.Count > 0)
            {
                try
                {
                    var searchStartYear = Math.Max(ruleStart.Year, dt.Year - 1);
                    var searchStart = new CalDateTime(searchStartYear, 1, 1, 0, 0, 0);
                    var searchEnd = new CalDateTime(dt.AddSeconds(1));
                    var lastOcc = info.GetOccurrences(searchStart)
                        .TakeWhileBefore(searchEnd)
                        .LastOrDefault(o => o.Period?.StartTime != null && o.Period.StartTime.Value <= dt);
                    if (lastOcc?.Period?.StartTime != null)
                        candidate = lastOcc.Period.StartTime.Value;
                }
                catch
                {
                    // フォールバックとして ruleStart を使用
                }
            }

            if (bestStart == null || candidate > bestStart.Value)
            {
                bestStart = candidate;
                bestOffset = info.OffsetTo.Offset;
            }
        }

        return bestOffset;
    }

    /// <summary>代表的な IANA タイムゾーン名を Windows タイムゾーン ID に変換する。</summary>
    private static string IanaToWindows(string ianaId) => ianaId switch
    {
        "Asia/Tokyo"       => "Tokyo Standard Time",
        "America/New_York" => "Eastern Standard Time",
        "America/Chicago"  => "Central Standard Time",
        "America/Denver"   => "Mountain Standard Time",
        "America/Los_Angeles" => "Pacific Standard Time",
        "Europe/London"    => "GMT Standard Time",
        "Europe/Paris"     => "W. Europe Standard Time",
        "UTC"              => "UTC",
        _                  => ianaId,
    };
}
