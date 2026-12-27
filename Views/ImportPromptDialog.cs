using System.Windows;
using System.Windows.Controls;
using Curia.Helpers;
using Curia.Views.Controls;

namespace Curia.Views;

internal static class ImportPromptDialog
{
    /// <summary>
    /// ファイル選択後に補足プロンプト入力ダイアログを表示する。
    /// </summary>
    /// <returns>(ok: trueならImport続行, supplementaryPrompt: 入力テキスト)</returns>
    public static (bool ok, string supplementaryPrompt) Show(Window owner, string[] files)
    {
        var title = files.Length == 1
            ? Loc.Get("Str_ImportPrompt_TitleOne")
            : Loc.Format("Str_ImportPrompt_TitleManyFormat", files.Length);
        var dialog = new AppDialog(title, owner);

        var names = new StackPanel();
        foreach (var file in files)
        {
            var name = DialogParts.Text(System.IO.Path.GetFileName(file));
            name.TextWrapping = TextWrapping.NoWrap;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.ToolTip = file;
            names.Children.Add(name);
        }
        var list = DialogParts.Scroll(names);
        list.MaxHeight = 160;
        dialog.Add(DialogParts.Panel(list));

        var promptBox = DialogParts.TextArea(88);
        dialog.Add(new DialogField(Loc.Get("Str_ImportPrompt_AdditionalInstructions"), promptBox));

        var importButton = dialog.AddAction(Loc.Get("Str_ImportPrompt_Import"), DialogAction.Primary, isDefault: true);
        importButton.Click += (_, _) => dialog.Accept();
        dialog.AddCancel();
        DialogParts.PressOnCtrlEnter(promptBox, importButton);
        dialog.Loaded += (_, _) => promptBox.Focus();

        return dialog.ShowDialog() == true ? (true, promptBox.Text.Trim()) : (false, "");
    }
}
