<!-- mcp-name: io.github.bimwright/nwd-mcp -->

<p align="center">
  <img src="https://raw.githubusercontent.com/bimwright/.github/master/assets/logos/nwd-mcp.png" alt="nwd-mcp" width="160" />
</p>

<h1 align="center">nwd-mcp</h1>

<p align="center">
  面向 Autodesk Navisworks Manage 2022-2027 的本地 Model Context Protocol (MCP) 网关。
</p>

<p align="center">
  <a href="https://github.com/bimwright/nwd-mcp/actions/workflows/build.yml"><img src="https://github.com/bimwright/nwd-mcp/actions/workflows/build.yml/badge.svg" alt="build" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache%202.0-blue.svg" alt="license" /></a>
  <a href="#支持版本"><img src="https://img.shields.io/badge/Navisworks%20Manage-2022--2027-2D9B9B" alt="Navisworks Manage 2022-2027" /></a>
  <a href="#工具"><img src="https://img.shields.io/badge/MCP-45%20tools-6C47FF" alt="MCP 45 tools" /></a>
  <a href="https://github.com/bimwright/nwd-mcp/releases/latest"><img src="https://img.shields.io/github/v/release/bimwright/nwd-mcp" alt="latest release" /></a>
  <a href="https://bimwright.dev"><img src="https://img.shields.io/badge/website-bimwright.dev-0B5FFF" alt="website: bimwright.dev" /></a>
</p>

<p align="center">
  <a href="README.md">English</a> | <a href="README.vi.md">Tiếng Việt</a> | 简体中文 | <a href="README.ja.md">日本語</a>
</p>

## 概览

`nwd-mcp` 将支持 MCP 的 AI 客户端（Claude、Antigravity、Codex、Grok Build、Pi、OpenCode、Devin、Kilo、Hermes、OpenClaw 及其他 stdio MCP 客户端）通过原生 .NET API 直接连接到本地 Autodesk Navisworks Manage 2022-2027 会话。可在本地审查 BIM 协调整合模型（`.nwd`、`.nwf`、`.nwc`），查询模型树与属性，管理选择集、搜索集、视点与可见性，并运行受控 C# 脚本，无需云端中转。

| 项目 | 说明 |
|---|---|
| 宿主应用 | Autodesk Navisworks Manage 2022-2027（Windows；不支持 Freedom 与 Simulate） |
| 架构 | .NET 10 MCP stdio 服务端 + 按年份编译的 `net48` 进程内插件 |
| 本地传输 | 全年份（2022-2027）统一采用回环 TCP NDJSON，32 字节令牌认证 |
| 工具集 | 15 个工具组共 45 个类型化工具（默认全部启用），附带 C# 脚本与 ToolBaker |
| 安全控制 | `--read-only` 模式（28 个只读工具）、PID/文档绑定、`HOST_BUSY` 保护 |
| MCP 协议 | MCP stdio（ModelContextProtocol SDK 2.4.1、MCP 2026-07-28、内置 MCP Skills、`nwd_find_items` 和 `nwd_import_model` 的可选 MCP Tasks、显式权限注解、响应体积预算） |
| 许可证 | Apache-2.0 |

## 核心能力

| 领域 | 功能说明 |
|---|---|
| 模型查询与审计 | 读取文档信息、模型统计、限制深度的模型树、单构件/批量属性及按名称或属性搜索，支持 `output=file` 落盘为 JSON、NDJSON 或 SQLite。 |
| 选择与集合 | 读取、按条件选中或清空当前选择；递归列出选择集与搜索集，读取集合成员并执行搜索集。 |
| 视点与可见性 | 枚举已保存视点与文件夹，获取当前相机状态，跳转或保存视点，以及隐藏/恢复模型构件。 |
| 文件与模型整合 | 列出最近打开文件，在保护未保存更改的前提下打开模型（`discardChanges` 默认 `false`），以及附加或合并模型。 |
| C# 脚本与 ToolBaker | 在 Navisworks UI 线程同步运行 Roslyn C# 脚本（支持 `data` 与 `result_contract="task_v1"`），并将高频流程沉淀为已校验的 ToolBaker 工具。 |
| 宿主界面与报告 | 提供不抢占焦点的活动 Toast 卡片、悬停时间线、今日静音、1,000 条会话历史与持久化任务报告（`nwd_report_task_result`）。 |

