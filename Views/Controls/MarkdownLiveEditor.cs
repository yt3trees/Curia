using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using Curia.Helpers;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Curia.Views.Controls;

/// <summary>
/// Edits Markdown as a formatted document (CodeMirror 6 in WebView2). The text itself stays plain Markdown.
/// The page is served from embedded resources and has no access to the network.
/// </summary>
public sealed class MarkdownLiveEditor : System.Windows.Controls.UserControl, IDisposable
{
    private const string Origin = "https://curia-editor.invalid/";
    private static readonly TimeSpan ScriptTimeout = TimeSpan.FromSeconds(2);
    private static readonly string UserDataFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Curia", "WebView2");

    // The composition control takes part in WPF rendering, so toasts and FlashBlocker can cover it.
    private readonly WebView2CompositionControl _web = new();
    private readonly Dictionary<string, string> _appearance = [];
    private string _original = "";
    private int _documentId;
    private bool _started;
    private bool _ready;
    private bool _focusWhenReady;

    /// <summary>The current text, with the line endings of the loaded file.</summary>
    public string Text { get; private set; } = "";

    /// <summary>The user changed the text.</summary>
    public event EventHandler? TextChanged;
    /// <summary>Ctrl+click on a link. The target is untrusted text from the document.</summary>
    public event EventHandler<string>? LinkClicked;
    public event EventHandler? MenuRequested;
    /// <summary>WebView2 cannot run here. Use the source editor instead.</summary>
    public event EventHandler<Exception?>? Unavailable;

    public MarkdownLiveEditor()
    {
        Focusable = false;
        Content = _web;
        Loaded += async (_, _) => await StartAsync();
    }

