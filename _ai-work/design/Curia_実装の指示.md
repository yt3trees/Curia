# Curia デザイン一新：実装の指示

この文書だけで実装できるように書いてあります。同じ場所に `Curia_全画面の見本.html` があれば、各画面の形と寸法の見本として読んでください（1px = WPFの1DIP。画面ごとに `<section data-s="...">` で分かれています）。見本がなくても、下の値と画面ごとの指示で進められます。文書と見本が食い違うときは文書を優先します。

**この文書を貼られたら、まず全部を読み、段0だけを行って止まってください。**

対象は yt3trees/Curia（WPF / .NET 9 / WPF-UI 3.x）。行番号は e944a78（2026-12-12）の時点の目安です。

## 1. 進め方の約束

1. **段ごとに止まる。** 下の「段0」から順に、1回に1段だけ進める。終わったら、変えたファイル、ビルドの結果、見てほしい画面、確かめられなかったことを短く報告し、私の返事を待つ。
2. **始める前に `git status` を見る。** 未コミットの変更があれば、一覧を見せて、どうするかを聞く。ほかのセッションが触っていそうなファイルは変えない。
3. **AGENTS.mdを守る。** git操作（ブランチ、コミット、push）、NuGetの追加と更新、ファイルの削除は、その都度私に聞く。画面の文言は英語だけ。ComboBoxに `Height` を付けず `Padding` で合わせる。AIの操作は `IsAiEnabled` のときだけ見せる。`SizeToContent=Height` の小窓は `MinHeight = 0`、`NoResize` の小窓に `WindowChrome` を付けない。
4. **機能を減らさない。** 今ある操作は、置き場所が変わっても全部残す（第6章の一覧で1つずつ確かめる）。「新しい動き」と書いたもの以外、処理の中身は変えない。
5. **本物のデータで試さない。** 完了、期限の変更、削除、アーカイブ、Tierの変換、配布、Asana Syncは、私のAsanaや実際のプロジェクトでは実行しない。`CURIA_CONFIG_DIR` で別の設定フォルダーを指し、使い捨てのフォルダーに作った見本のプロジェクトとローカルのタスクで確かめる。Asanaの通信を伴う確認が要るときは、先に私に聞く。
6. **コードが指示と違うときは、コードを正とする。** 勝手に合わせず、違いを報告して案を出す。
7. 新しいライブラリは入れない。ついでの整理や改名もしない。

確認のしかた：自動テストはない。各段で `dotnet build Curia.csproj` を通し、最後に `dotnet publish -p:PublishProfile=SingleFile` を通す。Curiaが起動中だと上書きできないので、終わらせてよいかは私に聞く。

## 2. デザインの値

### 色
XAMLの約900か所とC#の約400か所の参照を触らずに済むよう、**今のキー名を残して値だけ替える**。`Resources/Themes/LinearDark.xaml` は残し、`Resources/Themes/Unified.Dark.xaml` を新しく作って `App.xaml` の参照を替える（GitHubDarkとCatppuccinMochaは今どこからも読まれておらず、LinearDarkで足したキーも持っていない。触らない）。`Linear*Color` のキーも、MainWindowが `DynamicResource` で使うので同じ名前で用意する。