## 实测与示例

全部 35 个工具已在 Navisworks Manage 2025 上完成实测（116/116 次调用全部通过，涵盖 1 MiB 响应预算与 `output=file` 落盘测试）：[2026-11-16 基准测试报告](docs/benchmarks/2026-11-16-navisworks-manage-2025.md)。

你可以立即尝试以下提示词：

- "检查当前打开的 Navisworks Manage 模型，汇总模型统计和顶层模型树节点，并列出所有已保存视点。"
- "查找名称包含 `Valve` 的构件，使用 `output=file` 将属性写入本地 SQLite 文件，并统计缺失设备标签的构件。"
- "执行 `MEP-Structural` 搜索集，选中匹配构件，切换到视点 `Level 02 Coordination`，并通过 `nwd_report_task_result` 提交审查摘要。"
- "在没有未保存更改的前提下打开最近使用的 `.nwf` 文件，列出已加载模型，并保存名为 `Agent Review` 的视点。"

## 快速开始

### 方式 1：AI Agent 辅助安装

将以下提示词粘贴到具备本地终端权限的 AI Agent（Claude、Antigravity、Codex、Grok Build、Pi、OpenCode、Devin、Kilo、Hermes、OpenClaw 等）：

```text
Check the current version of Navisworks Manage in this PC and install the BIMwright nwd-mcp latest release for me
```

### 方式 2：手动安装（Windows 安装程序或 PowerShell ZIP）

