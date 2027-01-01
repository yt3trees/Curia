# Curia 協業実装記録

## 2027-01-01 作業票と curia-task

- 作業票 (task-briefs)、MCP の get_task / claim_task / update_task と作成提案の本文・担当・提案元、Windows の Tasks 画面、curia-task スキルを追加。利用方法と制限は [collaboration-ja.md](collaboration-ja.md) の「タスクをエージェントに任せる」。
- Linux で Tests/CoreTests 66 件が PASS。Core、Mac、Curia.csproj (EnableWindowsTargeting)、Tests/Collaboration はビルドのみでエラー0。Tests/Collaboration の実行、SingleFile publish、WPF の画面操作は未実施。
- 実 MCP クライアントでの登録と往復、クライアントでの curia-task の自動選択は未検証。VS Code と Copilot CLI の登録例は公式文書と照合していない。

## 2026-12-28 「昨日の続き」の双方向試験

Claude Code 2.1.358 と GitHub Copilot CLI 1.0.95 で実施。新規会話への再開入力は毎回「昨日の続き」のみ。同日中のセッション切り替えで、実際の日付変更は試していない。Curia の画面は起動せず、テスト用の案件で製品の MemoryService.Start を実行。ファイル受付を使い、各 CLI に --add-dir で該当 bridge のみを追加した。シェル実行は許可せず、提出時のみ書き込みを許可。検証対象は報告内容の引き継ぎであり、例の計算や検索処理の実装ではない。

- 初回は Claude → Copilot で丸め方と 73.5 の確認を再現。Copilot は新しい結果を返答したが提出を省略。常時指示とスキルに、利用者による確認報告と中断を明記した。
- 修正後、Claude → Copilot で 73.5 → 74 の確認を再現。Copilot に初回と同じ続報を伝えると、元の ID と版を付けて提出し、Claude は次の確認を 86.5 → 87 と回答した。反映に約19秒かかったため、受付ファイルの変更を契機に取り込みを早めた。30秒ごとの再確認も維持。
- 別案件で Copilot → Claude は「Ｐ-４１８」の数字だけを半角にする確認、Claude → Copilot は「Ａ-００９」の先頭ゼロ保持を再現。提出ファイルの最終書き込みから要約生成まで約0.48秒、約0.37秒。どちらも手動更新、承認、コマンド指定なし。実機での少数例であり発動率の保証はない。

再試験はリポジトリ直下で `dotnet run --project Tests/Collaboration/Collaboration.csproj -- --bridge-test` を実行する。毎回 obj 配下に独立した案件を作り、Work root と Bridge を表示して15分間待機する。クライアントは Work root から起動し、受け取り側に元の入力や期待値を教えず、回答と focus.generated.md を照合する。

## 設計と担当境界

- P0 接続とタスク。5章の行は TodayQueue がリンク、AsanaTaskParser が旧タグだけを解釈。両方と get_tasks の ID・版・操作条件を揃える。同期と更新の競合を防ぎ、混在ファイルは破壊的に移行しない。Dashboard / Agent Chat / Capture の更新経路を共通化。
- P1 接続。Agent Hub と埋め込み資産を調査し、Claude と Copilot で同名スキルの重複を避ける。案件別の明示許可、作業ルート確認、停止を用意。Hooks なし。
- P1 記憶。既存 Focus と Obsidian 原稿を読み取り専用の入力とし、共有可能な情報だけを別生成。起動・再開・定期処理で回収。5件上限の Focus 受付から独立した永続台帳を採用。
- P1 UI。Memory 画面と Dashboard / Wiki / Editor を接続。範囲変更時の混入を防ぐ。
- P2 訂正、除外、根拠、長期索引、承認と競合。ファイル受付は handoff 限定。任意の MCP は同じスコープの参照・提案のみ。
- 検証。架空データで設計書10章のシナリオを照合し、レビュー後に build と SingleFile publish を実行。

## 進捗

設計 HTML 全文、草案、AGENTS、README、日本語・英語の機能資料、既存配布資産を読み込み。外部クライアントの検出と提出は手動 JSON 投入と別集計する。実データ・実 Asana 更新は使用しない。

