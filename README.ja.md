<!-- mcp-name: io.github.bimwright/nwd-mcp -->

<p align="center">
  <img src="https://raw.githubusercontent.com/bimwright/.github/master/assets/logos/nwd-mcp.png" alt="nwd-mcp" width="160" />
</p>

<h1 align="center">nwd-mcp</h1>

<p align="center">
  Autodesk Navisworks Manage 2022-2027 向けローカル Model Context Protocol (MCP) ゲートウェイ。
</p>

<p align="center">
  <a href="https://github.com/bimwright/nwd-mcp/actions/workflows/build.yml"><img src="https://github.com/bimwright/nwd-mcp/actions/workflows/build.yml/badge.svg" alt="build" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache%202.0-blue.svg" alt="license" /></a>
  <a href="#対応バージョン"><img src="https://img.shields.io/badge/Navisworks%20Manage-2022--2027-2D9B9B" alt="Navisworks Manage 2022-2027" /></a>
  <a href="#ツール"><img src="https://img.shields.io/badge/MCP-45%20tools-6C47FF" alt="MCP 45 tools" /></a>
  <a href="https://github.com/bimwright/nwd-mcp/releases/latest"><img src="https://img.shields.io/github/v/release/bimwright/nwd-mcp" alt="latest release" /></a>
  <a href="https://bimwright.dev"><img src="https://img.shields.io/badge/website-bimwright.dev-0B5FFF" alt="website: bimwright.dev" /></a>
</p>

<p align="center">
  <a href="README.md">English</a> | <a href="README.vi.md">Tiếng Việt</a> | <a href="README.zh-CN.md">简体中文</a> | 日本語
</p>

## 概要

`nwd-mcp` は、MCP 対応 AI クライアント（Claude、Antigravity、Codex、Grok Build、Pi、OpenCode、Devin、Kilo、Hermes、OpenClaw などの stdio MCP クライアント）をネイティブ .NET API 経由でローカルの Autodesk Navisworks Manage 2022-2027 セッションへ直接接続します。クラウド中継なしで統合 BIM モデル（`.nwd`、`.nwf`、`.nwc`）のモデルツリーやプロパティ照会、選択セット、ビューポイント、表示制御、C# スクリプト実行を行えます。

| 項目 | 詳細 |
|---|---|
| ホストアプリ | Autodesk Navisworks Manage 2022-2027（Windows。Freedom と Simulate は非対応） |
| アーキテクチャ | .NET 10 MCP stdio サーバー + 年別 `net48` インプロセスプラグイン |
| ローカル通信 | 全バージョン（2022-2027）共通のループバック TCP NDJSON（32 バイトトークン認証） |
| ツール構成 | 15 ツールセット計 45 ツール（既定で全有効）、C# スクリプトと ToolBaker 対応 |
| 安全制御 | `--read-only`（読み取り専用 28 ツール）、PID/ドキュメント固定、`HOST_BUSY` 保護 |
| MCP プロトコル | MCP stdio（ModelContextProtocol SDK 2.4.1、MCP 2026-07-28、同梱 MCP Skills、`nwd_find_items` と `nwd_import_model` のオプトイン MCP Tasks、権限アノテーション、応答サイズ上限） |
| ライセンス | Apache-2.0 |

## 主な機能

| 分野 | できること |
|---|---|
| モデル照会と監査 | ドキュメント情報、モデル統計、深さ制限付きモデルツリー、単一/一括プロパティ、条件検索を実行し、`output=file` で JSON / NDJSON / SQLite へ出力。 |
| 選択とセット | 現在の選択取得、検索選択、選択解除、選択セット/検索セットの再帰一覧、メンバー取得、検索セット実行。 |
| ビューポイントと表示 | 保存済みビューポイント一覧、現在のカメラ取得、移動/保存、要素の非表示および全表示復元。 |
| ファイルと統合 | 最近使用したファイル一覧、未保存変更を保護したモデル開く（`discardChanges` 既定 `false`）、モデルの追加/マージ。 |
| C# スクリプトと ToolBaker | Navisworks UI スレッド上で Roslyn C# を同期実行（`data` と `result_contract="task_v1"` 対応）。反復手順を ToolBaker ツール化。 |
| ホスト UI とレポート | フォーカスを奪わないアクティビティトースト、ホバータイムライン、当日ミュート、1,000 件の履歴、保存済みタスクレポート（`nwd_report_task_result`）。 |

