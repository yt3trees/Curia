# Memory で作業を引き継ぐ

## 初期設定

1. Curia の設定先は既定で %USERPROFILE%\.curia です。旧設定や CURIA_CONFIG_DIR を使う場合も、Git・クラウド同期・共有の対象外にある個人用フォルダを使います。未登録の同期先は自動判定できません。
2. Dashboard の案件メニュー、Setup → Configure Memory、Setup の Workstreams タブの Memory ボタンから Memory を開き、案件と作業区分を選びます。(Project) は案件直下です。Connection and sharing の Work root にクライアントで開く正確なローカルディレクトリを指定します。案件直下かその配下のソースディレクトリを選び、1つの作業ルートに1つの範囲だけを割り当てます。別スコープが使用中の Work root は登録できません。ルートを変更する場合は既存の接続を先に無効にします。既存の記憶は元のルートに紐付いたままです。
3. Share task IDs and dates で接続します。タスク種別・ID・状態・優先度・期限・版が対象です。タイトルは Include titles の選択時だけ含めます。記録を自発的に受け取るには Allow intake、次の AI にも渡すには Share daily handoffs を選びます。後者は日誌の要点、未検証事項、根拠を含むため、共有可能な案件だけで使います。任意の Use MCP for intake は Allow intake と組み合わせて、引き継ぎの提出先を MCP の propose_handoff だけに限定します。MCP とファイルの両方には提出しません。
4. 双方向のプリセットは件名と引き継ぎも共有します。詳細設定で公開範囲を確認し、Save & set up で保存と配置を行います。設定だけ保存する場合は Save settings を使います。保存後、Files and previews → Preview で両製品共通の実ファイルを確認します。クライアント自身の個人メモリは対象外です。
5. Save & set up は不足している .claude/skills/curia-resume/ と .claude/skills/curia-remember/、および CLAUDE.md と .github/copilot-instructions.md の指示を新規作成します。既存ファイルは変更しません。共有または管理された作業ルートでは、接続手順の全文をその作業ルート直下の _ai-context/curia.local.md に書き、CLAUDE.md と .github/copilot-instructions.md には短い案内だけを書きます。想定外の .claude / .github ジャンクションや .github・.agents 配下の重複する Curia スキルがある場合は配置を停止します。既存の指示には Setup → Project instructions の内容を確認し、手動で統合します。設定変更後も差分を確認してください。個人の絶対パスをそのままコミットしないでください。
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

MCP を使う場合は、クライアントのローカル stdio サーバーに発行版 Curia.exe を指定します。引数は ["--curia-mcp","Sの末尾の32桁の英数字"]、作業ディレクトリは登録した Work root です。通常の Curia と同じ設定ディレクトリを使います。作業ルートを固定できない場合は使えません。タスク変更案には Allow MCP proposals、引き継ぎには Allow intake と Use MCP for intake を有効にします。

get_resume、list_tasks、propose_task_change、get_proposal_status、および有効時の propose_handoff を提供します。MCP の引き継ぎは propose_handoff の唯一の引数 handoff に、登録済みスコープと一意の request_id を持つ schema 1 の curia-remember JSON を渡します。ファイル受付とはどちらか一方だけを使い、二重提出しません。get_proposal_status で引き継ぎの状態も確認できます。変更案の例です。

```json
{"request_id":"demo-1","operation":"change_due","source":"local","id":"<ID>","version":"<version>","due_on":"2027-01-11"}
```

list_tasks の ID と版を指定します。解除は clear を true に、時刻はオフセット付き due_at を指定します。完了は complete、ローカル追加は create、空の id・version と title です。Task proposals で承認または却下します。競合時は一覧を再取得し、Applying や結果不明のまま止まったら正本を確認します。

## 移行と復旧

- 一括移行はありません。既存の context、obsidian_notes、Workstream を参照します。手書き Focus はそのまま残します。旧 project-context の終了時処理を同じ案件で二重実行しないでください。
- S 内の ledger.json から daily、memory、decision_log、MEMORY.md、history を生成します。手編集が検出されたら変更を確認し、生成物を別名に退避して Regenerate します。既存原稿は Open source in Editor から編集します。
- まず複製で同期してください。初回同期時に既存タスクファイルの .before-curia-sync.bak を保持します。復旧時は同期を止め、現行版も保管し、差分確認後に復元します。Asana の変更は別途確認が必要です。
- Asana 成功後にファイル更新が失敗したら再同期だけ行います。作成結果不明なら設定先の task-receipts に pending が残ります。Asana で未作成と確認できた場合だけ該当記録を別名に退避して再試行します。

[実装と試験の記録](collaboration-progress-ja.md)