    public static bool IsRuntimeAvailable()
    {
        try { return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString()); }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or DllNotFoundException) { return false; }
    }

    private async Task StartAsync()
    {
        if (_started) return;
        _started = true;
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: UserDataFolder);
            await _web.EnsureCoreWebView2Async(environment);
            var core = _web.CoreWebView2;

            var settings = core.Settings;
            settings.AreDefaultContextMenusEnabled = false;
            settings.AreBrowserAcceleratorKeysEnabled = false;
            settings.AreDevToolsEnabled = false;
            settings.AreHostObjectsAllowed = false;
            settings.IsStatusBarEnabled = false;
            settings.IsZoomControlEnabled = false;
            settings.IsGeneralAutofillEnabled = false;
            settings.IsPasswordAutosaveEnabled = false;
            core.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Dark;

            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) => e.Response = Serve(core, e.Request.Uri);
            core.NavigationStarting += (_, e) => e.Cancel = !e.Uri.StartsWith(Origin, StringComparison.Ordinal);
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.WebMessageReceived += OnMessage;
            core.ProcessFailed += OnProcessFailed;
            core.Navigate(Origin + "index.html");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[MarkdownLiveEditor] WebView2 did not start: {ex}");
            Unavailable?.Invoke(this, ex);
        }
    }

    private static CoreWebView2WebResourceResponse Serve(CoreWebView2 core, string uri)
    {
        var name = uri.StartsWith(Origin, StringComparison.Ordinal) ? uri[Origin.Length..] : "";
        var stream = name.Length == 0
            ? null
            : Assembly.GetExecutingAssembly().GetManifestResourceStream("MarkdownEditor/" + name);
        if (stream == null) return core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "");
        var type = Path.GetExtension(name) switch
        {
            ".html" => "text/html; charset=utf-8",
            ".js" => "text/javascript; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            _ => "text/plain; charset=utf-8",
        };
        return core.Environment.CreateWebResourceResponse(stream, 200, "OK", $"Content-Type: {type}");
    }

    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        Debug.WriteLine($"[MarkdownLiveEditor] Process failed: {e.ProcessFailedKind}");
        switch (e.ProcessFailedKind)
        {
            case CoreWebView2ProcessFailedKind.RenderProcessExited:
                // "ready" arrives again after the reload and loads the last known text.
                _ready = false;
                _web.CoreWebView2.Reload();
                break;
            case CoreWebView2ProcessFailedKind.BrowserProcessExited:
                _ready = false;
                Unavailable?.Invoke(this, null);
                break;
        }
    }

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        using var json = JsonDocument.Parse(e.WebMessageAsJson);
        var message = json.RootElement;
        switch (message.GetProperty("type").GetString())
        {
            case "ready":
                _ready = true;
                SendAppearance();
                SendDocument();
                if (_focusWhenReady) FocusEditor();
                break;
            case "change":
                Apply(message);
                break;
            case "link":
                LinkClicked?.Invoke(this, message.GetProperty("url").GetString() ?? "");
                break;
            case "menu":
                MenuRequested?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    /// <summary>Takes over the text of a page message. A message about an earlier document is ignored.</summary>
    private void Apply(JsonElement message)
    {
        if (message.GetProperty("id").GetInt32() != _documentId) return;
        var edited = message.GetProperty("text").GetString() ?? "";
        if (edited == LineEndings.ToLf(Text)) return;
        // Undoing back to the loaded text must give exactly the loaded text.
        Text = edited == LineEndings.ToLf(_original) ? _original : LineEndings.Restore(Text, edited);
        TextChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Shows a document and clears the undo history. Does not raise <see cref="TextChanged"/>.</summary>
    public void Load(string text)
    {
        _original = Text = text;
        _documentId++;
        if (_ready) SendDocument();
    }

    /// <summary>Takes over input that the page has not reported yet. Call before saving or switching files.</summary>
    public async Task FlushAsync()
    {
        if (!_ready) return;
        try
        {
            var result = await _web.CoreWebView2.ExecuteScriptAsync("CuriaEditor.snapshot()").WaitAsync(ScriptTimeout);
            using var json = JsonDocument.Parse(result);
            if (json.RootElement.ValueKind == JsonValueKind.Object) Apply(json.RootElement);
        }
        catch (Exception ex)
        {
            // Every change is also reported as it happens, so Text is at most one message behind.
            Debug.WriteLine($"[MarkdownLiveEditor] Flush failed: {ex.Message}");
        }
    }

    public void InsertText(string text) => Run("insert", LineEndings.ToLf(text));

    public void Find(string query, bool forward) => Run("find", query, forward);

    public void FocusEditor()
    {
        _focusWhenReady = !_ready;
        if (!_ready) return;
        _web.Focus();
        Run("focus");
    }

    public void ApplyAppearance(System.Windows.Media.Color background, System.Windows.Media.Color foreground, double fontSize)
    {
        _web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(background.R, background.G, background.B);
        _appearance["--bg"] = Css(background);
        _appearance["--tx"] = Css(foreground);
        _appearance["--size"] = FormattableString.Invariant($"{fontSize}px");
        SetFromTheme("--muted", "AppSubtext0");
        SetFromTheme("--line", "AppSurface2");
        SetFromTheme("--sunken", "AppSurface1");
        SetFromTheme("--pri", "AppBlue");
        SetFromTheme("--ok", "AppGreen");
        if (_ready) SendAppearance();
    }

    private void SetFromTheme(string name, string key)
    {
        if (TryFindResource(key) is SolidColorBrush brush) _appearance[name] = Css(brush.Color);
    }

    private static string Css(System.Windows.Media.Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}{c.A:X2}";

    private void SendAppearance() => Run("appearance", _appearance);

    private void SendDocument() => Run("load", _documentId, Text);

    private async void Run(string function, params object[] args)
    {
        if (!_ready) return;
        try
        {
            var list = string.Join(",", args.Select(a => JsonSerializer.Serialize(a)));
            await _web.CoreWebView2.ExecuteScriptAsync($"CuriaEditor.{function}({list})");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[MarkdownLiveEditor] {function} failed: {ex.Message}");
        }
    }

    public void Dispose() => _web.Dispose();
}
