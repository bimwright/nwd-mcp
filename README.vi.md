<!-- mcp-name: io.github.bimwright/nwd-mcp -->

<p align="center">
  <img src="https://raw.githubusercontent.com/bimwright/.github/master/assets/logos/nwd-mcp.png" alt="nwd-mcp" width="160" />
</p>

<h1 align="center">nwd-mcp</h1>

<p align="center">
  Cổng Model Context Protocol (MCP) cục bộ cho Autodesk Navisworks Manage 2022-2027.
</p>

<p align="center">
  <a href="https://github.com/bimwright/nwd-mcp/actions/workflows/build.yml"><img src="https://github.com/bimwright/nwd-mcp/actions/workflows/build.yml/badge.svg" alt="build" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache%202.0-blue.svg" alt="license" /></a>
  <a href="#phiên-bản-hỗ-trợ"><img src="https://img.shields.io/badge/Navisworks%20Manage-2022--2027-2D9B9B" alt="Navisworks Manage 2022-2027" /></a>
  <a href="#công-cụ"><img src="https://img.shields.io/badge/MCP-45%20tools-6C47FF" alt="MCP 45 tools" /></a>
  <a href="https://github.com/bimwright/nwd-mcp/releases/latest"><img src="https://img.shields.io/github/v/release/bimwright/nwd-mcp" alt="latest release" /></a>
  <a href="https://bimwright.dev"><img src="https://img.shields.io/badge/website-bimwright.dev-0B5FFF" alt="website: bimwright.dev" /></a>
</p>

<p align="center">
  <a href="README.md">English</a> | Tiếng Việt | <a href="README.zh-CN.md">简体中文</a> | <a href="README.ja.md">日本語</a>
</p>

## Tổng quan

`nwd-mcp` kết nối các AI client hỗ trợ MCP (Claude, Antigravity, Codex, Grok Build, Pi, OpenCode, Devin, Kilo, Hermes, OpenClaw và các stdio MCP client khác) trực tiếp tới phiên Autodesk Navisworks Manage 2022-2027 cục bộ qua .NET API nguyên bản. Kiểm tra mô hình phối hợp BIM (`.nwd`, `.nwf`, `.nwc`), truy vấn cây mô hình và thuộc tính, làm việc với tập chọn, góc nhìn (viewpoints), trạng thái ẩn/hiện và chạy C# script có kiểm soát hoàn toàn trên máy bạn.

| Hạng mục | Chi tiết |
|---|---|
| Ứng dụng host | Autodesk Navisworks Manage 2022-2027 (Windows; không hỗ trợ Freedom và Simulate) |
| Kiến trúc | MCP stdio server .NET 10 + plug-in in-process `net48` cho từng năm Navisworks |
| Kênh cục bộ | Loopback TCP NDJSON cho mọi năm (2022-2027), xác thực bằng token 32 byte |
| Bề mặt công cụ | 45 công cụ trên 15 toolset (bật hết mặc định), kèm C# scripting và ToolBaker |
| Kiểm soát an toàn | Chế độ `--read-only` (28 công cụ chỉ đọc), ghim PID/tài liệu, bảo vệ `HOST_BUSY` |
| Giao thức MCP | MCP stdio (ModelContextProtocol SDK 2.4.1, MCP 2026-07-28, MCP Skills đóng gói sẵn, MCP Tasks tùy chọn cho `nwd_find_items` và `nwd_import_model`, annotation phân quyền rõ ràng, ngân sách phản hồi) |
| Giấy phép | Apache-2.0 |

## Năng lực chính

| Nhóm tính năng | Khả năng thực hiện |
|---|---|
| Truy vấn và kiểm tra | Đọc thông tin tài liệu, thống kê mô hình, cây mô hình giới hạn độ sâu, thuộc tính đơn lẻ/hàng loạt và tìm kiếm phần tử kèm `output=file` xuất JSON, NDJSON hoặc SQLite. |
| Chọn và tập chọn | Đọc, chọn theo tìm kiếm hoặc xóa chọn hiện tại; liệt kê đệ quy selection/search sets, lấy danh sách phần tử và thực thi search set. |
| Viewpoints và ẩn/hiện | Liệt kê viewpoints và thư mục, xem camera hiện tại, di chuyển hoặc lưu viewpoint mới, ẩn/hiện phần tử mô hình. |
| Tệp và ghép mô hình | Liệt kê tệp mở gần đây, mở mô hình có bảo vệ thay đổi chưa lưu (`discardChanges` mặc định `false`), append hoặc merge mô hình. |
| C# scripting và ToolBaker | Chạy C# Roslyn đồng bộ trên UI thread của Navisworks với `data` và `result_contract="task_v1"`, chuyển workflow lặp lại thành công cụ ToolBaker đã xác minh. |
| Giao diện host và báo cáo | Thẻ hoạt động (toast) không chiếm focus, timeline khi di chuột, Pause for today, lịch sử 1.000 lệnh và báo cáo tác vụ đã lưu (`nwd_report_task_result`). |