**Windows 安装程序（.exe，自 v2.6.1 起）：** 从 [GitHub Releases](https://github.com/bimwright/nwd-mcp/releases/latest) 下载 `NwdMcp.Setup-<tag>-win-x64.exe`，关闭 Navisworks Manage 后运行，然后选择 Navisworks 版本和要连接的 AI 应用。无需管理员权限。该文件尚未进行代码签名，如果 Windows 在运行前提示确认，请先与 `.sha256` 文件核对。如需卸载，请打开 **Windows 设置 -> 应用 -> 安装的应用 -> nwd-mcp**。

**PowerShell Setup ZIP：**

1. **下载最新版本：** 打开 [GitHub Releases](https://github.com/bimwright/nwd-mcp/releases/latest)，下载 `NwdMcp.Setup-<tag>-win-x64.zip` 并解压到任意文件夹。
2. **运行安装脚本：** 关闭 Navisworks Manage，在解压目录打开 PowerShell，先用 `-WhatIf` 预览再执行安装：

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1 -WhatIf
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Client claude,codex
```

`-Client` 指定要配置的 MCP 客户端；不加 `-Client` 时不会修改任何客户端配置。

3. **或从源码构建：** 克隆仓库，针对已安装的 Navisworks 年份构建插件并本地部署：

```powershell
git clone https://github.com/bimwright/nwd-mcp.git
cd nwd-mcp
dotnet build src\plugin-navis25\Bimwright.Nwd.Plugin.Navis25.csproj -c Release
powershell -ExecutionPolicy Bypass -File .\scripts\install-bundle.ps1 -Year 2025 -Configuration Release
```

**验证安装：** 将 MCP 客户端指向 `%LOCALAPPDATA%\Bimwright\nwd-mcp\server\current\nwd-mcp.exe`，重启客户端和 Navisworks Manage，打开模型后让 Agent 调用 `nwd_get_document_info`。

完整安装指南（升级、卸载、NuGet、Claude Desktop MCPB、各客户端配置）：[docs/install.md](docs/install.md) | [docs/mcp-client-wiring.md](docs/mcp-client-wiring.md)。

## 架构

```text
AI 客户端 (Claude / Antigravity / Codex / Grok Build / Pi / OpenCode / ...)
  |  stdio MCP 协议
  v
Bimwright.Nwd.Server (.NET 10 控制台网关)
  |  回环 TCP NDJSON (2022-2027) + 32 字节会话令牌
  v
Bimwright.Nwd.Plugin.NavisYY (Navisworks Manage 进程内 net48 插件)
  |  NavisworksUiThreadInvoker (主 UI 线程调度)
  v
Autodesk.Navisworks.Api (2022-2027)
```

- 双本地进程设计：`.NET 10` 服务端不依赖 Navisworks SDK，可在未安装 Navisworks 的机器上独立构建与测试。
- 统一运行时与传输：全部 6 个年份插件均面向 `net48` 并统一使用回环 TCP NDJSON（不拆分 Named Pipe）。
- 完整架构、会话发现描述符与存活校验规则：[ARCHITECTURE.md](ARCHITECTURE.md)。

## 支持版本

| 版本 | 目标框架 | 传输方式 | 验证状态 |
|---|---|---|---|
| 2022-2024 | `net48` | Loopback TCP | 已基于 Autodesk Navisworks API 参考程序集完成编译验证 |
| 2025 | `net48` | Loopback TCP | 已完成实机联调验证（35/35 工具，116/116 调用） |
| 2026-2027 | `net48` | Loopback TCP | 已基于 Autodesk Navisworks API 参考程序集完成编译验证 |

仅支持 Autodesk Navisworks Manage（不支持 Freedom 与 Simulate）。官方 Setup ZIP 预打包全部 6 个年份插件（`2022-2027`），清单见 `manifest.json`。

## 工具

| 工具组 | 默认启用 | 只读数 | 总数 | 示例工具 |
|---|---:|---:|---:|---|
| `meta` | 是 | 5 | 8 | `nwd_list_available_targets`, `nwd_switch_target`, `nwd_report_task_result`, `nwd_save_skill` |
| `files` | 是 | 1 | 1 | `nwd_list_recent_files` |
| `files_write` | 是 | 0 | 2 | `nwd_open_file`, `nwd_import_model` |
| `query` | 是 | 8 | 8 | `nwd_health_check`, `nwd_get_document_info`, `nwd_get_model_tree`, `nwd_batch_get_properties` |
| `selection` | 是 | 1 | 1 | `nwd_get_current_selection` |
| `selection_write` | 是 | 2 | 2 | `nwd_clear_selection`, `nwd_select_items_by_search` |
| `sets` | 是 | 3 | 3 | `nwd_list_sets`, `nwd_get_selection_set_items`, `nwd_execute_search_set` |
| `clash` | 是 | 2 | 2 | `nwd_list_clash_tests`, `nwd_get_clash_results` |
| `clash_write` | 是 | 0 | 3 | `nwd_create_clash_test`, `nwd_run_clash_test`, `nwd_update_clash_results` |
| `view` | 是 | 2 | 2 | `nwd_list_viewpoints`, `nwd_get_current_viewpoint` |
| `view_write` | 是 | 1 | 2 | `nwd_goto_viewpoint`, `nwd_save_viewpoint` |
| `visibility` | 是 | 0 | 2 | `nwd_hide_items`, `nwd_unhide_all` |
| `code` | 是 | 0 | 3 | `nwd_send_code`, `nwd_save_code_module`, `nwd_delete_code_module` |
| `toolbaker` | 是 | 3 | 3 | `nwd_list_baked_tools`, `nwd_list_bake_suggestions`, `nwd_create_bake_issue_draft` |
| `toolbaker_write` | 是 | 0 | 3 | `nwd_run_baked_tool`, `nwd_accept_bake_suggestion`, `nwd_dismiss_bake_suggestion` |

默认启动会注册全部 15 个工具组（**45 个工具**）。传入 `--read-only` 后按 `ReadOnly` 注解过滤（保留 **28 个工具**，包含仅影响视图/选区的临时 UI 工具，并移除所有写操作与 `nwd_send_code`）。
完整工具目录：[docs/tools.md](docs/tools.md)。基准测试：[docs/benchmarks/2026-11-16-navisworks-manage-2025.md](docs/benchmarks/2026-11-16-navisworks-manage-2025.md)。

## 安全与权限

- 仅绑定本机回环 TCP，每次会话使用随机 32 字节十六进制令牌认证，并对错误中的本地路径脱敏。
- 执行写操作前必须显式确认目标 PID 与当前文档（`nwd_switch_target(..., verify=true)`）；遇到模态对话框或 UI 线程繁忙时返回 `HOST_BUSY` 且不启动执行。
- `--read-only` 在注册阶段即移除所有写工具、目标切换与 `nwd_send_code`。
- `nwd_send_code` 默认开启，可在服务端（`--disable-send-code` / `BIMWRIGHT_NWD_ENABLE_SEND_CODE=0`）或插件侧（`BIMWRIGHT_NWD_PLUGIN_ENABLE_SEND_CODE=0`）任意一侧关闭。
- 切勿批准通配符 `mcp__nwd-mcp__*`；请使用 [docs/safety.md](docs/safety.md) 中经过测试校验的 28 个只读工具精确白名单。
- 完整安全策略、响应预算、调用日志与健康检查说明：[docs/safety.md](docs/safety.md) | [docs/configuration.md](docs/configuration.md)。

## 文档

| 文档 | 主题 |
|---|---|
| [ARCHITECTURE.md](ARCHITECTURE.md) | 进程模型、`net48` 插件、回环 TCP NDJSON 与会话发现 |
| [AGENTS.md](AGENTS.md) | AI Agent 安装与操作规范 |
| [docs/install.md](docs/install.md) | Setup ZIP、升级、卸载、NuGet、Claude Desktop MCPB 与源码构建 |
| [docs/mcp-client-wiring.md](docs/mcp-client-wiring.md) | Claude、Antigravity、Codex、Grok Build、Pi、OpenCode、Devin、Kilo、Hermes、OpenClaw 配置 |
| [docs/tools.md](docs/tools.md) | 15 个工具组全部 45 个 MCP 工具完整参考 |
| [docs/configuration.md](docs/configuration.md) | CLI 参数、环境变量、响应预算、落盘文件与调用日志 |
| [docs/safety.md](docs/safety.md) | 目标绑定、28 个只读工具白名单、权限策略、C# 脚本与健康检查 |
| [PRIVACY.md](PRIVACY.md) | 无遥测说明、关闭 GitHub 更新检查、本地数据清单与 AI 客户端边界 |
| [docs/host-ui.md](docs/host-ui.md) | 活动 Toast、今日静音、功能区控件、会话历史与 Agent 报告 |
| [docs/workflows.md](docs/workflows.md) | 推荐 BIM 协调工作流与手动冒烟测试清单 |
| [docs/toolbaker.md](docs/toolbaker.md) | ToolBaker 编译器安全策略与调度授权 |
| [docs/benchmarks/2026-11-16-navisworks-manage-2025.md](docs/benchmarks/2026-11-16-navisworks-manage-2025.md) | Navisworks Manage 2025 35 工具公开基准测试 |
| [CHANGELOG.md](CHANGELOG.md) | 版本历史与更新日志 |

问题或反馈：<https://bimwright.dev/feedback>

## bimwright 家族

| 仓库 | 适用范围 | 许可证 |
|---|---|---|
| [rvt-mcp](https://github.com/bimwright/rvt-mcp) | Autodesk Revit 2022-2027 MCP 网关 | Apache-2.0 |
| [dwg-mcp](https://github.com/bimwright/dwg-mcp) | Autodesk AutoCAD 2022-2027 MCP 网关 | Apache-2.0 |
| [nwd-mcp](https://github.com/bimwright/nwd-mcp) | Autodesk Navisworks Manage 2022-2027 MCP 网关（本仓库） | Apache-2.0 |
| [ipt-mcp](https://github.com/bimwright/ipt-mcp) | Autodesk Inventor 2022-2027 MCP 网关 | Apache-2.0 |
| [bim-wiki](https://github.com/bimwright/bim-wiki) | 双语 BIM 知识库（ISO 19650 与越南 BIM 法规） | CC-BY-SA 4.0 |

## 许可证

[Apache License 2.0](LICENSE)。Autodesk 和 Navisworks 是 Autodesk, Inc. 的注册商标；bimwright 是独立开源项目，与 Autodesk, Inc. 无隶属、赞助或背书关系。