## 検証とプロンプト例

Navisworks Manage 2025 上で全 35 ツールを実機検証済み（116/116 コール成功、1 MiB 応答上限および `output=file` 出力検証を含む）：[2026-11-16 ベンチマーク記録](docs/benchmarks/2026-11-16-navisworks-manage-2025.md)。

すぐに試せるプロンプト例：

- "開いている Navisworks Manage モデルを調査し、モデル統計、最上位ツリーノード、保存済みビューポイント一覧をまとめて。"
- "名前に `Valve` を含む要素を検索し、`output=file` でプロパティをローカル SQLite に出力してタグ未設定要素を抽出して。"
- "検索セット `MEP-Structural` を実行して一致要素を選択し、ビューポイント `Level 02 Coordination` へ移動して `nwd_report_task_result` で報告して。"
- "未保存の変更がない場合のみ最新の `.nwf` ファイルを開き、読み込み済みモデルを確認して `Agent Review` ビューポイントを保存して。"

## クイックスタート

### 方法 1：AI エージェントによる自動インストール

ローカル端末アクセス権を持つ AI エージェント（Claude、Antigravity、Codex、Grok Build、Pi、OpenCode、Devin、Kilo、Hermes、OpenClaw など）に次のプロンプトを貼り付けます：

```text
Check the current version of Navisworks Manage in this PC and install the BIMwright nwd-mcp latest release for me
```

### 方法 2：手動インストール（Windows Setup または PowerShell ZIP）

