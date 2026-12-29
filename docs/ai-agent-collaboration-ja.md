# AIエージェント協業 (Claude Code / Codex CLI)

[< READMEに戻る](../README-ja.md)

Curia は Claude Code や Codex CLI などの AI コーディングエージェントとの協業を前提に設計されています。

## 仕組み

Curia で管理されるプロジェクトには、プロジェクトルートに `AGENTS.md` と `.claude/skills/`(および `.codex/skills/`)にスキル定義が配置されます。日付管理の作業フォルダ内でターミナルを開くと:

```
shared/_work/2026/202603/20260321_fix-login-bug/
```

Claude Code や Codex CLI は上位ディレクトリの `AGENTS.md` とスキル定義を自動的に読み込みます。これにより、エージェントは以下を把握した状態で作業を開始します:

- プロジェクト構成と主要パス
- AIコンテキストファイル(`current_focus.md`、`decision_log`、`open_issues.md`)
- Obsidian Knowledge Layer のノート
- Asana タスク(同期済みの場合)

作業ルート直下に `_ai-context/curia.local.md` がある場合、エージェントは Curia の再開と自動引き継ぎのためにそれを参照し、旧来のセッション終了処理を使いません。

## エージェントの自律的な動作

`/project-context` スキルにより、明示的なコマンドなしで以下が自動的に行われます:

| 動作 | トリガー |
|---|---|
| 意思決定ログ | 会話中のアーキテクチャ・技術選定の決定を検出 -> `decision_log/` への構造化記録を提案 |
| セッション終了 | 「ありがとう」等の区切りを検知 -> `current_focus.md` 更新を提案 |
| Obsidian ナレッジ | 作業完了後 -> セッション要約・技術メモの Obsidian への記録を提案 |
| Asana フォーカス更新 | 明示的な指示 (「update focus from Asana」) -> Asana タスク状況を `current_focus.md` に反映 |
| プロジェクト横断アクセス | `/project-context` 呼び出し -> 全プロジェクトのステータス・タスク・パスを横断参照 |

すべての提案はユーザーの承認後に書き込まれます。既存の人間が書いた内容は変更しません。

## エージェントのセッションフロー

```mermaid
flowchart TD
    A["作業フォルダでターミナルを開く"] --> B["エージェントが AGENTS.md + スキルを読み込む"]
    B --> C["current_focus.md, project_summary.md を読む"]
    C --> D["一緒に作業(コード、設計、デバッグ)"]
    D --> E["セッション終了を検知"]
    E --> F["current_focus.md 更新を提案"]
    E --> G["decision_log 記録を提案(決定があれば)"]
    E --> H["Obsidian ノート作成を提案(残す価値があれば)"]
```

## Agent Hub (マルチCLI配備)

`Agent Hub` ページは、サブエージェント定義とコンテキストルール定義をプロジェクトごと・CLIごと(`Cl` / `Cx` / `Cp` / `Gm`)に切り替えて配備するためのコントロールセンターです。

```mermaid
flowchart LR
    %% マスターライブラリ
    subgraph Library ["マスターライブラリ (再利用可能なプロンプト資産)"]
        direction TB
        A["🤖 サブエージェント<br>例: 『UI改善エキスパート』『テストコード職人』"]
        R["📜 コンテキストルール<br>例: 『C#の最新記法を使う』『マジックナンバー禁止』"]
    end

    %% Agent Hub UI
    Hub{"Agent Hub 画面<br>(使いたいツールに<br>チェックを入れるだけ)"}

    %% 各エージェントへの自動配備
    subgraph Deploy ["特定のプロジェクトフォルダ"]
        direction TB
        Cl["Claude Code 用<br>→ 'CLAUDE.md' にルールを自動追記<br>→ '.claude/agents/' に配備"]
        Cp["GitHub Copilot 等用<br>→ 'copilot-instructions.md' にルールを自動追記<br>→ '.github/agents/' に配備"]
    end

    Library -->|一度プロンプトを作れば<br>全プロジェクトで使い回せる| Hub
    Hub ==>|各CLI（Claude / Copilot / Gemini 等）の<br>専用仕様に合わせて実ファイルを自動で生成・追記| Deploy
```

https://github.com/user-attachments/assets/d97fde00-32ae-4220-90e0-9a25c34de40a

