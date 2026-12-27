using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Curia.Helpers;
using Wpf.Ui.Controls;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Curia.Views.Controls;

/// <summary>小窓の本文を C# で組むときの部品。大きさと色は共通スタイルに合わせる。</summary>
public static class DialogParts
{
    public static readonly System.Windows.Media.FontFamily Mono = new("JetBrains Mono, Cascadia Mono, Consolas");

    public static T Styled<T>(T element, string styleKey) where T : FrameworkElement
    {
        element.Style = (Style)Application.Current.FindResource(styleKey);
        return element;
    }

    public static T Named<T>(T element, string name) where T : UIElement
    {
        AutomationProperties.SetName(element, name);
        return element;
    }

    // ===== 文字とアイコン =====

    public static TextBlock Text(string text, string colorKey = "AppText")
    {
        var block = new TextBlock
        {
            Text = text, FontSize = 14, LineHeight = 20, TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, colorKey);
        return block;
    }

    public static TextBlock Heading(string text)
    {
        var block = Text(text);
        block.FontWeight = FontWeights.SemiBold;
        return block;
    }

    /// <summary>12 の補足。</summary>
    public static TextBlock Caption(string text, string colorKey = "AppSubtext0")
    {
        var block = Text(text, colorKey);
        block.FontSize = 12;
        block.LineHeight = 16;
        return block;
    }

