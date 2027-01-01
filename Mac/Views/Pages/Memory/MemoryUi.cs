using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data.Converters;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Curia.Models;
using FluentIcons.Common;

namespace Curia.Mac.Views.Pages;

/// <summary>Memory ページの添付プロパティ (状態ごとの文言、選択の表示)。</summary>
public static class MemoryUi
{
    /// <summary>文字列のキーを指定して TextBlock の文にする。言語を切り替えると追従する。</summary>
    public static readonly AttachedProperty<string?> TextKeyProperty =
        AvaloniaProperty.RegisterAttached<Control, TextBlock, string?>("TextKey");
    public static readonly AttachedProperty<string?> TipKeyProperty =
        AvaloniaProperty.RegisterAttached<Control, Control, string?>("TipKey");
    /// <summary>切り替えボタンの選択。押しても ViewModel の値と違う表示にならないようにする。</summary>
    public static readonly AttachedProperty<bool?> CheckedProperty =
        AvaloniaProperty.RegisterAttached<Control, ToggleButton, bool?>("Checked");

    private static readonly AttachedProperty<IDisposable?> TextBindingProperty =
        AvaloniaProperty.RegisterAttached<Control, Control, IDisposable?>("TextBinding");
    private static readonly AttachedProperty<IDisposable?> TipBindingProperty =
        AvaloniaProperty.RegisterAttached<Control, Control, IDisposable?>("TipBinding");

    static MemoryUi()
    {
        TextKeyProperty.Changed.AddClassHandler<TextBlock>((block, e) =>
        {
            block.GetValue(TextBindingProperty)?.Dispose();
            block.SetValue(TextBindingProperty, e.NewValue is string key
                ? block.Bind(TextBlock.TextProperty, block.GetResourceObservable(key)) : null);
            if (e.NewValue == null) block.Text = "";
        });
        TipKeyProperty.Changed.AddClassHandler<Control>((control, e) =>
        {
            control.GetValue(TipBindingProperty)?.Dispose();
            control.SetValue(TipBindingProperty, e.NewValue is string key
                ? control.Bind(ToolTip.TipProperty, control.GetResourceObservable(key)) : null);
        });
        CheckedProperty.Changed.AddClassHandler<ToggleButton>((button, e) =>
        {
            button.Click -= Restore;
            button.Click += Restore;
            button.SetCurrentValue(ToggleButton.IsCheckedProperty, e.NewValue as bool?);
        });
    }

    // Click は Command より先に来るので、後で戻す
    private static void Restore(object? sender, RoutedEventArgs e)
    {
        var button = (ToggleButton)sender!;
        Dispatcher.UIThread.Post(() => button.SetCurrentValue(ToggleButton.IsCheckedProperty, GetChecked(button)));
    }

    public static string? GetTextKey(TextBlock block) => block.GetValue(TextKeyProperty);
    public static void SetTextKey(TextBlock block, string? value) => block.SetValue(TextKeyProperty, value);
    public static string? GetTipKey(Control control) => control.GetValue(TipKeyProperty);
    public static void SetTipKey(Control control, string? value) => control.SetValue(TipKeyProperty, value);
    public static bool? GetChecked(ToggleButton button) => button.GetValue(CheckedProperty);
    public static void SetChecked(ToggleButton button, bool? value) => button.SetValue(CheckedProperty, value);
}

/// <summary>保存されている英語の値を、表示用のキーやアイコンにする。</summary>
public static class MemoryConverters
{
    public static readonly IValueConverter StateKey =
        new FuncValueConverter<string?, string?>(s => s is null ? null : "Str_Memory_EntryState" + s);
    public static readonly IValueConverter StateTipKey =
        new FuncValueConverter<string?, string?>(s => s is null ? null : $"Str_Memory_EntryState{s}Desc");
    public static readonly IValueConverter StateSymbol = new FuncValueConverter<string?, Symbol>(s => s switch
    {
        "Review" => Symbol.Eye,
        "Stale" => Symbol.Warning,
        "Approved" => Symbol.CheckmarkCircle,
        "Excluded" => Symbol.SubtractCircle,
        "Rejected" => Symbol.DismissCircle,
        "Superseded" => Symbol.ArrowSwap,
        _ => Symbol.ArrowDownload,
    });
    public static readonly IValueConverter DeliveryKey = new FuncValueConverter<MemoryEntry?, string?>(e => e is null ? null
        : e.IsDelivered ? "Str_Memory_DeliveryYes"
        : e.IsHeldByAi ? "Str_Memory_DeliveryHeldByAi"
        : e.Held ? "Str_Memory_DeliveryHeld"
        : "Str_Memory_DeliveryNo");
    public static readonly IValueConverter DeliveryReasonKey = new FuncValueConverter<MemoryEntry?, string?>(e => e is null ? null
        : e.IsHeldByAi ? "Str_Memory_DeliveryDescHeldByAi"
        : e.Delivery.Length == 0 ? null
        : "Str_Memory_DeliveryDesc" + e.Delivery);
    public static readonly IValueConverter SourceName = new FuncValueConverter<string?, string?>(s => s switch
    {
        "claude_code" => "Claude Code",
        "copilot" => "Copilot",
        "copilot_cli" => "Copilot CLI",
        "copilot_chat" => "Copilot Chat",
        "codex_cli" => "Codex CLI",
        "antigravity" => "Antigravity",
        _ => s,
    });
    public static readonly IValueConverter VerificationKey = new FuncValueConverter<string?, string?>(v =>
        string.IsNullOrEmpty(v) ? null : "Str_Memory_Verification" + char.ToUpperInvariant(v[0]) + v[1..]);
    // "Sync pending" → Str_Memory_ProposalStateSyncPending
    public static readonly IValueConverter ProposalStateKey = new FuncValueConverter<string?, string?>(s => s is null ? null
        : "Str_Memory_ProposalState" + string.Concat(s.Split(' ').Select(w => char.ToUpperInvariant(w[0]) + w[1..])));
}
