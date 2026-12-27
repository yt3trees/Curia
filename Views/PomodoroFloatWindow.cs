using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Wpf.Ui.Controls;
using Curia.Services;
using Curia.Views.Controls;

namespace Curia.Views;

/// <summary>ポモドーロ実行中に画面右下へ常時表示するミニフロートウィンドウ。</summary>
public class PomodoroFloatWindow : Window
{
    private readonly PomodoroService _service;
    private readonly System.Windows.Controls.TextBlock _timerText = DialogParts.Text("25:00");
    private readonly System.Windows.Controls.TextBlock _nameText = DialogParts.Text("", "AppSubtext0");
    private readonly SymbolIcon _pauseIcon;
    private readonly Wpf.Ui.Controls.Button _pauseButton;

    /// <summary>中止ボタン押下時に呼ばれるコールバック (DashboardPage が処理)。</summary>
    public Action? OnStopRequested { get; set; }

    public PomodoroFloatWindow(PomodoroService service)
    {
        _service = service;

        Title              = "Focus session";
        WindowStyle        = WindowStyle.None;
        ResizeMode         = ResizeMode.NoResize;
        SizeToContent      = SizeToContent.WidthAndHeight;
        MinHeight          = 0;
        MinWidth           = 0;
        AllowsTransparency = true;
        Background         = System.Windows.Media.Brushes.Transparent;
        Topmost            = true;
        ShowInTaskbar      = false;
        UseLayoutRounding  = true;
        if (Application.Current.MainWindow is { } main) FontFamily = main.FontFamily;

        _timerText.FontSize = 17;
        _timerText.LineHeight = 24;
        _timerText.FontWeight = FontWeights.SemiBold;
        System.Windows.Documents.Typography.SetNumeralAlignment(_timerText, FontNumeralAlignment.Tabular);
        _nameText.MaxWidth = 160;
        _nameText.TextWrapping = TextWrapping.NoWrap;
        _nameText.TextTrimming = TextTrimming.CharacterEllipsis;
        ShowName();

        _pauseButton = DialogParts.IconButton(SymbolRegular.Pause20, "Pause");
        _pauseIcon = (SymbolIcon)_pauseButton.Content;
        _pauseButton.Click += (_, _) => OnPauseClick();
        var stopButton = DialogParts.IconButton(SymbolRegular.Stop20, "Stop session");
        stopButton.Click += (_, _) => OnStopRequested?.Invoke();
        var hideButton = DialogParts.IconButton(SymbolRegular.Subtract20, "Hide. Select the timer in the toolbar to show it again");
        hideButton.Click += (_, _) => Hide();

        foreach (var text in new[] { _timerText, _nameText })
        {
            text.VerticalAlignment = VerticalAlignment.Center;
            text.Margin = new Thickness(0, 0, 12, 0);
        }
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { _timerText, _nameText, _pauseButton, stopButton, hideButton },
        };
        var card = new Border
        {
            Child           = row,
            CornerRadius    = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding         = new Thickness(16, 8, 8, 8),
        };
        card.SetResourceReference(Border.BackgroundProperty, "color.float");
        card.SetResourceReference(Border.BorderBrushProperty, "AppBorderSubtle");
        // ボタンは押下を自分で処理するので、ここに来るのは時間や名前をつかんだときだけ
        card.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        };

        Content = card;
        Loaded  += (_, _) => PositionBottomRight();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Hide(); };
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
        _pauseButton.Visibility = state == PomodoroState.Break ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowName()
    {
        _nameText.Text = _service.State == PomodoroState.Break
            ? "Break"
            : _service.CurrentSession?.TaskTitle ?? _service.CurrentSession?.ProjectName ?? "";
        _nameText.ToolTip = _nameText.Text;
    }

    private void SetPauseButton(bool isPaused)
    {
        var name = isPaused ? "Resume" : "Pause";
        _pauseIcon.Symbol = isPaused ? SymbolRegular.Play20 : SymbolRegular.Pause20;
        _pauseButton.ToolTip = name;
        DialogParts.Named(_pauseButton, name);
    }

    private void PositionBottomRight()
    {
        var screen = System.Windows.Forms.Screen.PrimaryScreen;
        if (screen == null) return;
        var dpi      = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        var workArea = screen.WorkingArea;
        Left = workArea.Right  / dpi.DpiScaleX - ActualWidth  - 16;
        Top  = workArea.Bottom / dpi.DpiScaleY - ActualHeight - 16;
    }
}
