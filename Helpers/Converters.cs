using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Curia.Models;
using Wpf.Ui.Controls;
using MediaBrush = System.Windows.Media.Brush;
using MediaColor = System.Windows.Media.Color;

namespace Curia.Helpers;

/// <summary>bool を反転するコンバーター。IsEnabled="{Binding IsRunning, Converter={StaticResource InverseBoolConverter}}" で使用。</summary>
[ValueConversion(typeof(bool), typeof(bool))]
public class InverseBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is bool b && !b;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is bool b && !b;
}

/// <summary>bool (Dirty状態) を "Modified" または空文字に変換する。</summary>
[ValueConversion(typeof(bool), typeof(string))]
public class DirtyConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is bool b && b ? Loc.Get("Str_Common_Modified") : "";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

/// <summary>bool (ShowAllTasks) を "Show All" または "Show Top 10" に変換する。</summary>
[ValueConversion(typeof(bool), typeof(string))]
public class ShowAllLabelConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is bool b && b ? Loc.Get("Str_Common_ShowTop10") : Loc.Get("Str_Common_ShowAll");

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

/// <summary>bool の逆値を Visibility に変換する (false → Visible, true → Collapsed)。</summary>
[ValueConversion(typeof(bool), typeof(Visibility))]
public class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is bool b && b ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is Visibility v && v != Visibility.Visible;
}

/// <summary>bool (IsDirectory) を SymbolRegular アイコンに変換する。</summary>
public class DirIconConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool isDir = value is bool b && b;
        return isDir ? Wpf.Ui.Controls.SymbolRegular.Folder24 : Wpf.Ui.Controls.SymbolRegular.Document24;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

/// <summary>int が 0 より大きい場合に Visible、それ以外の場合に Collapsed を返す。</summary>
[ValueConversion(typeof(int), typeof(Visibility))]
public class IntToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => (value is int i && i > 0) != (parameter as string == "zero") ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

/// <summary>文字列が空のときだけ表示する (空の欄に重ねる案内)。</summary>
public class EmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => string.IsNullOrEmpty(value as string) ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

/// <summary>null または空文字列を Collapsed、それ以外を Visible に変換する。</summary>
public class NullOrEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => string.IsNullOrEmpty(value as string) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

/// <summary>SyncLogEntryKind をアイコンに変換する。Info は印なし。</summary>
public class SyncLogKindToIconConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value switch
        {
            SyncLogEntryKind.Found       => SymbolRegular.Checkmark16,
            SyncLogEntryKind.Fetching    => SymbolRegular.ArrowDown16,
            SyncLogEntryKind.FetchResult => SymbolRegular.ArrowRight16,
            SyncLogEntryKind.Output      => SymbolRegular.Document16,
            SyncLogEntryKind.Done        => SymbolRegular.CheckmarkCircle16,
            SyncLogEntryKind.Error       => SymbolRegular.ErrorCircle16,
            SyncLogEntryKind.Skipped     => SymbolRegular.Subtract16,
            _                            => SymbolRegular.Empty,
        };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

/// <summary>SyncLogEntryKind をアイコンの色に変換する。色を付けるのは終わりとエラーだけ。</summary>
public class SyncLogKindToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => Application.Current.TryFindResource(value switch
        {
            SyncLogEntryKind.Done  => "AppGreen",
            SyncLogEntryKind.Error => "AppRed",
            _                      => "AppSubtext0",
        }) ?? DependencyProperty.UnsetValue;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

/// <summary>SyncLogEntryKind を左インデント用 Thickness に変換する。</summary>
public class SyncLogKindToMarginConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not SyncLogEntryKind kind) return new Thickness(0);
        return kind switch
        {
            SyncLogEntryKind.Found       => new Thickness(8, 0, 0, 0),
            SyncLogEntryKind.Output      => new Thickness(8, 0, 0, 0),
            SyncLogEntryKind.Fetching    => new Thickness(16, 0, 0, 0),
            SyncLogEntryKind.FetchResult => new Thickness(24, 0, 0, 0),
            SyncLogEntryKind.Skipped     => new Thickness(8, 0, 0, 0),
            _                            => new Thickness(0),
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

/// <summary>SilenceSeverity をアイコンの Brush に変換する。high=AppRed, medium=AppYellow, low=AppOverlay0。</summary>
[ValueConversion(typeof(Models.SilenceSeverity), typeof(MediaBrush))]
public class SilenceSeverityToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is Models.SilenceSeverity s ? s switch
        {
            Models.SilenceSeverity.High   => ThemeBrush("AppRed"),
            Models.SilenceSeverity.Medium => ThemeBrush("AppYellow"),
            _                             => ThemeBrush("AppOverlay0"),
        } : ThemeBrush("AppOverlay0");

    private static object ThemeBrush(string key)
        => System.Windows.Application.Current?.TryFindResource(key) ?? DependencyProperty.UnsetValue;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

/// <summary>すべての値が true のときだけ true (MultiBinding 用)。</summary>
public class AllTrueConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        => values.All(v => v is true);

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>すべての値が true のときだけ Visible (MultiBinding 用)。</summary>
public class AllTrueToVisibilityConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        => values.All(v => v is true) ? Visibility.Visible : Visibility.Collapsed;

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
