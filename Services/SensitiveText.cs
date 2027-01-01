using System.Text.RegularExpressions;

namespace Curia.Services;

/// <summary>
/// 長い文章 (作業票の本文、進捗の記録) 用の秘密情報の検出。短い引き継ぎ項目の Safe と違い、
/// 改行・URL・パス・メールアドレスは許し、「値らしいもの」があるときだけ拒否する。
/// </summary>
internal static class SensitiveText
{
    private static readonly Regex Secret = new(
        @"(?i)(?:BEGIN [A-Z ]*PRIVATE KEY" +
        // 「password: 必須」「token: string」のような説明は通し、数字を含む 8 文字以上の値だけを拒否する
        @"|(?:token|secret|password|passwd|api[_ -]?key)[""']?\s*[:=]\s*[""']?(?=[A-Za-z_\-+/=.!@#$%^&*]*\d)[A-Za-z0-9_\-+/=.!@#$%^&*]{8,}" +
        @"|bearer\s+(?=[A-Za-z._\-+/=]*\d)[A-Za-z0-9._\-+/=]{16,}" +
        @"|(?<![A-Za-z0-9])sk-(?=[a-z_-]*\d)[a-z0-9_-]{16,}" +
        @"|(?<![A-Za-z0-9])gh[pousr]_[a-z0-9]{20,}" +
        @"|github_pat_[a-z0-9_]{20,}" +
        @"|(?<![A-Za-z0-9])AKIA[0-9A-Z]{16}" +
        @"|(?<![A-Za-z0-9])xox[abprs]-[a-z0-9-]{10,})",
        RegexOptions.Compiled);

    public static bool ContainsSecret(string? text) => text != null && Secret.IsMatch(text);
}