| 今のキー | 新しい値（暗い） | 明るい（段6） | 役割 |
|---|---|---|---|
| AppBackground、AppMantle、AppCrust | #000000 | #F2F2F7 | 背景、タイトルバー、左のメニュー |
| AppBase（今は未定義） | #1C1C1E | #FFFFFF | 入力欄と表の面。13か所で参照されているのに定義がなく、効いていない |
| AppSurface0 | #1C1C1E | #FFFFFF | カード、表 |
| AppSurface0Hover | #2E2E30 | #EBEBEB | カードのホバー |
| AppSurface1 | #2C2C2E | #F2F2F7 | カードの中の面 |
| AppSurface2 | #3A3A3C | #E5E5EA | さらに内側 |
| AppText | #FFFFFF | #000000 | 文字 |
| AppSubtext0、AppSubtext1、AppOverlay1、AppOverlay2 | #99EBEBF5 | #5C5C5F | 補足の文字 |
| AppOverlay0 | #8E8E93 | #6C6C70 | 形を示す輪郭と点（文字に使っている所はAppSubtext0へ） |
| AppBlue、AppLavender、AppSapphire、AppSky | #5CB8FF | #1858C3 | リンク、選択中の文字 |
| AppGreen | #4AD968 | #006E28 | 完了 |
| AppYellow、AppPeach | #FFA056 | #9E4200 | 注意 |
| AppRed、AppMaroon、AppPink、AppFlamingo、AppRosewater | #FF6165 | #BA1124 | エラー |
| AppTeal | #4AD968 | #006E28 | 新しさの表示の「ok」 |
| AppMauve | #99EBEBF5 | #5C5C5F | 分類の札（色で分けない） |
| AppBorderSubtle | #99545458 | #4A3C3C43 | 区切り線 |
| AppBorderHover | #8E8E93 | #6C6C70 | 強い輪郭 |
| AppGhostHover、AppGhostPressed | #0DFFFFFF、#1AFFFFFF | #0D000000、#1A000000 | ボタンのホバー、押下 |
| AppRowHover | #14FFFFFF | #14000000 | 行のホバー |
| AppPillSurface | #2C2C2E | #E5E5EA | 副のボタンの面 |
| AppHeatmapIdle | #3A3A3C | #E5E5EA | 活動のない日 |
| SoftBlueBg | #173146 | #E0F1FF | 選択中、進行中の面 |
| SoftGreenBg | #243E2B | #E0F1E6 | 完了の面 |
| SoftYellowBg、SoftPeachBg | #453428 | #F8EAE0 | 注意の面 |
| SoftRedBg | #3E2629 | #FCE3E6 | エラーの面 |
| SoftMauveBg、SoftNeutralBg | #2C2C2E | #E5E5EA | 分類、下書きの面 |
| Soft*Border（6種とも） | #99545458 | #4A3C3C43 | 札の輪郭 |
| Soft*Text | SoftBlueText以外はAppTextと同じ。SoftBlueTextは#5CB8FF | 同じ考え方 | 札の文字 |
| EditorBackground、EditorForeground、EditorLineHighlight | #1C1C1E、#FFFFFF、#2C2C2E | #FFFFFF、#000000、#F2F2F7 | エディター |

新しく足すキー：`color.accent` #0091FF（点、グラフの主役）、`color.accentFill` #2F6BD8（主のボタン。文字は白）、`color.errorFill` #C8323F（削除の最終ボタンだけ。文字は白）、`color.float` #2C2C2E（小窓の面）、`color.focus` #0091FF、`state.fillHover` #14000000、`state.fillPress` #29000000、`state.disabledFill` #1AFFFFFF、`state.disabledText` #61FFFFFF。

- `App.xaml.cs` のアクセント `#818CF8` を `#2F6BD8` に替える。WPF-UIは主のボタンの色をアクセントから自動で作るので、実際の `Appearance="Primary"` の面と文字を見て、#2F6BD8と白になっていなければ、使っている版のキー名を確かめて上書きする。
- **AppPeachを主のボタンの面に使っている小窓**（`Acc()`、`Accent` など）は、段3で主のボタンの共通スタイルに替える。
- 赤と青の塗りを隣に並べない。色だけで意味を伝えず、アイコンか言葉を添える。

### 文字、余白、角丸
| 用途 | 大きさ／行の高さ | 太さ |
|---|---|---|
| 画面の題名 | 22／28 | Bold |
| 欄と小窓の題名、項目名 | 17／24 | SemiBold |
| 読む文章 | 15／24 | Normal |
| 表、入力、ボタン、一覧 | 14／20 | Normal（見出しと名前はSemiBold） |
| 補足、列見出し、札 | 12／16 | Normal |
| グラフのマスの文字だけ | 11／16 | Normal |

- 今の8〜11.5は12へ、12〜13.5は14へ、15〜18は用途に合わせて15か17か22へ。WeightのMediumはSemiBoldかNormalにする。
- 余白は4・8・12・16・20・24・32・40・48だけ。2・3・5・6・7・10・14は近い値へ寄せる（詰まる所は小さい方）。1行の中のアイコンと文字は4、部品どうしは8、欄どうしは16、画面の端と区画の間は24。
- 角丸：札とマス4、ボタンと入力欄と行8、小窓と行の選択12、画面のカード20、丸999。
- 高さ：ボタン、入力欄、選択欄、列見出しは32。1行の表の行は40、2行の行は48か56。アイコンは20（12の文字の横は16）。
- 書体は今の指定（Segoe UI、Yu Gothic UI）。コードは JetBrains Mono、Cascadia Mono、Consolas。数字の列は右そろえと `Typography.NumeralAlignment="Tabular"`。

