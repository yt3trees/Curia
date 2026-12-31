using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Curia.Helpers;
using Curia.Mac.Views.Controls;
using Curia.ViewModels;

namespace Curia.Mac.Views.Pages;

/// <summary>Import / Query / Lint のプロンプトの欄。Kind で結び付ける先を選ぶ。</summary>
public partial class WikiPromptFields : UserControl
{
    public WikiPromptFields()
    {
        InitializeComponent();
        this.FindControl<Button>("ResetButton")!.Click += async (_, _) =>
        {
            if (DataContext is WikiViewModel vm && await AppDialog.ConfirmAsync(TopLevel.GetTopLevel(this) as Window,
                    Loc.Get("Str_Wiki_ResetPromptsConfirmTitle"), Loc.Get("Str_Wiki_ResetPromptsConfirmMessage"),
                    Loc.Get("Str_Wiki_ResetAction"), isDelete: false))
                vm.ResetPromptSettingsCommand.Execute(null);
        };
    }

    /// <summary>"Import" / "Query" / "Lint"。</summary>
    public string Kind
    {
        set
        {
            var heading = this.FindControl<TextBlock>("Heading")!;
            heading[!TextBlock.TextProperty] = heading.GetResourceObservable($"Str_Wiki_{value}Prompts").ToBinding();
            Bind("Prefix", $"Prompt{value}SystemPrefix", BindingMode.TwoWay);
            Bind("Default", $"Default{value}SystemPrompt", BindingMode.OneWay);
            Bind("Suffix", $"Prompt{value}SystemSuffix", BindingMode.TwoWay);
        }
    }

    private void Bind(string box, string path, BindingMode mode)
        => this.FindControl<TextBox>(box)!.Bind(TextBox.TextProperty, new Binding(path) { Mode = mode });
}
