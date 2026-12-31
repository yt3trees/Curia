# Mac 版の作り方

Mac 版 (`Mac/`) は Avalonia 12 で作る。Models / Services / ViewModels は `Core/Curia.Core.csproj` を通して Windows 版と共有する。

## 決まり

- 画面の見本は Windows 版 (`Views/`)。構成、文言、並び、機能を同じにする。ViewModel は変えない。
- ファイル名と API は Windows 版とそろえる。名前空間は `Curia.Mac.Views` / `.Views.Pages` / `.Views.Controls`。
- WPF の `Style="{StaticResource X}"` は `Classes="X"` にする。スタイルは `Mac/Themes/Controls.axaml` にある (`Resources/Themes/Unified.Controls.xaml` の移植)。
- 色と文字列は必ず `{DynamicResource ...}` で参照する。`StaticResource` では見つからない。キーは Windows 版と同じ。
- コードから色を使うときは `control[!Xxx.ForegroundProperty] = control.GetResourceObservable("AppText").ToBinding();`、または `DialogParts` の関数。
- コンパイル済みバインディングを使う。`x:DataType` を必ず付ける。型が決まらないところだけ `{ReflectionBinding}`。
- アイコンは `xmlns:ic="using:FluentIcons.Avalonia"` の `<ic:SymbolIcon Symbol="FolderOpen" FontSize="20" />`。WPF 名の末尾の数字を取り、`FontSize` にする。
- 小窓は `AppDialog`。`ShowDialog()` ではなく `await dialog.ShowModalAsync()` (Accept で true)。`Loaded` ではなく `Opened`。
- メイン画面の機能は `TopLevel.GetTopLevel(this) as MainWindow` から呼ぶ。
- OS ごとに違う操作 (フォルダーを開く、ターミナル、URL) は `OsShell`、UI スレッドは `AppUi` を使う。
- ショートカットは Mac では Cmd (`KeyModifiers.Meta`)、開発用の Windows では Ctrl。
- コメントは日本語で、必要なところだけに短く書く。
- `ListBox` の既定のパネルは仮想化し、`ListBoxItem.IsVisible` を true に戻す。項目を直接隠すときは `ItemsPanel` を `StackPanel` にする。

## WPF との対応

| WPF | Avalonia |
|---|---|
| `Visibility="{Binding X, Converter=BoolToVis}"` | `IsVisible="{Binding X}"`、否定は `{Binding !X}` |
| `NullOrEmptyToVis` | `IsVisible="{Binding X, Converter={x:Static StringConverters.IsNotNullOrEmpty}}"` |
| `Style.Triggers` / `DataTrigger` | `Classes.名前="{Binding 真偽値}"` と `Style Selector` |
| `Trigger IsMouseOver` | `Selector="...:pointerover"`。Fluent のボタンは `/template/ ContentPresenter#PART_ContentPresenter` に当てる |
| `ToolTip` | `ToolTip.Tip` |
| `TextBox` の `PlaceholderText` | `PlaceholderText` |
| `MouseLeftButtonUp` / `PreviewKeyDown` | `PointerReleased` / `AddHandler(KeyDownEvent, ..., RoutingStrategies.Tunnel)` |
| `PasswordBox` | `TextBox PasswordChar="•"` |
| `ListView` / `DataGrid` | `ListBox` + `Grid` (列幅を固定) |

## 確認

`Curia.Mac --screenshot <フォルダー> [ページ名...]` で、画面を出さずに各ページを PNG にできる。`CURIA_CONFIG_DIR` でデモ用の設定を指定し、本物のデータには触れないこと。