## Minh họa

Đã xác minh thực tế toàn bộ 35 công cụ (116/116 lệnh đạt, gồm kiểm tra ngân sách 1 MiB và xuất tệp `output=file`) trên Navisworks Manage 2025: [báo cáo benchmark 2026-11-16](docs/benchmarks/2026-11-16-navisworks-manage-2025.md).

Một số câu lệnh bạn có thể thử ngay:

- "Kiểm tra mô hình Navisworks Manage đang mở, tóm tắt thống kê mô hình, các nút cấp đầu của cây mô hình và liệt kê toàn bộ saved viewpoints."
- "Tìm mọi phần tử có tên chứa `Valve`, xuất thuộc tính ra tệp SQLite cục bộ bằng `output=file` và liệt kê các phần tử thiếu mã thiết bị."
- "Chạy search set `MEP-Structural`, chọn các phần tử khớp, chuyển tới viewpoint `Level 02 Coordination` và gửi báo cáo qua `nwd_report_task_result`."
- "Mở tệp `.nwf` gần nhất (chỉ khi không có thay đổi chưa lưu), kiểm tra các mô hình đã nạp và lưu viewpoint tên `Agent Review`."

## Bắt đầu nhanh

### Tùy chọn 1: Cài đặt qua AI agent

Dán prompt sau vào AI agent có quyền chạy terminal cục bộ (Claude, Antigravity, Codex, Grok Build, Pi, OpenCode, Devin, Kilo, Hermes, OpenClaw, ...):

```text
Check the current version of Navisworks Manage in this PC and install the BIMwright nwd-mcp latest release for me
```

### Tùy chọn 2: Cài đặt thủ công (Windows Setup hoặc PowerShell ZIP)

