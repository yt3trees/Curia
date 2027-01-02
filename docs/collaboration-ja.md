# Memory で作業を引き継ぐ

## 初期設定

1. Curia の設定先は既定で %USERPROFILE%\.curia です。旧設定や CURIA_CONFIG_DIR を使う場合も、Git・クラウド同期・共有の対象外にある個人用フォルダを使います。未登録の同期先は自動判定できません。
2. Dashboard の案件メニュー、Setup → Configure Memory、Setup の Workstreams タブの Memory ボタンから Memory を開き、案件と作業区分を選びます。(Project) は案件直下です。Connection and sharing の Work root にクライアントで開く正確なローカルディレクトリを指定します。案件直下かその配下のソースディレクトリを選び、1つの作業ルートに1つの範囲だけを割り当てます。別スコープが使用中の Work root は登録できません。ルートを変更する場合は既存の接続を先に無効にします。既存の記憶は元のルートに紐付いたままです。
3. Share task IDs and dates で接続します。タスク種別・ID・状態・優先度・期限・版が対象です。タイトルは Include titles の選択時だけ含めます。記録を自発的に受け取るには Allow intake、次の AI にも渡すには Share daily handoffs を選びます。後者は日誌の要点、未検証事項、根拠を含むため、共有可能な案件だけで使います。任意の Use MCP for intake は Allow intake と組み合わせて、引き継ぎの提出先を MCP の propose_handoff だけに限定します。MCP とファイルの両方には提出しません。
4. 双方向のプリセットは件名と引き継ぎも共有します。詳細設定で公開範囲を確認し、Save & set up で保存と配置を行います。設定だけ保存する場合は Save settings を使います。保存後、Files and previews → Preview で両製品共通の実ファイルを確認します。クライアント自身の個人メモリは対象外です。
5. Save & set up は不足している .claude/skills/ の curia-resume、curia-remember、curia-task (.agents/skills/ も同じ)、および CLAUDE.md と .github/copilot-instructions.md の指示を新規作成します。既存ファイルは変更しません。共有または管理された作業ルートでは、接続手順の全文をその作業ルート直下の _ai-context/curia.local.md に書き、CLAUDE.md と .github/copilot-instructions.md には短い案内だけを書きます。想定外の .claude / .github ジャンクションや .github・.agents 配下の重複する Curia スキルがある場合は配置を停止します。既存の指示には Setup → Project instructions の内容を確認し、手動で統合します。設定変更後も差分を確認してください。個人の絶対パスをそのままコミットしないでください。
6. 設定欄に表示されたローカルディレクトリを以下では S と呼びます。クライアントには S\bridge\focus.generated.md の読み取りを許可します。ファイル受付を使う場合だけ S\bridge\intake への新規作成も許可します。Use MCP for intake ではクライアントは MCP から提出し、受付ファイルを作成しません。S 全体を共有しないでください。実機試験では両 CLI で起動時の --add-dir に S\bridge を指定し、読み書きのツール権限も許可しました。組織ポリシーを優先してください。拒否時は別経路に自動送信しません。
7. Test connection でローカルの再開ファイル、スキル、指示、受付先を確認します。Copy test prompt でテスト文をコピーし、各 AI の新規セッションに一つずつ貼ります。返答の案件と生成時刻を Preview と照合します。受付が有効なら Test handoff received と送信元を確認します。テストは通常の日誌に含めません。
8. 新規セッションで「続きを始めます。案件と期限を教えて」または /curia-resume で ID を照合します。作業ルート直下に _ai-context/curia.local.md がある場合は、この接続の案内としてだけ参照し、他のフォルダを探しません。VS Code は Agent Skills と指示ファイルの検出を確認します。インライン補完は対象外です。

## 普段の使い方

- 同じ作業ルートで「昨日の続き」と伝えます。再開情報は次の一手、関連記録最大3件、未完了タスク最大6件に絞ります。MCP の list_tasks は別途先頭100件まで返します。
- 新しい curia-remember は、前回の次の一手に対する続報に follow_up と expected_version を付けます。同じタスクまたはタスクなしで共通の根拠がある場合に照合し、次の一手を更新します。完了には根拠付きの検証結果が必要です。訂正や競合は Review に残ります。手を加えていない以前の版のスキルは Save & set up で更新します。編集済みのスキルは上書きしないため、差分がある場合は [curia-remember](../Assets/ContextCompressionLayer/skills/curia-remember/SKILL.md) と [curia-resume](../Assets/ContextCompressionLayer/skills/curia-resume/SKILL.md) を確認して統合してください。