### 部品の決まり
- **ボタン：** 塗りは1画面に1つ。次が灰色の面＋AppBlueの文字、最も弱いのが文字だけ。画面の中の削除は薄い赤の面（SoftRedBg＋AppRed）。アイコンだけのボタンは32×32で、`ToolTip` と `AutomationProperties.Name` を付ける。
- **状態：** ホバーと押下は、面と文字の間に重ね用のBorderを1枚置いて色を重ねる。フォーカスは太さ2の `color.focus` を2離して描く（`FocusVisualStyle`）。無効は `state.disabledFill` と `state.disabledText` で、`Opacity` は使わない。
- **入力欄：** ラベルは上、補足は下、エラーは補足と同じ場所にアイコンと文で出す。輪郭はAppOverlay0、読み取り専用は背景なしでAppBorderSubtle。
- **切り替え（Segment）：** 表示を変えるだけの2〜5択。**絞り込み（Chip）：** 複数を同時に選べる。選ぶとチェックとSoftBlueBg。
- **知らせ（Toast）：** 右上、同時に4つまで、新しいものが上。成功は8秒で消え、ポインターを乗せている間は止まる。失敗と、操作の付いたものは閉じるまで残す。
- 日付は表で2026/12/27、文でDec 27, 2026。値がないときは「-」。

## 3. 段の順番

### 段0：下調べ（変更しない）
`git status`、`dotnet build` の今の結果、第6章の操作の一覧と今のコードの食い違いを報告する。作業用のブランチを作ってよいかを聞く。

### 段1：土台（全画面の見た目が変わる）
1. `Unified.Dark.xaml` を作り、`App.xaml` と `App.xaml.cs` を替える。MainWindow.xamlの左のメニューに直接書かれた色もキーに替える。
2. 共通のスタイルを1つのファイルにまとめる：主、副、文字だけ、削除、アイコンのボタン、入力欄、選択欄、チェック、Segment、Chip、札、カード、表の行、列見出し。今の `LinearGhostIconButton`、`LinearGhostUiButton`、`LinearPillUiButton` は同じ名前のまま中身を新しい値にする。
3. MainWindow.xamlの下の帯（高さ30のBorder）を、`IsEditorActive` のときだけ見えるようにする。今は中身だけが消え、空の帯がほかの画面の下に重なっている。
4. C#の `Color.FromRgb` のうち、キーが見つからないときの代わりの値はそのままにし、直接使っている所（約65行）を一覧にする。小窓と予定表の分は後の段で直す。

終わりの条件：全画面が開き、AppBaseの参照が効き、文字と面の対比が4.5:1を下回る所がない。

### 段2：Dashboard
第5章のDashboardを作る。完了の「Undo」と、知らせの部品もここで作る。

### 段3：小窓の共通の枠
第4章のとおり。まず枠と形A〜Cを作って3つの小窓を移し、見せてから残りを移す。

### 段4：Editor、Schedule、Timeline、Wiki
### 段5：Git Repos、Asana Sync、Agent Hub、Agent Chat、Setup、Settings
どちらも1画面ごとにビルドし、画面ごとに分けて報告する。

### 段6：明るいテーマ（私が頼んだときだけ）
表の「明るい」の値で `Unified.Light.xaml` を作り、設定に「System / Light / Dark」を足す。端末の設定は `AppsUseLightTheme` と `WM_SETTINGCHANGE` で追う。C#で色を直接書いた所が残っていると破綻するので、段1の一覧を全部直してから始める。利用者が決めたエディターの文字色（初期値 #C9D1D9）は明るい面で読めないため、扱いを先に私に聞く。

## 4. 小窓