    public static SymbolIcon Icon(SymbolRegular symbol, double size = 20, string colorKey = "AppSubtext0")
    {
        var icon = new SymbolIcon { Symbol = symbol, FontSize = size, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(IconElement.ForegroundProperty, colorKey);
        return icon;
    }

    /// <summary>AI が作った内容の印。作った範囲の先頭に置く。</summary>
    public static StackPanel AiLabel(string? text = null)
    {
        var icon = Icon(SymbolRegular.Sparkle16, 16);
        icon.Margin = new Thickness(0, 0, 4, 0);
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, Caption(text ?? Loc.Get("Str_Common_AiGenerated")) } };
    }

    public static Border Badge(string text, string styleKey = "Badge") => Styled(new Border
    {
        VerticalAlignment = VerticalAlignment.Center,
        Child = Styled(new TextBlock { Text = text }, "BadgeText"),
    }, styleKey);

    // ===== ボタン =====

    public static Wpf.Ui.Controls.Button Button(string label, string styleKey = "SecondaryButton")
        => Styled(new Wpf.Ui.Controls.Button { Content = label, VerticalAlignment = VerticalAlignment.Center }, styleKey);

    /// <summary>アイコンだけのボタン。名前はツールチップと読み上げに使う。</summary>
    public static Wpf.Ui.Controls.Button IconButton(SymbolRegular symbol, string name)
        => Named(Styled(new Wpf.Ui.Controls.Button
        {
            Content = new SymbolIcon { Symbol = symbol, FontSize = 20 },
            ToolTip = name,
            VerticalAlignment = VerticalAlignment.Center,
        }, "IconButton"), name);

    public static void Press(ButtonBase button)
    {
        if (button.IsEnabled) button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }

    /// <summary>複数行の欄で、Ctrl+Enter を実行のボタンに結び付ける。</summary>
    public static void PressOnCtrlEnter(UIElement scope, ButtonBase button)
        => scope.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || (Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
            e.Handled = true;
            Press(button);
        };

    // ===== 入力 =====

    public static TextBox Input(string text = "") => Styled(new TextBox { Text = text }, "InputTextBox");

    public static TextBox TextArea(double height, string text = "", bool mono = false)
    {
        var box = Styled(new TextBox
        {
            Text = text, Height = height, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            VerticalContentAlignment = VerticalAlignment.Top,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        }, "InputTextBox");
        if (mono) box.FontFamily = Mono;
        return box;
    }

    /// <summary>空のときだけ見える例を、欄の中に重ねる。</summary>
    public static Grid WithExample(TextBox box, TextBlock example)
    {
        example.FontSize = box.FontSize;
        example.FontFamily = box.FontFamily;
        example.IsHitTestVisible = false;
        example.VerticalAlignment = box.VerticalContentAlignment;
        example.Margin = new Thickness(11, 5, 11, 5);
        example.SetResourceReference(TextBlock.ForegroundProperty, "AppSubtext0");
        void Update() => example.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        box.TextChanged += (_, _) => Update();
        Update();
        return new Grid { Children = { box, example } };
    }

    /// <summary>等幅の読み取り専用。選んでコピーできる。</summary>
    public static TextBox ReadOnlyText(string text, bool wrap)
    {
        var box = Styled(new TextBox { Text = text }, "ReadOnlyTextBox");
        box.TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
        box.HorizontalScrollBarVisibility = wrap ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        return box;
    }

    public static System.Windows.Controls.ComboBox Combo(params object[] items)
    {
        var combo = Styled(new System.Windows.Controls.ComboBox(), "InputComboBox");
        foreach (var item in items) combo.Items.Add(item);
        if (items.Length > 0) combo.SelectedIndex = 0;
        return combo;
    }

    /// <remarks>ファイル名の「_」がアクセスキーの印として消えないよう、重ねて渡す。</remarks>
    public static System.Windows.Controls.CheckBox Check(string label, bool isChecked = false)
        => Styled(new System.Windows.Controls.CheckBox { Content = label.Replace("_", "__"), IsChecked = isChecked }, "InputCheckBox");

    /// <summary>2〜5 個から 1 つを選ぶ切り替え。</summary>
    public static Border Segments(string name, IReadOnlyList<string> labels, Action<int> onSelect, int selected = 0)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        for (var i = 0; i < labels.Count; i++)
        {
            var index = i;
            var item = Styled(new ToggleButton { Content = labels[i], IsChecked = i == selected }, "SegmentItem");
            item.Click += (_, _) =>
            {
                foreach (ToggleButton other in row.Children) other.IsChecked = other == item;
                onSelect(index);
            };
            row.Children.Add(item);
        }
        return Named(Styled(new Border { Child = row }, "SegmentTrack"), name);
    }

    // ===== 並べ方 =====

    /// <summary>横に並べる。部品どうしは 8。</summary>
    public static StackPanel Row(params FrameworkElement[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var child in children)
        {
            if (row.Children.Count > 0)
                child.Margin = new Thickness(8, child.Margin.Top, child.Margin.Right, child.Margin.Bottom);
            row.Children.Add(child);
        }
        return row;
    }

    /// <summary>右の部品を先に置き、残りの幅を main に渡す。</summary>
    public static DockPanel WithTrailing(FrameworkElement main, FrameworkElement trailing)
    {
        DockPanel.SetDock(trailing, Dock.Right);
        trailing.Margin = new Thickness(8, 0, 0, 0);
        return new DockPanel { Children = { trailing, main } };
    }

    /// <summary>短い 2 つの欄を同じ幅で並べる。</summary>
    public static Grid Columns(FrameworkElement left, FrameworkElement right)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(right, 2);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }

    /// <summary>回る表示と文。待っている間に出す。</summary>
    public static DockPanel Busy(TextBlock message)
    {
        var ring = new ProgressRing { IsIndeterminate = true, Width = 20, Height = 20, Margin = new Thickness(0, 0, 12, 0) };
        DockPanel.SetDock(ring, Dock.Left);
        return new DockPanel { Children = { ring, message } };
    }

    /// <summary>小窓の中の一段沈んだ面。一覧や長い文を入れる。</summary>
    public static Border Panel(UIElement child, double padding = 12)
    {
        var panel = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(padding), Child = child };
        panel.SetResourceReference(Border.BackgroundProperty, "AppSurface0");
        return panel;
    }

    public static Border Divider()
    {
        var line = new Border { Height = 1 };
        line.SetResourceReference(Border.BackgroundProperty, "AppBorderSubtle");
        return line;
    }

    public static ScrollViewer Scroll(FrameworkElement content) => new()
    {
        Content = content,
        Focusable = false,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
    };

    /// <summary>選ぶ一覧。選択は面の色とチェックで示す。</summary>
    public static System.Windows.Controls.ListBox PickList(string name, double maxHeight = 248)
        => Named(Styled(new System.Windows.Controls.ListBox { MaxHeight = maxHeight }, "PickList"), name);

    public static ListBoxItem PickItem(string text, object? tag = null) => Named(new ListBoxItem
    {
        Content = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis },
        ToolTip = text,
        Tag = tag,
    }, text);

    /// <summary>一覧の行の 2 度押しと Enter で決める。</summary>
    public static void PickOnDoubleClick(System.Windows.Controls.ListBox list, Action pick)
        => list.MouseDoubleClick += (_, e) =>
        {
            // 行の外 (スクロールバーなど) の 2 度押しでは決めない
            if (ItemsControl.ContainerFromElement(list, (DependencyObject)e.OriginalSource) is ListBoxItem) pick();
        };

    public static void FocusSelected(System.Windows.Controls.ListBox list)
    {
        if (list.SelectedItem is not { } item) return;
        list.ScrollIntoView(item);
        list.UpdateLayout();
        (list.ItemContainerGenerator.ContainerFromItem(item) as ListBoxItem)?.Focus();
    }

    /// <summary>AI の結果の 1 行。先頭の印、題と対象、理由、右に Open。</summary>
    public static Grid ResultRow(FrameworkElement lead, string title, string target, string reason,
        System.Windows.Media.Brush text, System.Windows.Media.Brush subtext, Action open)
    {
        var heading = Heading("");
        heading.Text = null;
        heading.Foreground = text;
        heading.Inlines.Add(new System.Windows.Documents.Run(title));
        if (target.Length > 0)
            heading.Inlines.Add(new System.Windows.Documents.Run($" · {target}")
            {
                FontWeight = FontWeights.Normal, Foreground = subtext,
            });
        var body = new StackPanel { Children = { heading } };
        if (!string.IsNullOrWhiteSpace(reason))
        {
            var detail = Text(reason);
            detail.Foreground = subtext;
            body.Children.Add(detail);
        }

        var openButton = Named(Button(Loc.Get("Str_Common_Open")), Loc.Format("Str_Common_OpenNamedFormat", title));
        openButton.Click += (_, _) => open();
        openButton.VerticalAlignment = VerticalAlignment.Top;
        openButton.Margin = new Thickness(16, 0, 0, 0);
        lead.VerticalAlignment = VerticalAlignment.Top;

        var row = new Grid { Margin = new Thickness(0, 12, 0, 12) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(body, 1);
        Grid.SetColumn(openButton, 2);
        row.Children.Add(lead);
        row.Children.Add(body);
        row.Children.Add(openButton);
        return row;
    }

    /// <summary>クリップボードに入れ、ボタンの文字で伝える。</summary>
    public static void CopyOnClick(Wpf.Ui.Controls.Button button, Func<string> text)
        => button.Click += (_, _) =>
        {
            System.Windows.Clipboard.SetText(text());
            button.Content = Loc.Get("Str_Common_Copied");
        };

    public static string JoinDebugLog(params (string Title, string? Text)[] sections)
        => string.Join(Environment.NewLine + Environment.NewLine,
            sections.Select(s => $"=== {s.Title} ==={Environment.NewLine}{s.Text}"));
}

