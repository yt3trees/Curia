using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Curia.Helpers;
using Curia.Mac.Views.Controls;
using Curia.ViewModels;

namespace Curia.Mac.Views.Pages;

/// <summary>Prompts タブ。左で選んだ設定を右に出す。</summary>
public partial class WikiPromptsView : UserControl
{
    public WikiPromptsView()
    {
        InitializeComponent();
        var list = this.FindControl<ListBox>("PromptList")!;
        var sections = this.FindControl<Panel>("Sections")!;
        list.SelectionChanged += (_, _) =>
        {
            for (var i = 0; i < sections.Children.Count; i++)
                sections.Children[i].IsVisible = i == list.SelectedIndex;
        };

        this.FindControl<TextBox>("SchemaBox")!.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.S || (e.KeyModifiers & (KeyModifiers.Meta | KeyModifiers.Control)) == 0) return;
            (DataContext as WikiViewModel)?.SaveWikiSchemaCommand.Execute(null);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    private async void OnDeleteCategoryClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not WikiViewModel vm || sender is not Control { DataContext: WikiCategoryItem category }) return;
        if (await AppDialog.ConfirmAsync(TopLevel.GetTopLevel(this) as Window,
                Loc.Format("Str_Wiki_DeleteCategoryConfirmTitleFormat", category.Name),
                Loc.Get("Str_Wiki_DeleteCategoryConfirmMessage"), Loc.Get("Str_Wiki_Delete"), isDelete: true))
            vm.DeleteCategoryCommand.Execute(category.Name);
    }
}