### 共通の枠
`Views/Controls` に、題名、本文、下のボタンの列を受け取る共通の窓を1つ作る。
- 面は `color.float`、輪郭はAppBorderSubtleの1、角丸12。題名は17のSemiBold、題名の帯をつかんで動かせる。内側の余白は24、下のボタンの列との間は16。
- 幅は400（確認、短い入力、選ぶ）、600（読む、差分）、800（広い表や長い差分）。今 `CanResize` のものは大きさを変えられるまま残す。
- ボタンは右寄せで、実行を左、やめるを右端に置く。文字だけの補助の操作は左端。
- Escはやめる。Enterは短い入力だけで実行する。削除、アーカイブ、配布の確認では `IsDefault` を付けず、最初のフォーカスをCancelに置く。閉じたら元の部品へフォーカスを戻す。
- 今の `ShowDialog` の戻り値、`Owner` の決め方（トレイに隠れているときの分岐を含む）、Ownerなしで出す窓、AIの処理の取り消しは変えない。
- 入力の途中で閉じると消える窓（Capture、Meeting notes、Agentの編集）は、入力があるときだけ「Discard changes?」と尋ねる（新しい動き）。

### 8つの形と割り当て
| 形 | 今の小窓（ファイル：行） |
|---|---|
| A 確認 400 | AgentHub 1189、Dashboard 6308（計画の開始）、Dashboard 202（タイマーを終える選択）、`MessageBox.Show` のYes/No |
| B 短い入力 400 | Dashboard 1608（Add Task）、2052（期限）、2315（作業フォルダー名）、3033（パスの指定）、6184（計画のヒント）、Editor 2871（InputDialog）、PomodoroStartDialog、ImportPromptDialog |
| C 選ぶ 400 | Dashboard 2587（リモートのピン）、2832（ピン）、Editor 859（履歴）、1118（ワークストリーム） |
| D 差分の確認 600〜800 | ProposalReviewDialog 295、Editor 1750（決定の下書き）、2761（議事録の反映）、MeetingNotesFollowupDialog |
| E 読む 600〜800 | Dashboard 883、1129、3937、4843、4988、5780、DecisionLogViewerDialog、TeamViewDialog、GitRepos 167、AgentHub 1647、Editor 995（エラー）、ProposalReviewDialog 491とEditor 2848（デバッグ） |
| F 待っている間 400 | Dashboard 3759、4585、5457 |
| G 呼び出す小窓 | CaptureWindow、CommandPaletteWindow |
| H タイマー | PomodoroFloatWindow、PomodoroCompleteWindow |
| 長い入力 600〜800（Bの枠を広げる） | Editor 1466、2005、AgentHub 525、1058、1364 |

- AIの提案（D）は「AI-generated」を付け、ApplyとRejectを同じ強さの灰色にする。「Skip」は「Decide later」に変える。
- `MessageBox.Show` は52か所。Yes/Noは形Aへ、目の前の操作の失敗は失敗の知らせへ、入力の不足はその欄の下のエラーへ替える。起動直後の「already running」など、窓がまだない所は残す。
- 文は「何が起きたか→理由→どうするか」。ボタンは「OK」「Yes」でなく動詞にする（Delete agent、Pin folder）。
- メッセージが日本語のもの（TodayQueueServiceのAsanaの結果、GitReposViewModelの状態など）は英語にそろえる。ほかで文字列を比べて判定していないかを先に調べる。

## 5. 画面ごとの指示

どの画面も、上の帯は高さ56で、左に題名、右に操作（主のボタンは右、その右に「…」）。本文の左右と下は24。