## 実装の進捗と設計上の相違

- 実装は P0 の接続・解析・ローカル更新・同期競合、P1 の記憶生成・受付・配布、P2 の承認・訂正・除外・長期索引まで Tests/Collaboration/Program.cs で確認。build 後の obj/collaboration-test.log で 53 PASS を確認。
- 配布は dotnet publish -p:PublishProfile=SingleFile が成功し bin/Publish/Curia.exe を生成。MCP stdio は initialize、list_tasks、get_proposal_status の Applied、誤った作業ディレクトリの拒否を確認。実 MCP クライアントは未使用。
- 実 CLI は Claude Code 2.1.355 と Copilot CLI 1.0.95。両方が Demo/quote の Asana 12345 と期限 2027-01-08 を読み取り。自発 JSON は「時刻が欠落するので B 案に決定。再読込テストは明日。」で各 1/1、挨拶で各 0/1。作業ルート外で --add-dir なしの別試行は Claude が拒否、Copilot は再開と事実を同時に含む入力で提出なし。--add-dir に S/bridge だけを指定し権限を許可した試行では、実配置スキルと harness の --demo MemoryService.Refresh で 3/3 自発 (Claude の検索判断から Copilot が再開 1/1、Copilot の全角テストは Review で一時停止し前回を上書きせず、その後 Keep as follow-up で別途保持、Copilot の月曜定例判断と理由から Claude が自動再開 1/1)。明示 /curia-resume は両方で 01-08 から 1 件だけローカル変更後の 01-11 とローカル ID を一致。パイロットは最新の setup と MCP 編集より前。
- 設計上の相違は Hooks なし、任意 MCP と英語 UI。Focus は読み取り専用の入力で手書き本文を変更せず、別生成物 focus.generated.md を sidecar として出力する。手書きの current_focus.md は変更されず、外部にも含まれない。受付は S\bridge\intake の新規ファイル、または任意の MCP propose_handoff のどちらか一方だけ。MCP は既定で無効、stdio と固定 Work root が条件。5 件上限の Focus 受付ではなく永続台帳から daily、memory、decision_log、MEMORY.md、history を生成。ローカル行は local ID と版で照合し、日時付き期限から日付だけへの格下げを拒否。
- 参照を確認。https://code.claude.com/docs/en/skills 、https://code.visualstudio.com/docs/agent-customization/agent-skills 、https://docs.github.com/en/copilot/how-tos/copilot-cli/customize-copilot/add-skills 、https://developers.asana.com/reference/updatetask 、https://modelcontextprotocol.io/specification/latest/basic/transports 。GitHub の mattpocock/skills、openclaw/openclaw、entireio/skills は MIT ライセンス表記を確認し、着想のみでコードは未使用。

## 検証マトリクス

