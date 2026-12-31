using System;
using Curia.Services;

namespace Curia.Models;

public class CommandItem
{
    public string Label { get; set; } = "";
    public string Category { get; set; } = ""; // "tab", "project", "editor", etc.
    public string Display { get; set; } = "";
    /// <summary>同じ操作のショートカットキー。ないときは空。</summary>
    public string Shortcut { get; set; } = "";
    public Action<IAppShell>? Action { get; set; }
}