### Dashboard
- 左に「Projects」、右に幅360の「Today」。間は24。右の欄は高さいっぱいで、長いときは中だけを送る。
- **上の帯：** タイマー（今の表示と動きのまま）、`Plan my day`、`What’s next`（塗り。AIが切れているときは2つとも出さず、塗りなし）、「…」。「…」には、更新、自動更新の間隔、隠したプロジェクトの表示、Capture log、Proposal scan log、Scan proposals nowを入れる。自動更新の間隔は設定と同じ値なので、両方が食い違わないようにする。
- **ピン留め：** 高さ32のChipを折り返して並べる。押すとフォルダーを開く。右クリック、ドラッグでの並べ替え、共有の印、リモートからの取り込みは残す。「Clear」は見出しの「…」へ移す。
- **プロジェクトの一覧：** 列は、名前（残り幅）、Focus 48、Summary 60、30日の活動 90、ボタン 96。行は56。名前の下の行は、リンク切れがあれば「Shared folder link broken」「Obsidian link broken」「Context link broken」、なければ「2 uncommitted」、どちらもなければ「Domain · 2 decisions」のように出す。FULLは出さず、MiniとDomainだけ書く。複数の問題があるときは重い方を出し、残りはToolTipに入れる。
- Focusの日数を押すと `current_focus.md`、Summaryは `project_summary.md`、活動はTimeline、決定の数は一覧、uncommittedは詳細の窓が開く。15日以上は注意のアイコンを付ける。30日の棒は `color.accent`。
- 行のボタンは、フォルダー、ターミナル、「…」。「…」には、今のフォルダーとターミナルの右クリックの中身、ピン留め、AIの要約、Focusの自動更新、Team View、非表示を入れる。フォルダーとターミナルの右クリックも残す。
- ワークストリームのある行は、名前の左に開く印を置き、行の下に高さ40で開く。Focusの日数、決定、フォルダー、ピン、Team View、閉じたものの表示を残す。
- 見出しの右の「All / Needs attention」は、リンク切れ、未コミット、Focusが15日以上のどれかに当てはまるものを絞る（新しい動き）。
- **Today：** 見出しに、プロジェクトの絞り込み、追加、「…」（ワークストリームの絞り込み、Show All、Unsnooze all、更新、無連絡の警告の再確認）。SnoozeがあるときはUnsnoozeの件数も見せる。Overdue、Today、Next 2 days、Laterの見出しで分け、並びは今のまま。1行目に題名、2行目にプロジェクト名・ワークストリーム・親タスク。期限のない行の出方は今の処理に合わせる。
- 左の丸（32×32）で完了。Snoozeと「Open in Asana」は、行のホバー、選択、キーボードのフォーカスのときに出す。右クリックの「Change Due Date」に、完了、Snooze、Asanaで開くも足す。
- 提案と無連絡の警告は、Todayの一番上に1行ずつまとめる（「2 focus updates to review」）。押すと中身を開き、1件ごとのReview、Reject、Open、Snooze、Dismissを残す。Rejectは戻せるなら「Undo」、戻せないなら確認を出す。
- 高さの切り替え（↕）と仕切りは、右の欄になるのでなくす。設定に高さを保存しているなら、読み込みは壊さず無視する。
- 本文の幅が840より狭いときは縦に積み、Todayを上（最大で高さの半分）、一覧を下にする。窓の最小800×500でも、どちらも送って全部見られること。

**完了とUndo（新しい動き）。** 「数秒待ってから送る」作りにはしない。待つ間に終了、非表示、更新があると、送り忘れや二重送信が起きるため。
1. 丸を押したら、その行を押せなくし、今と同じ `CompleteTaskAsync` の順で**すぐに**完了させる。確認のMessageBoxは出さない。
2. 成功したら行を消し、「“…” is done」と「Undo」の知らせを出す。失敗したら行を元に戻し、理由と「Try again」を出す。
3. UndoはAsanaなら、既にある `SetAsanaTaskCompletedAsync(gid, false)` を呼び、成功してからファイルを戻す。ローカルのタスクはファイルだけ戻す。
4. ファイルは「変えた行だけ」を戻す。`MarkTaskCompletedInFile` と `MarkLocalTaskCompletedInFile` は、変えたかどうかを返さず、失敗も画面に伝えない。特にローカルは題名が同じ行を全部変えるので、変えた行の位置と中身を返す形にし、戻す前に今もその中身のままかを確かめる。違っていたら書き換えず、「The file changed, so it wasn’t restored.」と伝える。文字コードと改行を保つ。
5. 続けて完了したら、知らせは1件ずつ別に持つ。同じタスクへの二重の操作と、Undoの連打を防ぐ。Asana SyncとUndoが重なったときの結果も確かめる。
6. Agentの `TaskCompletionUndoStore` は別の仕組みなので変えない。

ピン留めの「Clear」、「Unpin」、プロジェクトの非表示にも同じ知らせを出し、Undoで順番も含めて戻す。

### Editor
- 上の帯：プロジェクトの選択、ファイル名と「Unsaved」、`Edit / Diff`、`Update focus`（AI）、`Save`（塗り）、「…」（New decision log、Import meeting notes（AI）、Reload）。Ctrl+S、Ctrl+F、Ctrl+D、Ctrl+ホイールは今のまま。
- 左のファイルの木は初期幅240で、幅を変えられるまま。右クリックのAddとDelete、エディターの右クリックも残す。検索の帯は今の動きのまま、Enterで次、Escで閉じる。
- 下の帯は高さ32、文字12。行番号と折り返しは今のまま。文字の色と大きさは設定の値を使い続ける。