/// <summary>
/// 期限の欄の中身。日付、時刻の有無、早押し、時と分を 1 つにまとめる。
/// </summary>
public sealed class DueDateInput
{
    private readonly System.Windows.Controls.DatePicker _picker =
        DialogParts.Styled(new System.Windows.Controls.DatePicker { Width = 160 }, "InputDatePicker");
    private readonly System.Windows.Controls.CheckBox _setTime = DialogParts.Check(Loc.Get("Str_Common_SetTime"));
    private readonly System.Windows.Controls.ComboBox _hour =
        DialogParts.Named(DialogParts.Combo([.. Enumerable.Range(0, 24).Select(h => h.ToString("00"))]), Loc.Get("Str_Common_Hour"));
    private readonly System.Windows.Controls.ComboBox _minute =
        DialogParts.Named(DialogParts.Combo("00", "15", "30", "45"), Loc.Get("Str_Common_Minute"));

    public DialogField Field { get; }

    /// <param name="hasShortcuts">Today、Tomorrow、This Friday のボタンを出すか。</param>
    public DueDateInput(string? label = null, DateTime? initial = null, bool initialHasTime = false,
        bool hasShortcuts = true)
    {
        label ??= Loc.Get("Str_Common_DueDate");
        _setTime.Margin = new Thickness(16, 0, 0, 0);
        _hour.Width = _minute.Width = 80;
        _hour.SelectedIndex = 9; // 既定は 09:00

        var colon = DialogParts.Text(":");
        var timeRow = new StackPanel
        {
            Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0),
            Children = { _hour, colon, _minute },
        };
        colon.Margin = new Thickness(4, 0, 4, 0);

