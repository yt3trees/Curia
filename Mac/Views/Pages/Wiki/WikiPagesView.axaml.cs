using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using Curia.Mac.Views.Controls;
using Curia.ViewModels;

namespace Curia.Mac.Views.Pages;

/// <summary>Pages タブ。左にページのツリー、右に本文 (読む / 編集)。</summary>
public partial class WikiPagesView : UserControl
{
    private readonly TreeView _tree;
    private readonly TextEditor _editor;
    private readonly WikiMarkdown _render = new();
    private WikiViewModel _vm = null!;
    private bool _syncingEditor;
    private bool _syncingTree;
    private bool _renderDirty;
    private string? _renderedPath;

    public WikiPagesView()
    {
        InitializeComponent();
        _tree = this.FindControl<TreeView>("PageTreeView")!;

        _editor = new TextEditor
        {
            FontFamily = DialogParts.Mono,
            WordWrap = true,
            ShowLineNumbers = true,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, // 折り返すので横は送らない
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            SyntaxHighlighting = MarkdownHighlighting.Definition,
            Padding = new Thickness(0, 4),
        };
        _editor.Options.AllowScrollBelowDocument = false;
        _editor.TextArea.TextView.Margin = new Thickness(0, 0, 0, 14);
        _editor.TextChanged += (_, _) =>
        {
            if (!_syncingEditor) _vm.PreviewContent = _editor.Text;
        };
        _editor.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.S || (e.KeyModifiers & (KeyModifiers.Meta | KeyModifiers.Control)) == 0) return;
            _vm.SaveCurrentPageCommand.Execute(null);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);

        this.FindControl<ContentControl>("EditorHost")!.Content = _editor;
        this.FindControl<ContentControl>("RenderHost")!.Content = _render.View;
        _render.LinkClicked += OpenLink;
        _tree.SelectionChanged += OnTreeSelectionChanged;
    }

    public void Attach(WikiViewModel vm) => _vm = vm;

    public void SyncAll()
    {
        ApplyEditorTheme();
        OnContentChanged();
        SyncTreeSelection();
    }

    // ── 本文 ─────────────────────────────────────────────────

    public void OnContentChanged()
    {
        var text = _vm.PreviewContent ?? "";
        if (!string.Equals(_editor.Text, text, StringComparison.Ordinal))
        {
            _syncingEditor = true;
            _editor.Text = text;
            _syncingEditor = false;
            _editor.ScrollToHome();
        }
        InvalidateRender();
    }

    public void OnModeChanged()
    {
        if (!_vm.IsEditMode && (_renderDirty || _renderedPath != _vm.SelectedPagePath))
            RenderPage();
    }

    /// <summary>編集中は組み直さず、読む面に戻ったときに組む。</summary>
    public void InvalidateRender()
    {
        if (_vm.IsEditMode) _renderDirty = true;
        else RenderPage();
    }

    public void RenderPage()
    {
        if (_vm.IsEditMode)
        {
            _renderDirty = true;
            return;
        }
        _renderDirty = false;
        // ファイルが切り替わったときだけ先頭に戻す
        var keep = _renderedPath == _vm.SelectedPagePath;
        _renderedPath = _vm.SelectedPagePath;
        _render.Show(_vm.PreviewContent ?? "", _vm.MarkdownRenderFontSize, _vm.MarkdownRenderTextColor, keep);
    }

    public void ApplyEditorTheme()
    {
        _editor.FontSize = _vm.EditorFontSize;
        _editor[!TemplatedControl.BackgroundProperty] = _editor.GetResourceObservable("EditorBackground").ToBinding();
        _editor[!TextEditor.LineNumbersForegroundProperty] = _editor.GetResourceObservable("AppSubtext0").ToBinding();
        if (Color.TryParse(_vm.EditorTextColor, out var color))
            _editor.Foreground = new SolidColorBrush(color);
        else
            _editor[!TemplatedControl.ForegroundProperty] = _editor.GetResourceObservable("EditorForeground").ToBinding();
    }

    // ── ツリー ───────────────────────────────────────────────

    private void OnTreeSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingTree || _tree.SelectedItem is not WikiTreeItem item) return;
        // 破棄の確認は入れ子のループで待つので、選択の処理を抜けてから渡す
        Dispatcher.UIThread.Post(() =>
        {
            _vm.SelectedTreeItem = item;
            SyncTreeSelection();
        });
    }

    /// <summary>リンクで移ったときや、破棄を断ったときに、ツリーの選択を合わせる。</summary>
    public void SyncTreeSelection()
    {
        var item = _vm.SelectedTreeItem;
        if (ReferenceEquals(_tree.SelectedItem, item)) return;
        _syncingTree = true;
        _tree.SelectedItem = item;
        _syncingTree = false;
    }

    // ── リンク ───────────────────────────────────────────────

    /// <summary>[[ページ名]] か、今のページからの相対パスのページを開く。</summary>
    public void OpenLink(string link)
    {
        var target = link.Split('#')[0].Trim();
        if (target.Length == 0) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (TryOpen(target) || string.IsNullOrEmpty(_vm.SearchText)) return;

            // 検索で絞っている間は、解除してツリーが組み直ってから探す
            var pages = _vm.PageTree;
            var pending = false;
            void OnRebuilt(object? sender, NotifyCollectionChangedEventArgs e)
            {
                if (pending) return;
                pending = true;
                Dispatcher.UIThread.Post(() =>
                {
                    pages.CollectionChanged -= OnRebuilt;
                    TryOpen(target);
                });
            }
            pages.CollectionChanged += OnRebuilt;
            _vm.SearchText = "";
        });
    }

    private bool TryOpen(string target)
    {
        var items = new List<(WikiTreeItem Item, List<WikiTreeItem> Parents)>();
        Collect(_vm.PageTree, [], items);

        var path = ResolveRelative(_vm.SelectedPagePath, target);
        var name = target.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? target[..^3] : target;
        name = name[(name.LastIndexOf('/') + 1)..];
        var kebab = name.Replace(' ', '-');

        bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        var found = items.FirstOrDefault(x => Same(x.Item.RelativePath, path) || Same(x.Item.RelativePath, target));
        if (found.Item == null) found = items.FirstOrDefault(x => Same(x.Item.Title, target));
        if (found.Item == null)
            found = items.FirstOrDefault(x => Path.GetFileNameWithoutExtension(x.Item.RelativePath) is var stem && (Same(stem, name) || Same(stem, kebab)));
        if (found.Item == null) return false;

        foreach (var parent in found.Parents) parent.IsExpanded = true;
        _vm.SwitchToPagesCommand.Execute(null);
        _vm.SelectedTreeItem = found.Item;
        SyncTreeSelection();
        return true;
    }

    private static void Collect(IEnumerable<WikiTreeItem> nodes, List<WikiTreeItem> parents,
        List<(WikiTreeItem, List<WikiTreeItem>)> result)
    {
        foreach (var node in nodes)
        {
            if (node.IsCategory) Collect(node.Children, [.. parents, node], result);
            else result.Add((node, parents));
        }
    }

    private static string ResolveRelative(string currentPage, string target)
    {
        var parts = currentPage.Split('/').SkipLast(1).ToList();
        foreach (var part in target.Replace('\\', '/').Split('/'))
        {
            if (part == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
            else if (part is not ("." or "")) parts.Add(part);
        }
        return string.Join('/', parts);
    }
}