### Schedule
- 上の帯：週の範囲（22）、件数、Today、前へ、次へ。左の一覧は240、右が予定表。1枠24、9時〜18時の色分け、7時半から見せる動きは変えない。
- `WeekGridControl.xaml.cs` の `ColorMap` は、保存済みの色の名前を変えず、値だけ替える：blue #0091FF、green #30D158、orange #FF9230、purple #DB34F2、teal #00D2E0、pink #FF375F、cyan #3CD3FE、red #FF4245。
- 予定の面は、その色を24%、AppSurface0の上に重ねた不透明な色。文字は白でなくAppText。今は濃い塗りに白い文字で、orange、teal、cyanが4.5:1に届かない。角丸4、文字12。
- 外の予定（Outlook、ICS）は塗らず、AppOverlay0の輪郭だけにする。今の時刻の線はAppRed。
- ドラッグでの配置と移動、上下の端での長さの変更、範囲を選んで右クリック、終日の欄、ToolTip、Unschedule、Log Meeting Notes、Asanaとエディターで開く操作を全部残す。

### Timeline
- 上の帯：プロジェクト、期間（30 / 90 / All days のSegment）、「…」（隠したプロジェクト）。次の行に `Entries / Graph`、検索、種類のChip4つ。
- Entriesは日付ごとに見出しを付け、1行40で、種類（アイコンと言葉）120、プロジェクト120、内容。押して開く動きと、エディターで開く操作を残す。仮想化を外さない。
- Graphはマスに種類の頭文字（F・D・W、11）を入れ、Focusは SoftBlueBg、Decisionは accentFill＋白、Workは AppSurface2 にする。今の濃さは量も表しているので、量はToolTipに数で出す。日付は12で5日おき。3つの表の横送りの連動、マスを押す動き、Scopeを残す。

### Wiki
- **一覧：** カードを表にする（Domain、Project、Pages、Updated）。空のとき、作るとき、読み込み中の表示を残す。
- 上の帯：Wikiの選択（今のProjectとDomain。1つにまとめるのが難しければ2つのまま）、フォルダー、ターミナル（右クリックのAIも残す）、一覧へ戻る。その下に `Pages / Query / Lint / Prompts`。
- **Pages：** 主のボタンは `Import source`。左の木は240。右は `Read / Edit`、未保存の印、保存。読む面は最大672。ファイルを落として取り込む操作とリンクの移動を残す。
- **Query：** 答えを上、質問の欄を下に固定。答えに「AI-generated」と参照ページ。`Save as page`、新しい会話、履歴、もっと読むを残す。送るキーは今のまま。
- **Lint：** 主のボタンは `Run lint`。重さは形の違うアイコンと言葉の札。件数のChipで絞り込める（新しい動き）。
- **Prompts：** 左の5項目（Wiki schema、Import、Query、Lint、Categories）に分ける。読み取り専用の理由、AIが切れている知らせ、Repair、未保存の印を残す。`Reset to defaults` と分類の削除には確認を出す。

### Git Repos
- 列：Repository（2行目にプロジェクト）180、Remote 残り、Branch 130、Last commit 96、ボタン 96（フォルダー、ターミナル、Log）。行48。Remoteは省略したらToolTipで全文を見せる。
- 塗りは `Scan` だけ。`Copy clone script` は副。Save to CloudとLoad from Cloudは「…」。

### Asana Sync
- 左に自動の設定（Auto sync、間隔、隠したものを飛ばす、Save schedule）とログ、右に幅360の「Project settings」。保存のボタンと対象は今のまま分ける。主のボタンは `Sync now`。
- 右の欄は、ラベルを上、書き方を下に置く。Team Viewを入れたときだけ2つの欄を出す。幅の変更を残す。