- Curia をトレイで起動したままにします。起動、再アクティブ化、タスク変更、同期、約30秒ごとの再確認で反映します。停止中は過去の情報が残ります。生成時刻と最終同期時刻は別です。
- 方針決定、検証、中断時にエージェントが自発的に提出します。強制終了や選択漏れで会話だけの内容が失われる場合があります。必要なら /curia-remember を使います。書き込み成功は取り込み待ちを意味します。
- Handoffs and review で Fact、Lesson、Preference、Decision に分類して承認します。Correct は確認待ちに戻します。Keep as follow-up は訂正扱いになった追試を別件として残します。Reject と Exclude は再生成から除外し、原稿と履歴を保持します。根拠が変わると Stale になり、確認待ちには出さず履歴に移します。まだ必要なら新しい根拠で再提出します。
- AI に渡す記録は Memory の「AI に渡す記録」のスイッチで選びます。AI ツールも、終わった記録や誤った記録を理由付きで外せます (kind が hold の提出)。記録は残り、スイッチで戻せます。戻した記録を AI が再び外すことはできません。
- Dashboard の Check again on (private) は指定日までタスクを非表示にし、締切を変えません。Change due date は正本を変更します。Memory の Activity は個人用の再確認日や案件の活動件数です。
- Dashboard のハイライトには最新の Resume と確認待ちの Needs review が表示されます。クリックすると該当する Memory の範囲を開きます。
- Workstream の Close、Dry Run を外した Archive や Convert Tier は、対象範囲の Memory 接続を無効にします。再開や移動後は Memory から再接続します。
- AI 無効でも閲覧、日誌生成、通常のタスク操作を使えます。外部へのファイル公開は別設定です。停止するには接続をオフにして保存し、外部クライアントの許可も取り消してください。

## 任意の MCP

MCP を使う場合は、Memory 画面の「AI ツールとの接続」にある **MCP サーバー設定 (グローバル)** から、Claude Code・Codex・GitHub Copilot CLI・Antigravity へワンクリックでグローバル登録できます（手動設定や VS Code `.vscode/mcp.json` 用の設定例も同画面から確認・コピーできます）。

グローバル登録では引数 `["--curia-mcp"]` のみを指定し、クライアントを起動した作業ディレクトリに一致する有効な接続を自動で切り替えます（Curia 未接続のフォルダーではツールを 0 件として応答します）。従来の接続 ID 固定形式 `["--curia-mcp", "Sの末尾の32桁の英数字"]` も引き続き利用できます。通常の Curia と同じ設定ディレクトリを使います。作業ルートを固定できない場合は使えません。タスク変更案には Allow MCP proposals、引き継ぎには Allow intake と Use MCP for intake を有効にします。登録方法の例は [curia-task](../Assets/ContextCompressionLayer/skills/curia-task/SKILL.md) の末尾にもあります。

get_resume、list_tasks、get_proposal_status を提供します。Allow MCP proposals (画面の表示は「MCP のタスク提案を許可」) が有効なら get_task、claim_task、update_task、propose_task_change、引き継ぎの MCP 受付が有効なら propose_handoff が加わります。MCP の引き継ぎは propose_handoff の唯一の引数 handoff に、登録済みスコープと一意の request_id を持つ schema 1 の curia-remember JSON を渡します。ファイル受付とはどちらか一方だけを使い、二重提出しません。get_proposal_status で引き継ぎの状態も確認できます。変更案の例です。

```json
{"request_id":"demo-1","operation":"change_due","source":"local","id":"<ID>","version":"<version>","due_on":"2027-01-11"}
```

list_tasks の ID と版を指定します。解除は clear を true に、時刻はオフセット付き due_at を指定します。完了は complete、ローカル追加は create、空の id・version と title です。create には body (Markdown、32 KB まで)、assignee (human、agent:any、agent:<kind>)、origin_task (提案元の作業票 ID) も指定できます。秘密情報らしい値を含む本文は拒否します。未承認の create 提案は1接続につき5件までです。同じ request_id と内容の再送は同じ提案として扱います。Task proposals で本文・担当・提案元を確認して、承認または却下します。競合時は一覧を再取得し、Applying や結果不明のまま止まったら正本を確認します。

## タスクをエージェントに任せる

### 作業票

