using System.Reflection;

namespace Curia.Platform;

/// <summary>アプリ本体のバージョン。Core 自身のアセンブリではなく、起動した実行ファイルのものを返す。</summary>
public static class AppVersion
{
    public static Version? Current => (Assembly.GetEntryAssembly() ?? typeof(AppVersion).Assembly).GetName().Version;
}