### Agent Hub
- 上の帯：`Import`（フォルダーから、ZIPから）、`Export library`、`Build with AI`、`New agent`（選んでいる種類で文言を変える）、再読み込み。
- 左280に `Agents / Rules / Skills` と一覧、その下に中身と、編集、削除。組み込みのものは鍵の印と「Built-in」。
- 右に配布の表。列名は Claude、Codex、Copilot、Gemini、All。押すとすぐ反映される今の動きは変えず、「Checking a box installs it … right away.」と書く。一部だけのときは「−」。
- `Copy to all projects…` は、今 `DeploySelectionToAllProjects` が確認なしに動き、チェックのない物を**全プロジェクトから外す**ことまで行う。押したら、対象のプロジェクトの数、入れる物、外す物を形Aで見せてから動かす。

### Agent Chat
- 会話は最大672で中央。自分の発言はSoftBlueBgで右、答えは面なしで左。道具の呼び出しと結果は40の1行に畳み、押すと中身を開く。
- 承認の札は、題名に道具と対象を英語の文で書き（作れないときは今の名前を出す）、中身も見られるようにする。ApproveとRejectは同じ強さ。自動承認のチェックを残し、初期値は外したまま。
- ToolsとHistoryは右の360の欄で、同時には1つ。会話の削除には確認を出す（今はない）。送信中はSendをStopに替える。Ctrl+Enterを残す。

### Setup
- 5つのタブはSegmentに。左に入力、右360に出力を置く。実行中は `Cancel` を出力の見出しに出す。
- ArchiveとConvert tierは、Dry Runのチェックをやめ、`Preview`（塗り。`DryRun=true` で動かす）と `Archive project…`（副。形Aで確認してから `DryRun=false`）の2つにする。本番の確認では、対象の名前と動かす先を出す。どちらを押しても、直前の値が残って反対の動きにならないこと。
- 「Delete all skills first」を選んで実行するときも確認を出す。

### Settings
- 左の9項目：General（自動起動）、Hotkeys、Workspace、Editor and Wiki、Dashboard、Asana、AI、Calendar、About。今の項目を全部、どれか1つに入れる。
- **保存のしかたは変えない。** 今は、すぐ保存されるもの（AI、警告、提案など）と、項目ごとの保存、最後の `Save Settings` が混ざっている。先にどの値がどのボタンで保存されるかを表にして見せ、そのうえで置き場所を提案する。項目を移っても入力を消さない。
- AIのスイッチは、接続の確認が通るまで入れられない決まりを守る。キーとトークンは伏せたまま。
- ショートカットの欄は、押したキーを取り込む形にする（新しい動き）。3つが重なったとき、登録に失敗したときの理由を欄の下に出す。難しければ今のチェックの形のまま並べ直す。

## 6. なくしてはいけない操作

段2、4、5の終わりに、1つずつ「前の場所→今の場所」の表にして報告する。
- **全体：** Ctrl+1〜9の移動、Ctrl+K、Esc、3つのホットキー、閉じるとトレイへ、Shiftを押しながら閉じると終了、窓を画面の外へ出す仕組みとFlashBlocker、起動時の先読み。
- **Dashboard：** `DashboardPage.xaml.cs` の `On…` のハンドラー全部。右クリックのメニュー10か所（ログ、更新、フォルダー、ターミナル、ピン留め、ワークストリームのフォルダーとピン留め、ピンのChip、タスク、キューの更新）。
- **ほか：** 各ページの `Command`、`Click`、`ContextMenu`、ドラッグ、ダブルクリック、キー操作。変更の前と後で一覧を取り、差を示す。

## 7. 最後の確かめ

1. 1150×850、800×500、最大化、Windowsの表示倍率150%で、切れと重なりがない。
2. キーボードだけで、タスクの完了、Undo、プロジェクトを開く、小窓を閉じるができ、フォーカスが見える。
3. ホバー、押下、選択、無効、読み込み中、空、エラーの各状態がある。
4. AIを切った状態、プロジェクトが0件、30件、長い日本語の名前、タスクが50件で崩れない。
5. 完了：成功、失敗、Undo、Undoの失敗、続けて3件、途中で更新、途中で終了、同じ題名のローカルタスク2件。使い捨てのデータで試す。
6. 直書きの色が残っていない（代わりの値と、保存する色を除く）。文字の大きさが第2章の値だけ。
7. `dotnet publish` が通る。
8. READMEとdocsの画像と説明で、古くなったものを一覧にする。差し替えるかは私に聞く。