**Windows Setup（.exe、v2.6.1 以降）：** [GitHub Releases](https://github.com/bimwright/nwd-mcp/releases/latest) から `NwdMcp.Setup-<tag>-win-x64.exe` をダウンロードし、Navisworks Manage を終了してから実行し、Navisworks のバージョンと接続する AI アプリを選択します。管理者権限は不要です。まだコード署名がないため、実行前に Windows が確認を求めた場合は `.sha256` ファイルと照合してください。削除するには **Windows の設定 -> アプリ -> インストールされているアプリ -> nwd-mcp** を開きます。

**PowerShell Setup ZIP：**

1. **最新リリースを取得：** [GitHub Releases](https://github.com/bimwright/nwd-mcp/releases/latest) から `NwdMcp.Setup-<tag>-win-x64.zip` をダウンロードし、任意のフォルダへ展開します。
2. **インストーラーを実行：** Navisworks Manage を終了し、展開フォルダで PowerShell を開いて `-WhatIf` で確認後にインストールします：

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1 -WhatIf
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Client claude,codex
```

`-Client` で設定する MCP クライアントを指定します。指定しない場合、クライアント設定は変更されません。

3. **ソースからビルドする場合：** リポジトリをクローンし、対象年のプラグインをビルドしてローカル配置します：

```powershell
git clone https://github.com/bimwright/nwd-mcp.git
cd nwd-mcp
dotnet build src\plugin-navis25\Bimwright.Nwd.Plugin.Navis25.csproj -c Release
powershell -ExecutionPolicy Bypass -File .\scripts\install-bundle.ps1 -Year 2025 -Configuration Release
```

**動作確認：** MCP クライアントに `%LOCALAPPDATA%\Bimwright\nwd-mcp\server\current\nwd-mcp.exe` を登録し、クライアントと Navisworks Manage を再起動してモデルを開き、`nwd_get_document_info` の実行を依頼してください。

詳細なセットアップ（アップグレード、アンインストール、NuGet、Claude Desktop MCPB、各クライアント設定）：[docs/install.md](docs/install.md) | [docs/mcp-client-wiring.md](docs/mcp-client-wiring.md)。

## アーキテクチャ

```text
AI クライアント (Claude / Antigravity / Codex / Grok Build / Pi / OpenCode / ...)
  |  stdio 経由 MCP
  v
Bimwright.Nwd.Server (.NET 10 コンソールゲートウェイ)
  |  ループバック TCP NDJSON (2022-2027) + 32 バイトセッショントークン
  v
Bimwright.Nwd.Plugin.NavisYY (Navisworks Manage 内 net48 プラグイン)
  |  NavisworksUiThreadInvoker (メイン UI スレッドへディスパッチ)
  v
Autodesk.Navisworks.Api (2022-2027)
```

- 2 プロセス構成：`.NET 10` サーバーは Navisworks SDK に依存せず、Navisworks 未導入環境でもビルドおよびテスト可能です。
- 統一ランタイムと通信方式：全 6 バージョンのプラグインが `net48` 対象で、ループバック TCP NDJSON を共通使用します（Named Pipe 分岐なし）。
- 設計詳細、検出ディスクリプタ、生存確認ルール：[ARCHITECTURE.md](ARCHITECTURE.md)。

## 対応バージョン

| バージョン | ターゲットフレームワーク | 通信方式 | 検証状況 |
|---|---|---|---|
| 2022-2024 | `net48` | Loopback TCP | Autodesk Navisworks API 参照アセンブリでビルド検証済み |
| 2025 | `net48` | Loopback TCP | 実機検証済み（35/35 ツール、116/116 コール） |
| 2026-2027 | `net48` | Loopback TCP | Autodesk Navisworks API 参照アセンブリでビルド検証済み |

Autodesk Navisworks Manage 専用です（Freedom および Simulate は非対応）。リリース Setup ZIP には 2022-2027 の全 6 バージョン用プラグインが同梱され、`manifest.json` に記載されます。

## ツール

| ツールセット | 既定 | 読取専用 | 件数 | 主なツール |
|---|---:|---:|---:|---|
| `meta` | 有効 | 5 | 8 | `nwd_list_available_targets`, `nwd_switch_target`, `nwd_report_task_result`, `nwd_save_skill` |
| `files` | 有効 | 1 | 1 | `nwd_list_recent_files` |
| `files_write` | 有効 | 0 | 2 | `nwd_open_file`, `nwd_import_model` |
| `query` | 有効 | 8 | 8 | `nwd_health_check`, `nwd_get_document_info`, `nwd_get_model_tree`, `nwd_batch_get_properties` |
| `selection` | 有効 | 1 | 1 | `nwd_get_current_selection` |
| `selection_write` | 有効 | 2 | 2 | `nwd_clear_selection`, `nwd_select_items_by_search` |
| `sets` | 有効 | 3 | 3 | `nwd_list_sets`, `nwd_get_selection_set_items`, `nwd_execute_search_set` |
| `clash` | 有効 | 2 | 2 | `nwd_list_clash_tests`, `nwd_get_clash_results` |
| `clash_write` | 有効 | 0 | 3 | `nwd_create_clash_test`, `nwd_run_clash_test`, `nwd_update_clash_results` |
| `view` | 有効 | 2 | 2 | `nwd_list_viewpoints`, `nwd_get_current_viewpoint` |
| `view_write` | 有効 | 1 | 2 | `nwd_goto_viewpoint`, `nwd_save_viewpoint` |
| `visibility` | 有効 | 0 | 2 | `nwd_hide_items`, `nwd_unhide_all` |
| `code` | 有効 | 0 | 3 | `nwd_send_code`, `nwd_save_code_module`, `nwd_delete_code_module` |
| `toolbaker` | 有効 | 3 | 3 | `nwd_list_baked_tools`, `nwd_list_bake_suggestions`, `nwd_create_bake_issue_draft` |
| `toolbaker_write` | 有効 | 0 | 3 | `nwd_run_baked_tool`, `nwd_accept_bake_suggestion`, `nwd_dismiss_bake_suggestion` |

既定起動では全 15 ツールセット（**45 ツール**）が有効です。`--read-only` を指定すると `ReadOnly` アノテーションに基づきフィルタされ（**28 ツール**）、一時的なカメラ/選択操作を残しつつ書き込み系と `nwd_send_code` を除外します。
全ツール一覧：[docs/tools.md](docs/tools.md)。ベンチマーク：[docs/benchmarks/2026-11-16-navisworks-manage-2025.md](docs/benchmarks/2026-11-16-navisworks-manage-2025.md)。

## 安全性と権限

- ローカル限定のループバック TCP 通信をセッションごとのランダム 32 バイト 16 進トークンで認証し、エラー内のローカルパスをサニタイズします。
- 書き込み実行前には対象 PID と開いているドキュメントの明示確認（`nwd_switch_target(..., verify=true)`）が必要です。モーダルダイアログ等で UI がビジーな場合は実行せず `HOST_BUSY` を返します。
- `--read-only` は登録時に全書き込みツール、ターゲット切替、および `nwd_send_code` を除外します。
- `nwd_send_code` は既定で有効ですが、サーバー側（`--disable-send-code` / `BIMWRIGHT_NWD_ENABLE_SEND_CODE=0`）またはプラグイン側（`BIMWRIGHT_NWD_PLUGIN_ENABLE_SEND_CODE=0`）のいずれかで無効化できます。
- 広範なワイルドカード `mcp__nwd-mcp__*` は許可せず、[docs/safety.md](docs/safety.md) にあるテスト検証済み 28 ツールの読み取り専用許可リストを使用してください。
- セキュリティ、応答上限、呼び出しログ、ヘルスチェックの詳細：[docs/safety.md](docs/safety.md) | [docs/configuration.md](docs/configuration.md)。

## ドキュメント

| ドキュメント | 内容 |
|---|---|
| [ARCHITECTURE.md](ARCHITECTURE.md) | プロセス構成、`net48` プラグイン、ループバック TCP NDJSON、セッション検出 |
| [AGENTS.md](AGENTS.md) | AI エージェント向けインストールおよび運用ガイド |
| [docs/install.md](docs/install.md) | Setup ZIP、アップグレード、アンインストール、NuGet、Claude Desktop MCPB、ソースビルド |
| [docs/mcp-client-wiring.md](docs/mcp-client-wiring.md) | Claude、Antigravity、Codex、Grok Build、Pi、OpenCode、Devin、Kilo、Hermes、OpenClaw 設定 |
| [docs/tools.md](docs/tools.md) | 15 ツールセット全 45 MCP ツールの詳細リファレンス |
| [docs/configuration.md](docs/configuration.md) | CLI フラグ、環境変数、応答上限、スピル出力、呼び出しログ |
| [docs/safety.md](docs/safety.md) | ターゲット固定、28 ツール許可リスト、権限、C# スクリプト、ヘルスチェック |
| [PRIVACY.md](PRIVACY.md) | テレメトリなし、GitHub 更新確認の無効化、ローカル保存データ一覧、AI クライアント境界 |
| [docs/host-ui.md](docs/host-ui.md) | アクティビティトースト、当日ミュート、リボン操作、セッション履歴、レポート |
| [docs/workflows.md](docs/workflows.md) | 推奨 BIM コーディネーション手順と手動スモークテスト |
| [docs/toolbaker.md](docs/toolbaker.md) | ToolBaker コンパイラ安全ポリシーと実行認可 |
| [docs/benchmarks/2026-11-16-navisworks-manage-2025.md](docs/benchmarks/2026-11-16-navisworks-manage-2025.md) | Navisworks Manage 2025 全 35 ツール公開ベンチマーク |
| [CHANGELOG.md](CHANGELOG.md) | バージョン履歴とリリースノート |

問題・フィードバック：<https://bimwright.dev/feedback>

## bimwright ファミリー

| リポジトリ | 対象 | ライセンス |
|---|---|---|
| [rvt-mcp](https://github.com/bimwright/rvt-mcp) | Autodesk Revit 2022-2027 MCP ゲートウェイ | Apache-2.0 |
| [dwg-mcp](https://github.com/bimwright/dwg-mcp) | Autodesk AutoCAD 2022-2027 MCP ゲートウェイ | Apache-2.0 |
| [nwd-mcp](https://github.com/bimwright/nwd-mcp) | Autodesk Navisworks Manage 2022-2027 MCP ゲートウェイ（本リポジトリ） | Apache-2.0 |
| [ipt-mcp](https://github.com/bimwright/ipt-mcp) | Autodesk Inventor 2022-2027 MCP ゲートウェイ | Apache-2.0 |
| [bim-wiki](https://github.com/bimwright/bim-wiki) | バイリンガル BIM ナレッジベース（ISO 19650 およびベトナム BIM 規制） | CC-BY-SA 4.0 |

## ライセンス

[Apache License 2.0](LICENSE)。Autodesk および Navisworks は Autodesk, Inc. の登録商標です。bimwright は独立したオープンソースプロジェクトであり、Autodesk, Inc. と提携、協賛、または承認関係にありません。