**Windows Setup (.exe, từ v2.6.1):** tải `NwdMcp.Setup-<tag>-win-x64.exe` từ [GitHub Releases](https://github.com/bimwright/nwd-mcp/releases/latest), đóng Navisworks Manage, chạy file, rồi chọn phiên bản Navisworks và các ứng dụng AI cần kết nối. Không cần quyền quản trị. File chưa có chữ ký số, nên hãy đối chiếu với file `.sha256` nếu Windows hỏi lại trước khi chạy. Muốn gỡ, vào **Windows Settings -> Apps -> Installed apps -> nwd-mcp**.

**PowerShell Setup ZIP:**

1. **Tải bản phát hành mới nhất:** mở [GitHub Releases](https://github.com/bimwright/nwd-mcp/releases/latest), tải `NwdMcp.Setup-<tag>-win-x64.zip` và giải nén vào một thư mục.
2. **Chạy trình cài đặt:** đóng Navisworks Manage, mở PowerShell tại thư mục vừa giải nén, xem trước với `-WhatIf` rồi cài đặt:

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1 -WhatIf
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Client claude,codex
```

`-Client` chọn các MCP client cần cấu hình; không có `-Client` thì cấu hình của mọi client giữ nguyên.

3. **Hoặc biên dịch từ mã nguồn:** clone kho mã, build plug-in cho năm Navisworks của bạn và triển khai cục bộ:

```powershell
git clone https://github.com/bimwright/nwd-mcp.git
cd nwd-mcp
dotnet build src\plugin-navis25\Bimwright.Nwd.Plugin.Navis25.csproj -c Release
powershell -ExecutionPolicy Bypass -File .\scripts\install-bundle.ps1 -Year 2025 -Configuration Release
```

**Xác minh:** trỏ MCP client tới `%LOCALAPPDATA%\Bimwright\nwd-mcp\server\current\nwd-mcp.exe`, khởi động lại client và Navisworks Manage, mở một mô hình rồi yêu cầu agent chạy `nwd_get_document_info`.

Hướng dẫn chi tiết (nâng cấp, gỡ cài đặt, NuGet, Claude Desktop MCPB, cấu hình từng client): [docs/install.md](docs/install.md) | [docs/mcp-client-wiring.md](docs/mcp-client-wiring.md).

## Kiến trúc

```text
AI Client (Claude / Antigravity / Codex / Grok Build / Pi / OpenCode / ...)
  |  MCP qua stdio
  v
Bimwright.Nwd.Server (cổng console .NET 10)
  |  Loopback TCP NDJSON (2022-2027) + token phiên 32 byte
  v
Bimwright.Nwd.Plugin.NavisYY (add-in net48 theo từng năm trong Navisworks Manage)
  |  NavisworksUiThreadInvoker (điều phối trên UI thread chính)
  v
Autodesk.Navisworks.Api (2022-2027)
```

- Hai tiến trình cục bộ: server `.NET 10` không phụ thuộc SDK Navisworks nên có thể build và chạy test trên mọi máy.
- Thống nhất nền tảng và truyền tải: cả 6 plug-in đều dùng `net48` và giao tiếp qua loopback TCP NDJSON (không tách Named Pipe).
- Thiết kế đầy đủ, descriptor khám phá phiên và quy tắc kiểm tra trạng thái sống: [ARCHITECTURE.md](ARCHITECTURE.md).

## Phiên bản hỗ trợ

| Phiên bản | Target Framework | Truyền tải | Trạng thái xác minh |
|---|---|---|---|
| 2022-2024 | `net48` | Loopback TCP | Đã xác minh biên dịch với bộ tham chiếu Autodesk Navisworks API |
| 2025 | `net48` | Loopback TCP | Đã xác minh trực tiếp (35/35 công cụ, 116/116 lệnh) |
| 2026-2027 | `net48` | Loopback TCP | Đã xác minh biên dịch với bộ tham chiếu Autodesk Navisworks API |

Chỉ hỗ trợ Autodesk Navisworks Manage (không hỗ trợ Freedom và Simulate). Gói Setup ZIP phát hành đóng gói sẵn plug-in cho đủ 6 năm (`2022-2027`), liệt kê trong `manifest.json`.

## Công cụ

| Toolset | Mặc định | Chỉ đọc | Tổng | Ví dụ |
|---|---:|---:|---:|---|
| `meta` | Có | 5 | 8 | `nwd_list_available_targets`, `nwd_switch_target`, `nwd_report_task_result`, `nwd_save_skill` |
| `files` | Có | 1 | 1 | `nwd_list_recent_files` |
| `files_write` | Có | 0 | 2 | `nwd_open_file`, `nwd_import_model` |
| `query` | Có | 8 | 8 | `nwd_health_check`, `nwd_get_document_info`, `nwd_get_model_tree`, `nwd_batch_get_properties` |
| `selection` | Có | 1 | 1 | `nwd_get_current_selection` |
| `selection_write` | Có | 2 | 2 | `nwd_clear_selection`, `nwd_select_items_by_search` |
| `sets` | Có | 3 | 3 | `nwd_list_sets`, `nwd_get_selection_set_items`, `nwd_execute_search_set` |
| `clash` | Có | 2 | 2 | `nwd_list_clash_tests`, `nwd_get_clash_results` |
| `clash_write` | Có | 0 | 3 | `nwd_create_clash_test`, `nwd_run_clash_test`, `nwd_update_clash_results` |
| `view` | Có | 2 | 2 | `nwd_list_viewpoints`, `nwd_get_current_viewpoint` |
| `view_write` | Có | 1 | 2 | `nwd_goto_viewpoint`, `nwd_save_viewpoint` |
| `visibility` | Có | 0 | 2 | `nwd_hide_items`, `nwd_unhide_all` |
| `code` | Có | 0 | 3 | `nwd_send_code`, `nwd_save_code_module`, `nwd_delete_code_module` |
| `toolbaker` | Có | 3 | 3 | `nwd_list_baked_tools`, `nwd_list_bake_suggestions`, `nwd_create_bake_issue_draft` |
| `toolbaker_write` | Có | 0 | 3 | `nwd_run_baked_tool`, `nwd_accept_bake_suggestion`, `nwd_dismiss_bake_suggestion` |

Khởi chạy mặc định bật cả 15 toolset (**45 công cụ**). Truyền `--read-only` để lọc theo annotation `ReadOnly` (**28 công cụ**, giữ điều hướng camera/chọn tạm thời và gỡ toàn bộ lệnh ghi cùng `nwd_send_code`).
Danh mục công cụ đầy đủ: [docs/tools.md](docs/tools.md). Benchmark: [docs/benchmarks/2026-11-16-navisworks-manage-2025.md](docs/benchmarks/2026-11-16-navisworks-manage-2025.md).

## An toàn và Phân quyền

- Kênh loopback TCP cục bộ xác thực bằng token hex ngẫu nhiên 32 byte theo từng phiên, tự động che đường dẫn nhạy cảm trong thông báo lỗi.
- Yêu cầu xác nhận rõ PID và tệp đang mở trước khi ghi (`nwd_switch_target(..., verify=true)`); `HOST_BUSY` đảm bảo lệnh chưa chạy khi có hộp thoại modal hoặc UI thread bận.
- `--read-only` gỡ bỏ toàn bộ công cụ ghi, chuyển target và `nwd_send_code` ngay lúc đăng ký.
- `nwd_send_code` bật mặc định và có thể tắt từ một trong hai phía (`--disable-send-code` / `BIMWRIGHT_NWD_ENABLE_SEND_CODE=0` hoặc `BIMWRIGHT_NWD_PLUGIN_ENABLE_SEND_CODE=0`).
- Không bao giờ cấp quyền wildcard `mcp__nwd-mcp__*`; hãy dùng danh sách 28 công cụ chỉ đọc đã được kiểm thử tự động trong [docs/safety.md](docs/safety.md).
- Chi tiết bảo mật, ngân sách phản hồi, ghi nhật ký lệnh và kiểm tra health: [docs/safety.md](docs/safety.md) | [docs/configuration.md](docs/configuration.md).

## Tài liệu

| Tài liệu | Nội dung |
|---|---|
| [ARCHITECTURE.md](ARCHITECTURE.md) | Mô hình tiến trình, plug-in `net48`, loopback TCP NDJSON, khám phá phiên |
| [AGENTS.md](AGENTS.md) | Hướng dẫn cài đặt và vận hành cho AI agent |
| [docs/install.md](docs/install.md) | Setup ZIP, nâng cấp, gỡ cài đặt, NuGet, Claude Desktop MCPB, build từ mã nguồn |
| [docs/mcp-client-wiring.md](docs/mcp-client-wiring.md) | Cấu hình cho Claude, Antigravity, Codex, Grok Build, Pi, OpenCode, Devin, Kilo, Hermes, OpenClaw |
| [docs/tools.md](docs/tools.md) | Tài liệu chi tiết cả 45 công cụ MCP trên 15 toolset |
| [docs/configuration.md](docs/configuration.md) | Cờ CLI, biến môi trường, ngân sách phản hồi, tệp spill, ghi log lệnh |
| [docs/safety.md](docs/safety.md) | Ghim phiên, danh sách 28 công cụ chỉ đọc, phân quyền, C# scripting, health check |
| [PRIVACY.md](PRIVACY.md) | Không telemetry, cách tắt kiểm tra cập nhật GitHub, dữ liệu lưu cục bộ, ranh giới AI client |
| [docs/host-ui.md](docs/host-ui.md) | Thẻ toast hoạt động, Pause for today, tab ribbon, lịch sử phiên, báo cáo agent |
| [docs/workflows.md](docs/workflows.md) | Quy trình phối hợp khuyến nghị và danh mục kiểm tra smoke thủ công |
| [docs/toolbaker.md](docs/toolbaker.md) | Chính sách biên dịch an toàn và phân quyền thực thi ToolBaker |
| [docs/benchmarks/2026-11-16-navisworks-manage-2025.md](docs/benchmarks/2026-11-16-navisworks-manage-2025.md) | Benchmark công khai 35 công cụ trên Navisworks Manage 2025 |
| [CHANGELOG.md](CHANGELOG.md) | Lịch sử phiên bản và ghi chú phát hành |

Sự cố hoặc góp ý: <https://bimwright.dev/feedback>

## Hệ sinh thái bimwright

| Kho mã | Phạm vi | Giấy phép |
|---|---|---|
| [rvt-mcp](https://github.com/bimwright/rvt-mcp) | Cổng MCP cho Autodesk Revit 2022-2027 | Apache-2.0 |
| [dwg-mcp](https://github.com/bimwright/dwg-mcp) | Cổng MCP cho Autodesk AutoCAD 2022-2027 | Apache-2.0 |
| [nwd-mcp](https://github.com/bimwright/nwd-mcp) | Cổng MCP cho Autodesk Navisworks Manage 2022-2027 (kho mã này) | Apache-2.0 |
| [ipt-mcp](https://github.com/bimwright/ipt-mcp) | Cổng MCP cho Autodesk Inventor 2022-2027 | Apache-2.0 |
| [bim-wiki](https://github.com/bimwright/bim-wiki) | Kho tri thức BIM song ngữ (ISO 19650 và quy định BIM Việt Nam) | CC-BY-SA 4.0 |

## Giấy phép

[Apache License 2.0](LICENSE). Autodesk và Navisworks là nhãn hiệu đã đăng ký của Autodesk, Inc.; bimwright là dự án mã nguồn mở độc lập, không liên kết hay được bảo trợ bởi Autodesk, Inc.
