# Curia

[English README](README.md)

![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet)
![wpf-ui](https://img.shields.io/badge/wpf--ui-3.x-0078D4)
![Platform](https://img.shields.io/badge/platform-Windows-0078D4?logo=windows)
![License](https://img.shields.io/badge/license-MIT-green)

複数プロジェクトの横断管理、コンテキストの蓄積、そして Claude Code・GitHub Copilot・Codex・Antigravity の間での作業引き継ぎを支援する Windows 向けデスクトップアプリです。

## Claude Code / GitHub Copilot / Codex / Antigravity の間で作業を引き継ぐ

AI を切り替えても、前回の判断・検証結果・次に確認することを失わずに続きから始められます。Curia が案件・作業区分ごとの橋渡し役となり、Asana タスク・ローカルタスク・決定ログ・Memory を正本として管理します。

1. `Memory` で案件と作業区分を選び、右上の接続ボタンから、1つ以上の `Work root` (プロジェクトルートや `development/source/<repo>` 配下の複数リポジトリ) と共有範囲 (タスク参照、引き継ぎ受付、MCP / ファイル方式) を設定します。
2. `Save & set up` を押すと、`curia-resume` / `curia-remember` / `curia-task` スキルと各クライアント向け指示が配置されます。
   - `Work root` が Git リポジトリ (`development/source/<repo>` など) の場合、`CLAUDE.local.md`・`.github/instructions/curia.local.instructions.md`・`AGENTS.override.md`・`.agents/rules/curia.local.md`・`.claude/skills/curia-*`・`.agents/skills/curia-*` を配置し、`.git/info/exclude` に自動で除外登録するため、リポジトリや `.gitignore` を汚しません。
3. `Test connection` と `Copy test prompt` で両方の AI からの接続を確認したら、あとは普段の会話で「昨日の続き」と聞くだけで再開・引き継ぎできます。

詳しくは[導入・移行・復旧ガイド](docs/collaboration-ja.md)、[実装・試験記録](docs/collaboration-progress-ja.md)、[連携設計の解説ページ (HTML)](docs/curia-collaboration-ja.html)を参照してください。

```mermaid
flowchart TD
    User("ユーザー")

    subgraph Clients ["AI コーディング環境"]
        CC["Claude Code<br>(ターミナル)"]
        GH["GitHub Copilot<br>(VS Code Chat / CLI)"]
        AG["Codex / Antigravity<br>(CLI / IDE)"]
    end

    subgraph Curia ["Curia (トレイ常駐アプリ)"]
        Bridge["Memory & 引き継ぎ連携<br>(curia-resume / curia-remember / curia-task / MCP)"]
        UI["Dashboard / Editor / Memory / Wiki / Agent Hub"]
    end

    subgraph Sources ["正本データ"]
        Asana["Asana・ローカルタスク<br>(tasks.md)"]
        Context["コンテキスト・決定ログ<br>(current_focus.md / decision_log)"]
        Knowledge["Memory・Wiki<br>(Obsidian Vault / 日誌・承認済み記憶)"]
    end

    User -->|"作業指示・確認"| Clients
    User -->|"横断把握・承認"| UI

    CC <-->|"再開情報を読む<br>引き継ぎ・タスク変更案を返す"| Bridge
    GH <-->|"再開情報を読む<br>引き継ぎ・タスク変更案を返す"| Bridge
    AG <-->|"再開情報を読む<br>引き継ぎ・タスク変更案を返す"| Bridge

    Bridge <-->|"案件・根拠・権限を照合"| Sources
    UI <-->|"管理・承認・反映"| Sources
```

https://github.com/user-attachments/assets/092f578e-d4bf-4b08-90dd-7b4d151ab0a7

https://github.com/user-attachments/assets/e4eb870c-c551-449f-8ca6-264e4f168ece

## こんな人向け

- 複数プロジェクトを並行して進めている、または複雑なプロジェクトを長期運用している
- Claude Code と GitHub Copilot (VS Code Chat / CLI) を使い分けており、セッションやツールをまたいでスムーズに作業を引き継ぎたい
- `current_focus.md`、`decision_log`、Memory、Wiki を整理しながら、トレイ常駐の Dashboard から全体を俯瞰したい

Asana 連携は任意です。タスク管理ツールを使わなくても、コンテキスト管理・AI 協業ツールとして単独で動作します。

## 主要機能

| ページ | できること |
|---|---|
| Dashboard | プロジェクトヘルス一覧、カードの並び替え、Today Queue、PC 間で共有できるピン留めフォルダ、バックグラウンド Focus 更新提案 (Proposal Inbox)、What's Next 提案 |
| Editor | AvalonEdit による Markdown 編集、Diff 表示、AI によるフォーカス更新、意思決定ログ生成、会議メモの取り込み |
| Schedule | 週間スケジュール表示、ICS / Outlook カレンダー連携、予定通知 |
| Timeline | プロジェクトの最近の活動・変更履歴を時系列で確認 |
| Memory | Claude Code / GitHub Copilot / Codex / Antigravity の引き継ぎハブ。1案件での複数作業ルート併用、再開スナップショット生成、引き継ぎの自動受付 (MCP / ファイル方式)、タスク変更案の承認、日誌と長期記憶 (Fact / Lesson / Preference / Decision) の管理、`.git/info/exclude` によるリポジトリ非汚染セットアップ |
| Wiki | LLM を活用したプロジェクトナレッジベース。ソース取り込み、横断質問 (Query)、整合性チェック (Lint) |
| Git Repos | ワークスペース内の Git リポジトリと未コミット変更を再帰スキャン |
| Asana Sync | Asana タスクをプロジェクト別 / Workstream 別の `tasks.md` に同期 |
| Agent Hub | サブエージェント・コンテキストルール・スキルのライブラリ管理と、プロジェクトルート / サブフォルダ (`development/source/<repo>` 等) / グローバルへの CLI 別 (Claude Code / GitHub Copilot / Codex CLI / Antigravity) デプロイ・解除 (Git リポジトリ内へのスキル・エージェント配置時は `.git/info/exclude` を自動管理) |
| Agent Chat | プロジェクト文脈とツールを備えたアプリ内 AI チャット |
| Setup | プロジェクト作成、構成チェック、アーカイブ、Tier 変換 (full / mini)、Workstream 管理 |
| Settings | グローバルホットキー (`Ctrl+Shift+P`)、ワークスペースルート、LLM API / CLI プロバイダ設定、英語・日本語のリアルタイム切替、署名付き自動アップデート |

その他の補助機能:
- どこからでもメモやタスクを AI 分類して記録できる Global Quick Capture
- システムトレイ常駐、ポモドーロタイマー、無操作アラート
- プロジェクトやフォルダへ素早く移動できるコマンドパレット

## 画面イメージ

| Dashboard | Editor |
|---|---|
| ![](_assets/Dashboard.png) | ![](_assets/Editor.png) |

| Agent Hub | Wiki |
|---|---|
| ![](_assets/AgentHub.png) | ![](_assets/Wiki-Pages.png) |

| AI: What's Next | AI: Import Meeting Notes |
|---|---|
| <img src="_assets/ai-feature/WhatsNext.png" alt="What's Next" /> | <img src="_assets/ai-feature/ImportMeetingNotes_2.png" alt="Import Meeting Notes" /> |

全ページのスクリーンショットと操作ガイドは[画面ガイド](docs/ui-guide-ja.md)を参照してください。

## 5分で使い始める

### 1. GitHub Releases からアプリをダウンロード

- [最新の GitHub Release](https://github.com/yt3trees/Curia/releases) を開く
- `.zip` ファイルをダウンロードし、任意のフォルダに展開する (例: `C:\Tools\Curia\`)

### 2. `Curia.exe` を起動

- `Curia.exe` をダブルクリックする
- Windows SmartScreen が表示された場合は `詳細情報` -> `実行` を選択する
- 表示言語 (日本語 / 英語) は `Settings` からいつでも切り替えられます

### 3. 最初に設定する場所

`Settings` で以下を設定して保存します (Box 等の同期ストレージや Obsidian を使わない場合は、PC 上の任意のローカルフォルダを指定すれば動作します)。

- `Local Projects Root` (ローカル作業用の親フォルダ)
- `Cloud Sync Root` (クラウド同期される共有フォルダの親)
- `Obsidian Vault Root` (Obsidian の保管庫、またはメモ用フォルダの親)

保存時に必要な設定ファイルは `%USERPROFILE%\.curia\` に自動生成されます。

### 4. Asana 連携・LLM / AI 機能の初期設定 (任意)

- Asana 連携: [Asana 連携設定](docs/asana-setup-ja.md)
- LLM / AI 機能 (OpenAI / Azure OpenAI / Claude Code CLI / Antigravity / Codex CLI / GitHub Copilot CLI): [AI 機能](docs/ai-features-ja.md)

### 5. 最初のプロジェクト作成と AI 連携

1. `Setup` ページで `Project Name` (例: `TestProject`) を入力し、`Setup Project` をクリックする
2. `Dashboard` で作成されたプロジェクトを確認し、`Editor` で `current_focus.md` を編集する
3. Claude Code と GitHub Copilot で作業を引き継ぐ場合は、`Memory` 右上の接続ボタンで `Work root` を設定し、`Save & set up` をクリックする

## 前提環境

- Windows 10 / 11
- Git
- ソースからビルドする場合のみ .NET 10 SDK が必要 (リリース版は自己完結型のためランタイム不要)
- Mac 版 (macOS 13 以降、Avalonia 製) は開発中です。リリースにはまだ含まれません。.NET 10 SDK を入れた Mac で `bash Mac/Packaging/build-app.sh` を実行するとビルドできます

技術スタック: .NET 10 + WPF, wpf-ui 3.x, AvalonEdit, CommunityToolkit.Mvvm, DiffPlex

## ドキュメント

- [AI 連携の導入・移行・復旧ガイド](docs/collaboration-ja.md) - Claude Code と GitHub Copilot の接続、MCP / ファイル受付、復旧手順
- [連携設計の解説ページ (HTML)](docs/curia-collaboration-ja.html) - 引き継ぎ体験・設計意図・構成図のまとめ
- [実装・試験記録](docs/collaboration-progress-ja.md) - 実機確認の条件と結果
- [日々のワークフロー](docs/daily-workflow-ja.md) - おすすめ運用フロー、主要コンテキストファイル、機能マップ
- [AI 機能](docs/ai-features-ja.md) - LLM 設定、What's Next、Decision Log、会議メモ取り込み、Quick Capture
- [Wiki 機能](docs/wiki-features-ja.md) - プロジェクトナレッジベースの構築、質問応答、Lint による品質チェック
- [AI エージェント協業 & Agent Hub](docs/ai-agent-collaboration-ja.md) - コンテキスト運用とエージェント・ルール・スキルのライブラリ管理
- [画面ガイド](docs/ui-guide-ja.md) - 全ページのスクリーンショットと操作ガイド
- [Asana 連携設定](docs/asana-setup-ja.md) - 認証情報、同期設定、Asana Sync ページのリファレンス
- [フォルダ構成](docs/folder-layout-ja.md) - プロジェクトフォルダ構成、ジャンクション、Setup が生成するもの
- [設定リファレンス](docs/configuration-ja.md) - 設定ファイル一覧、キーボードショートカット
- [自動アップデート](docs/updates.md) - 署名付きアップデートの仕組み

## 補足

- システムトレイ常駐を前提に設計されており、`Ctrl+Shift+P` (設定変更可) でいつでも表示・非表示を切り替えられます。
- 通常の閉じる操作では終了せずトレイに格納されます。
- `Shift` キーを押しながら閉じると完全終了します。
