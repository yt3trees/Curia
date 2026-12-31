using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data.Converters;
using Curia.Models;
using FluentIcons.Common;

namespace Curia.Mac.Views.Pages;

/// <summary>ログの種類で行のテンプレートを選ぶ (AsanaSync 専用)。</summary>
public class AsanaSyncLogTemplateSelector : IDataTemplate
{
    public IDataTemplate? Separator { get; set; }
    public IDataTemplate? Header { get; set; }
    public IDataTemplate? Step { get; set; }
    public IDataTemplate? Section { get; set; }
    public IDataTemplate? Empty { get; set; }
    public IDataTemplate? Default { get; set; }

    public bool Match(object? data) => data is SyncLogEntry;

    public Control? Build(object? param)
    {
        var template = (param as SyncLogEntry)?.Kind switch
        {
            SyncLogEntryKind.Separator => Separator,
            SyncLogEntryKind.Header => Header,
            SyncLogEntryKind.Step => Step,
            SyncLogEntryKind.Section => Section,
            SyncLogEntryKind.Empty => Empty,
            _ => Default,
        };
        return (template ?? Default)?.Build(param);
    }
}

/// <summary>SyncLogEntryKind をアイコンに変換する。</summary>
public class AsanaSyncLogIconConverter : IValueConverter
{
    public static readonly IValueConverter HasIcon =
        new FuncValueConverter<SyncLogEntryKind, bool>(kind => IconFor(kind) != null);

    private static Symbol? IconFor(SyncLogEntryKind kind) => kind switch
    {
        SyncLogEntryKind.Found => Symbol.Checkmark,
        SyncLogEntryKind.Fetching => Symbol.ArrowDown,
        SyncLogEntryKind.FetchResult => Symbol.ArrowRight,
        SyncLogEntryKind.Output => Symbol.Document,
        SyncLogEntryKind.Done => Symbol.CheckmarkCircle,
        SyncLogEntryKind.Error => Symbol.ErrorCircle,
        SyncLogEntryKind.Skipped => Symbol.Subtract,
        _ => null,
    };

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => (value is SyncLogEntryKind kind ? IconFor(kind) : null) ?? Symbol.Checkmark;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>SyncLogEntryKind を左インデントに変換する。</summary>
public class AsanaSyncLogMarginConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => new Thickness(value switch
        {
            SyncLogEntryKind.Found or SyncLogEntryKind.Output or SyncLogEntryKind.Skipped => 8,
            SyncLogEntryKind.Fetching => 16,
            SyncLogEntryKind.FetchResult => 24,
            _ => 0,
        }, 0, 0, 0);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