タスク1件の詳細 (作業票) は、案件の Obsidian フォルダーの obsidian_notes/task-briefs/<ID>.md に置きます。Workstream では tasks.md と同じ場所の task-briefs/ です。ID は T-YYMMDD-xxx の形式です。本文の見出しは「目的」「背景」「受け入れ条件」「制約・禁止事項」「進め方のヒント」「引き継ぎメモ」です。タスク追加画面で詳細や担当を入れるか、Tasks 画面で詳細を書くと作られます。完了の正は従来どおり tasks.md の行です。

状態は todo (未着手)、doing (進行中)、blocked (ブロック)、review (確認待ち)、done (完了)、cancelled (取り消し) です。担当は human、agent:any、agent:<kind> (claude_code、copilot、codex、antigravity など)、または空です。エージェントに配るのは、担当がエージェントで未完了の作業票だけです (1接続につき最大100件)。

### Tasks 画面

ナビゲーションの「タスク」で、状態・案件・担当の絞り込みと検索ができます。詳細では本文の表示と編集、受け入れ条件のチェック状況 (申告)、進捗の履歴、成果物を確認します。完了の承認、差し戻し、ブロックの解除、着手の解放はあなたの操作です。Dashboard の Today からも詳細を開け、確認待ちの件数が表示されます。Tasks 画面は Windows 版のみで、Mac 版にはまだありません。

### 流れ

エージェントには Save & set up で配置される [curia-task](../Assets/ContextCompressionLayer/skills/curia-task/SKILL.md) スキルを使わせます。

1. list_tasks で作業票の ID (brief=)、状態、担当を確認し、get_task で本文、受け入れ条件、依存、引き継ぎメモ、進捗の記録を読みます。題名は Include titles の選択時だけ含めますが、get_task の本文はそのまま渡ります。
2. claim_task で着手します。未着手で、担当が一致し、依存先が完了し、受け入れ条件があるものだけです。着手番号と2時間の期限が返ります。
3. update_task で記録します。progress は期限を記録時点の2時間後に延ばします。blocked、handoff、submit は着手を終わらせ、作業票はそれぞれブロック、未着手、確認待ちになります。区切りの記録は引き継ぎメモにも追記します。
4. Tasks 画面で確認待ちを承認するか、理由を付けて差し戻します。エージェントは完了にできません。ローカルタスクは承認で tasks.md の行も完了にします。Asana のタスクは Asana も行も変えないので、Asana 側で完了にしてください。

新しいタスクの作成と本文の指定は提案だけで、Memory の Task proposals で承認してから作られます。担当タスクの着手、進捗、引き継ぎ、完了報告に承認は要りません。curia-task はタスクの進捗と引き継ぎ、curia-remember はタスクを越えて残す決定と学びに使い、同じ内容を両方に提出しません。

### 反映と期限

MCP が返す pending は、記録を保存して Curia の取り込みを待っている状態です。Curia の起動中に取り込みます。期限切れの着手は「応答なし」と表示するだけで自動では解放せず、以後の記録を受け付けません。Tasks 画面の「着手を解放」で解放します。

### 制限

- エージェントは Curia と同じ PC で、stdio の MCP から使います。ネットワーク越しや別の PC からは使えません。
- 着手の持ち主はエージェントの種類で判定します。同じ種類の別セッションは区別できません。種類は呼び出し側の自己申告です。
- 着手と進捗の記録ファイルは接続フォルダーに残り続けます。
- 秘密情報の検出は簡易で、すべては防げません。あなたが直接書いた本文は検査しません。
- 実際の MCP クライアントとの接続と、クライアントでの curia-task の自動選択は未検証です。
- 指示ファイルは既存のものを書き換えません。以前に配置した接続でタスクの MCP を使っている場合、Test connection は指示の差分を報告します。Setup → Project instructions の内容を確認して手で統合してください。

## 移行と復旧

- 一括移行はありません。既存の context、obsidian_notes、Workstream を参照します。手書き Focus はそのまま残します。旧 project-context の終了時処理を同じ案件で二重実行しないでください。
- S 内の ledger.json から daily、memory、decision_log、MEMORY.md、history を生成します。手編集が検出されたら変更を確認し、生成物を別名に退避して Regenerate します。既存原稿は Open source in Editor から編集します。
- まず複製で同期してください。初回同期時に既存タスクファイルの .before-curia-sync.bak を保持します。復旧時は同期を止め、現行版も保管し、差分確認後に復元します。Asana の変更は別途確認が必要です。
- Asana 成功後にファイル更新が失敗したら再同期だけ行います。作成結果不明なら設定先の task-receipts に pending が残ります。Asana で未作成と確認できた場合だけ該当記録を別名に退避して再試行します。

[実装と試験の記録](collaboration-progress-ja.md)
