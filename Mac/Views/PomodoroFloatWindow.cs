using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Messaging;
using Curia.Helpers;
using Curia.Mac.Views.Controls;
using Curia.Models;
using Curia.Services;
using FluentIcons.Avalonia;
using FluentIcons.Common;

namespace Curia.Mac.Views;

/// <summary>ポモドーロ実行中に画面右下へ常時表示するミニフロートウィンドウ。</summary>
public class PomodoroFloatWindow : Window
{
    private readonly PomodoroService _service;
    private readonly TextBlock _timerText = DialogParts.Text("25:00");
    private readonly TextBlock _nameText = DialogParts.Text("", "AppSubtext0");
    private readonly SymbolIcon _pauseIcon;
    private readonly Button _pauseButton;
    private readonly Button _stopButton;
    private readonly Button _hideButton;

    /// <summary>中止ボタン押下時に呼ばれるコールバック (DashboardPage が処理)。</summary>
    public Action? OnStopRequested { get; set; }

    public PomodoroFloatWindow(PomodoroService service)
    {
        _service = service;

        Title = Loc.Get("Str_PomodoroDlg_FloatTitle");
        WindowDecorations = WindowDecorations.None;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        MinHeight = 0;
        MinWidth = 0;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.Manual;

        _timerText.FontSize = 17;
        _timerText.LineHeight = 24;
        _timerText.FontWeight = FontWeight.SemiBold;
        _timerText.FontFeatures = [FontFeature.Parse("tnum")];
        _nameText.MaxWidth = 160;
        _nameText.TextWrapping = TextWrapping.NoWrap;
        _nameText.TextTrimming = TextTrimming.CharacterEllipsis;
        ShowName();

        _pauseButton = DialogParts.IconButton(Symbol.Pause, Loc.Get("Str_PomodoroDlg_Pause"));
        _pauseIcon = (SymbolIcon)_pauseButton.Content!;
        _pauseButton.Click += (_, _) => OnPauseClick();
        _stopButton = DialogParts.IconButton(Symbol.Stop, Loc.Get("Str_PomodoroDlg_StopSession"));
        _stopButton.Click += (_, _) => OnStopRequested?.Invoke();
        _hideButton = DialogParts.IconButton(Symbol.Subtract, Loc.Get("Str_PomodoroDlg_HideTooltip"));
        _hideButton.Click += (_, _) => Hide();

        foreach (var text in new[] { _timerText, _nameText })
        {
            text.VerticalAlignment = VerticalAlignment.Center;
            text.Margin = new Thickness(0, 0, 12, 0);
        }
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { _timerText, _nameText, _pauseButton, _stopButton, _hideButton },
        };
        var card = new Border
        {
            Child = row,
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16, 8, 8, 8),
        };
        card[!Border.BackgroundProperty] = card.GetResourceObservable("color.float").ToBinding();
        card[!Border.BorderBrushProperty] = card.GetResourceObservable("AppBorderSubtle").ToBinding();
        // ボタンは押下を自分で処理するので、ここに来るのは時間や名前をつかんだときだけ
        card.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
        };

        Content = card;
        Opened += OnFirstOpened;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Hide(); };
        WeakReferenceMessenger.Default.Register<LanguageChangedMessage>(this, (_, _) => RefreshLocalizedTexts());
        Closed += (_, _) => WeakReferenceMessenger.Default.Unregister<LanguageChangedMessage>(this);
    }

    private void RefreshLocalizedTexts()
    {
        Title = Loc.Get("Str_PomodoroDlg_FloatTitle");
        SetName(_stopButton, Loc.Get("Str_PomodoroDlg_StopSession"));
        SetName(_hideButton, Loc.Get("Str_PomodoroDlg_HideTooltip"));
        ShowName();
        SetPauseButton(isPaused: _service.State == PomodoroState.Paused);
    }

    private static void SetName(Button button, string name)
    {
        ToolTip.SetTip(button, name);
        DialogParts.Named(button, name);
    }

    private void OnPauseClick()
    {
        if (_service.State == PomodoroState.Running)
        {
            _service.Pause();
            SetPauseButton(isPaused: true);
        }
        else if (_service.State == PomodoroState.Paused)
        {
            _service.Resume();
            SetPauseButton(isPaused: false);
        }
    }

    public void UpdateDisplay(TimeSpan remaining, PomodoroState state)
    {
        _timerText.Text = $"{(int)remaining.TotalMinutes:D2}:{remaining.Seconds:D2}";
        if (state == PomodoroState.Paused) return;

        ShowName();
        SetPauseButton(isPaused: false);
        // 休憩は止められない
        _pauseButton.IsVisible = state != PomodoroState.Break;
    }

    private void ShowName()
    {
        _nameText.Text = _service.State == PomodoroState.Break
            ? Loc.Get("Str_PomodoroDlg_Break")
            : _service.CurrentSession?.TaskTitle ?? _service.CurrentSession?.ProjectName ?? "";
        ToolTip.SetTip(_nameText, _nameText.Text);
    }

    private void SetPauseButton(bool isPaused)
    {
        _pauseIcon.Symbol = isPaused ? Symbol.Play : Symbol.Pause;
        SetName(_pauseButton, Loc.Get(isPaused ? "Str_PomodoroDlg_Resume" : "Str_PomodoroDlg_Pause"));
    }

    // 隠してから出し直したときは、動かした先の位置のまま
    private void OnFirstOpened(object? sender, EventArgs e)
    {
        Opened -= OnFirstOpened;
        // 中身に合わせた大きさが決まってから置く
        Dispatcher.UIThread.Post(PositionBottomRight, DispatcherPriority.Background);
    }

    private void PositionBottomRight()
    {
        if (Screens.Primary is not { } screen) return;
        var area = screen.WorkingArea;
        var scale = DesktopScaling;
        Position = new PixelPoint(
            area.Right - (int)((Bounds.Width + 16) * scale),
            area.Bottom - (int)((Bounds.Height + 16) * scale));
    }
}