| ID | 確認済み | 未確認・制約 |
|---|---|---|
| P0-A | 両 CLI が Demo/quote の 12345 と 2027-01-08 を読取。MCP stdio の initialize、list_tasks、get_proposal_status Applied、誤 cwd 拒否。実配置スキル。 | VS Code Chat、実 MCP クライアント、ライブ Asana。 |
| P1-A | Claude 判断から Copilot 再開 1/1、Copilot 判断から Claude 自動再開 1/1。明示 /curia-resume が両方でローカル ID と 01-11 を一致。shared resume allowlist と agent resume scope。 | 長期運用での転記なし確認。 |
| P1-B | 同一ルートの別 scope 拒否、workstream 分離、scope 外・パス・secret 除外、MCP 誤 scope 拒否、誤 cwd 拒否。--add-dir なしで Claude 拒否、Copilot 提出なし。 | 同名案件、読取権限なし、別ブランチ、Curia 停止の実機。 |
| P2-A | proposal の重複排除と承認必須、MCP 提案 Pending、handoff の MCP 専用重複排除と状態遷移、承認・競合・拒否・再生成。 | 実クライアント経由の往復とライブ更新 API。 |
| P2-B | 同時期限変更の競合、承認時の Applied/Conflict/Rejected、日時保持と格下げ拒否、外部変更で書込停止、成功後のローカル競合待ち。 | 別案件の受付 ID 照会の網羅と実 API 同時更新。 |
| P0-1 | URL 行と旧 ID 行が同じ 12345、High だけでは着手済みにならず未着手のまま、矛盾・ID 欠落は書込不可、get_tasks の today_queue と project。 | fixture 範囲のみ。 |
| P0-2 | 2 scope へのローカル作成、個人理由と再確認日の分離、Chat 期限変更、workstream 分離、完了・Undo、クリア、rename、日時期限、再起動後の台帳保持。 | 画面と Chat の交互操作の実 WPF、AI 無効時の画面操作 (poller と WPF 読込のみ)。 |
| P0-3 | FakeAsana で外部変更時書込なし、due_on のみ更新と無関係編集保持、成功後のローカル競合 pending、作成タイムアウトで POST 1 回、手編集保護。 | 実 Asana と実ファイル書込失敗。 |
| P0-4 | 混在ファイルの 2 回同期で件数・ID・改行・UTF16LE・メモ保持、Asana 子タスクとローカルメモ、手書き Focus 不変、手編集保護。 | .before-curia-sync.bak からの復元手順の自動検証。 |
| P1-1 | 証拠変更で Stale、訂正と履歴、AI 無効 poller の Highlights、切断で再開消去、再起動後の台帳。 | オフライン起動と最終同期日時の実画面表示。 |
| P1-2 | 個人理由・別 scope・秘密・パスを共有再開とプレビューから除外、共有 CLI 資産に設定先を書かない、手編集と外部変更を上書きしない。 | 実クライアントのプレビューと出力の全件照合。 |
| P1-C | 自発 JSON 各 1/1、挨拶各 0/1、--add-dir と権限ありで harness 経由 3/3、再開 1/1 と 1/1。提出漏れは成功に数えない。 | 縦断データ、最新 setup と MCP 編集後の再計測。 |
| P1-D | 7 件投入で重複・別 scope・不完全 JSON・パス・secret を除外、再起動と ID 衝突、拒否後の重複復活なし、MCP handoff の重複排除と状態、切断で Pending 失効。 | 既存 Focus 提案を失効させないことの専用試験、実クライアントの記録拒否。 |
| P2-1 | 除外の再生成後維持、訂正と履歴、拒否後の重複不復活、Stale 非表示、承認と再索引、catalog と共有プレビュー。 | 意味統合は未実装。 |
| P1-M | MemoryCatalogService の Preview/Daily/Focus 読取、WPF の MemoryPage の生成・Measure/Arrange と SetupPage の Measure。 | 検索・scope 切替・空/未作成/アクセス失敗の実操作、Editor を開かない導線の対話確認。 |
| P1-N | 共有プレビューと Resume の一致、許可外の個人理由・別 scope を除外、共有資産に個人設定先なし、MCP 誤 scope 拒否。 | 実クライアントのプレビューと実出力の全件照合、VS Code Chat。 |
| P2-M | 再処理で重複・拒否項目の復活なし、訂正の再索引、AI 無効でも閲覧とイベント記録、切断で再開消去。 | 縦断データと実日誌の長期再処理。 |

## 既知の制約と残課題

- エージェント別差分なし。イベントは案件と scope 単位で、エージェントごとの差分は保持しない。
- 意味統合なし。重複や類似の統合は人間の承認と拒否で扱う。
- 一括タスク承認なし。Task proposals は 1 件ずつ承認または却下。
- VS Code Chat、実 MCP クライアント、ライブ Asana、実 WPF の全対話操作、縦断データは未検証。
- パイロットは最新の setup と MCP 編集より前。最新構成での自発提出と再開の再計測が必要。
- Hooks は採用せず、任意 MCP と英語 UI のまま。Focus は focus.generated.md を sidecar として生成し、手書きの current_focus.md は変更せず外部にも含めない。