- マスターライブラリは `{Cloud Sync Root}\_config\agent_hub\` 配下 (`agents/` と `rules/`) に JSON + Markdown で保存されます。
- Agent の配備先:
  - Claude: `.claude/agents/<name>.md`
  - Codex: `.codex/agents/<name>.toml`
  - Copilot: `.github/agents/<name>.md`
  - Gemini: `.gemini/agents/<name>.md`
- Context Rule は `<!-- [AgentHub:<id>] -->` マーカーで囲って CLI 別ファイル (`CLAUDE.md`, `AGENTS.md`, `.github/copilot-instructions.md`, `GEMINI.md`) に追記/削除されるため、既存記述を壊しません。
- `.claude` / `.codex` / `.gemini` / `.github` はジャンクションを検出してリンク先へ書き込みます。
- 状態同期、サブフォルダ単位の配備、全プロジェクト一括配備、ライブラリZIPのImport/Export、AI Builder(AI機能有効時のみ)に対応しています。
- AI Builder では Agent または Context Rule のどちらを生成するかをラジオボタンで選択できます。Ctrl+Enter で Generate を実行でき、名前と説明はAIが自動補完します。
- 配備マトリクスの各行に `All` チェックボックスが追加され、全CLIをまとめて ON/OFF できます。
- Agent Hub はスキルを `.claude/skills` (Claude)、`.agents/skills` (Codex、Antigravity、Copilot CLI が読み込む共通フォルダーです。プロジェクトとフォルダーでは Antigravity も同じ場所なので、チェックが連動します)、`.github/skills` (Copilot) に配備します。グローバルでは `~/.claude/skills` (Claude)、`~/.agents/skills` (.agents)、`~/.copilot/skills` (Copilot)、`~/.gemini/config/skills` (Antigravity) に配備します。Antigravity は `~/.agents/skills` も読み込みますが、グローバルでは .agents のチェックと連動しません。
- Agent Hub 上部の ? ボタンで、ツールごとのスキルの配置先(プロジェクトとグローバル)と、ほかに読む場所の一覧を表示できます。
- ライブラリのインポートは ZIP、エージェントやスキルを含むフォルダー、スキルフォルダー (`SKILL.md` を含むフォルダー) に対応しています。保存される `.md` ファイルには YAML frontmatter が含まれるため、配備せずにそのまま利用できます。

## スキルの配置

Curia はプロジェクト設定と Memory 接続設定で同梱スキルを配置します。

- Setup の Also run AI Context Setup をチェックすると、同梱の `project-context` スキルを `.claude/skills/project-context/`、`.codex/skills/project-context/`、`.gemini/skills/project-context/`、`.github/skills/project-context/` に配置します。
- Update project-context files (-Force) は同梱の `project-context` ファイルを更新します。Restore bundled project-context files (keep other skills) は同梱の `project-context` ファイルだけを復元し、無関係なスキルやカスタムスキルを保持します。どちらも他のスキルをリセットしません。
- Setup は既存のローカル CLI フォルダを保持します。共有 CLI フォルダでは想定どおりのジャンクション先だけを再利用し、想定外のジャンクションは警告して保持します。
- Setup 成功後に Configure Memory が表示され、対象プロジェクトの Memory を開けます。Memory 共有は任意です。2つの Curia スキルを配置する前に Work root と権限を確認します。
- Memory の Install skills and instructions は不足している `.claude/skills/curia-resume/` と `.claude/skills/curia-remember/`、および `CLAUDE.md` と `.github/copilot-instructions.md` の指示を新規作成します。
- 既存ファイルは上書きしません。Setup → Project instructions の内容を確認し、手動で統合します。
- プロジェクト直下の `.claude` または `.github` が想定どおりの共有ジャンクションなら、検証済みの共有先へ書き込みます。想定外のジャンクションや `.github`・`.agents` 配下の重複する Curia スキルがある場合は配置を停止します。
- 共有または管理された作業ルートでは、接続手順の全文をその作業ルート直下の `_ai-context/curia.local.md` に書き、`CLAUDE.md` と `.github/copilot-instructions.md` には短い案内だけを書きます。エージェントは現在の作業ルート直下にある場合だけこのマッピングを読み、他のフォルダを探しません。

## 案件別の記憶と再開

[Memory の導入と移行](collaboration-ja.md) を参照してください。1つの作業ルートには1つの範囲だけを割り当てます。接続済みの範囲では旧セッション終了処理の二重実行を避けます。
