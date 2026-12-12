# HFS3 Tray Manager

Lightweight Windows system tray launchers and wrappers for **Rejetto HFS v3** (`hfs.exe`), available in both compiled **C#** and **PowerShell / VBScript** versions.

[繁體中文說明](#繁體中文說明)

## Features

- **Background execution**: Launches `hfs.exe` hidden (`--open_browser_at_start false`) without a console window.
- **Live port detection**: Queries active listening TCP ports owned by `hfs.exe` and pairs them with `config.yaml` (`port`, `https_port`, `force_https`).
- **Dynamic Admin / Frontend menu**:
  - Automatically shows HTTP and/or HTTPS endpoints (e.g. `Open Admin (HTTP 80)` and `Open Admin (HTTPS 443)` when both are active).
  - Double-clicking the tray icon opens the primary Admin URL.
- **Run at Startup**: One-click toggle to create or remove `HFS Tray.lnk` in the Windows Startup folder.
- **Single-instance guard**: Prevents duplicate tray icons via a named `Mutex`.

## Files

| File | Description |
| --- | --- |
| `HfsTray.cs` | Standalone C# WinForms tray app (uses `iphlpapi.dll` `GetExtendedTcpTable` for port detection). |
| `build.bat` | Compiles `HfsTray.cs` into `HfsTray.exe` using the built-in .NET Framework 4.x `csc.exe`. |
| `hfs_tray.ps1` | PowerShell tray script (English UI, uses `Get-NetTCPConnection`). |
| `hfs_tray_zh.ps1` | PowerShell tray script (Traditional Chinese UI). |
| `hfs_tray.vbs` | Silent VBScript launcher for `hfs_tray.ps1` (no console flash). |
| `hfs_tray.bat` | Batch launcher for `hfs_tray.ps1`. |
| `hfs_start.vbs` | Minimal VBScript to start `hfs.exe` in the background with an optional port argument. |

## Usage

1. Place the files into your HFS v3 folder (next to `hfs.exe` and `config.yaml`).
2. Choose either:
   - **C# version**: Run `build.bat` to compile `HfsTray.exe`, then launch `HfsTray.exe` (or download a pre-built binary from Releases if provided).
   - **PowerShell version**: Double-click `hfs_tray.vbs` (or `hfs_tray.bat`), or run `hfs_tray_zh.ps1` for the Traditional Chinese menu.

---

## 繁體中文說明

專為 **Rejetto HFS v3**（`hfs.exe`）設計的輕量級 Windows 系統列管理工具，提供 **C#** 與 **PowerShell / VBScript** 兩種實作版本。

### 主要功能

- **背景無窗執行**：啟動 `hfs.exe` 時自動隱藏主控台視窗（`--open_browser_at_start false`）。
- **即時偵測占用 Port**：直接查詢 `hfs.exe` 實際監聽中的 TCP port，並結合 `config.yaml`（`port`、`https_port`、`force_https`）判斷 HTTP / HTTPS。
- **動態管理端／前端選單**：
  - 同時開啟 HTTP（如 80）與 HTTPS（如 443）時，右鍵選單會同時列出兩種 `Open Admin` 與 `Open Frontend`；只開單一協定時僅顯示對應項目。
  - 雙擊系統列圖示即可開啟主要管理端網址。
- **開機自動啟動（Run at Startup）**：一鍵建立或移除 Windows「啟動」資料夾內的 `HFS Tray.lnk`。
- **單一實例保護**：透過具名 `Mutex` 避免重複開啟產生多個系統列圖示。

### 使用方式

1. 將檔案放到你的 HFS v3 資料夾中（與 `hfs.exe`、`config.yaml` 同層）。
2. 選擇一種方式啟動：
   - **C# 版**：執行 `build.bat` 編譯出 `HfsTray.exe` 後直接執行。
   - **PowerShell 版**：雙擊 `hfs_tray.vbs`（無黑窗）或 `hfs_tray.bat`；若需要中文介面可改用 `hfs_tray_zh.ps1`。