        var rows = new List<UIElement>
        {
            new StackPanel { Orientation = Orientation.Horizontal, Children = { _picker, _setTime } },
        };
        if (hasShortcuts)
        {
            var shortcuts = DialogParts.Row(
                Shortcut(Loc.Get("Str_Common_Today"), () => DateTime.Today),
                Shortcut(Loc.Get("Str_Common_Tomorrow"), () => DateTime.Today.AddDays(1)),
                Shortcut(Loc.Get("Str_Common_ThisFriday"), () => DateTime.Today.AddDays((DayOfWeek.Friday - DateTime.Today.DayOfWeek + 7) % 7)));
            shortcuts.Margin = new Thickness(0, 8, 0, 0);
            rows.Add(shortcuts);
        }
        rows.Add(timeRow);
        Field = new DialogField(label, _picker, [.. rows]);

        _picker.SelectedDate = initial?.Date;
        if (initialHasTime && initial is { } at)
        {
            // 選べる分は 15 分きざみ。元の時刻に近いものを選ぶ
            _hour.SelectedIndex = at.Hour;
            _minute.SelectedIndex = Math.Min((int)Math.Round(at.Minute / 15.0), 3);
            _setTime.IsChecked = true;
        }

        void UpdateTimeRow() => timeRow.Visibility = _setTime.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        UpdateTimeRow();
        _setTime.Click += (_, _) => { UpdateTimeRow(); Field.ClearError(); Changed?.Invoke(); };
        _picker.SelectedDateChanged += (_, _) => { Field.ClearError(); Changed?.Invoke(); };
        _hour.SelectionChanged += (_, _) => Changed?.Invoke();
        _minute.SelectionChanged += (_, _) => Changed?.Invoke();
    }

    public event Action? Changed;

    public DateTime? Date
    {
        get => _picker.SelectedDate;
        set => _picker.SelectedDate = value;
    }

    public bool HasTime => _setTime.IsChecked == true;

    public string Time => HasTime ? $"{_hour.SelectedItem}:{_minute.SelectedItem}" : "";

    public void ClearTime()
    {
        if (HasTime) _setTime.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, _setTime));
    }

    /// <summary>時刻だけで日付がないとき、欄の下に出して false を返す。</summary>
    public bool Validate()
    {
        if (!HasTime || Date != null) return true;
        Field.ShowError(Loc.Get("Str_Common_SelectDueDateFirst"));
        return false;
    }

    /// <summary>Asana に渡す形。時刻があるときは dueAt だけ、ないときは dueOn だけが入る。</summary>
    public (string DueOn, string DueAt) ToAsana()
    {
        if (Date is not { } date) return ("", "");
        if (!HasTime) return (date.ToString("yyyy-MM-dd"), "");
        var at = new DateTimeOffset(date.Year, date.Month, date.Day,
            _hour.SelectedIndex, _minute.SelectedIndex * 15, 0, DateTimeOffset.Now.Offset);
        return ("", at.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz"));
    }

    private Wpf.Ui.Controls.Button Shortcut(string label, Func<DateTime> date)
    {
        var button = DialogParts.Button(label);
        button.Click += (_, _) => _picker.SelectedDate = date();
        return button;
    }
}
