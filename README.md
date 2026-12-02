# ClipBridge — Browser Remote Clipboard Bridge

A lightweight Windows desktop + system-tray utility for copying and pasting **text and files** between your Local PC and a **locked-down Remote PC viewed inside Chrome or any other browser** (Guacamole, noVNC, Chrome Remote Desktop, Citrix HTML5, VMware Horizon, AWS WorkSpaces Web, etc.) when clipboard sync is disabled or broken.

## Features

1. **Local PC → Remote PC (Text) — `Ctrl+Alt+V`**
   - Reads your Local PC clipboard, waits for modifier keys (`Ctrl`/`Alt`/`Shift`/`Win`) to release, and injects real keystrokes into the active browser remote desktop window.
   - **3 Typing Modes**:
     - `SmartHybrid` (default): Uses hardware Virtual Key + ScanCodes for standard keyboard characters (works with `<canvas>`-based remote clients like noVNC & Guacamole) and falls back to Unicode (`KEYEVENTF_UNICODE`) for non-keyboard/Unicode characters.
     - `ScanCodeOnly`: Pure hardware-style scan codes for strict VDI/KVM portals.
     - `UnicodeOnly`: Pure `KEYEVENTF_UNICODE` injection (useful when Local PC uses a non-English keyboard layout).
   - Press `Esc` or `Ctrl+Alt+X` anytime to abort typing immediately.

2. **Remote PC → Local PC (Text) — `Ctrl+Alt+C`**
   - Opens a multi-monitor DPI-aware screen snip overlay.
   - Drag over any text visible inside your remote browser window and release.
   - Uses built-in offline **Windows OCR (`Windows.Media.Ocr`)** to extract the text and place it straight onto your Local PC clipboard.

3. **File Transfer**
   - **Method A (Zero Network / Locked-Down Remote PC):** Drop or browse a file (or `Ctrl+C` a file in Windows Explorer) and generate a compressed Base64 self-extracting one-liner for **PowerShell**, **Bash (`gzip`/`base64`)**, or **CMD (`certutil`)**, then auto-type it into a remote terminal.
   - **Method B (Local Web Dropzone):** Start a PIN-protected local HTTP server (`TcpListener`, no admin required) to upload/download files of any size and exchange text if the remote browser can reach your local IP or tunnel.

## Running

Run directly using the included launcher (works even if Group Policy blocks unsigned `.exe` files in user folders):

```powershell
.\Start-ClipBridge.cmd
```

Or via .NET CLI:

```powershell
dotnet build src\ClipBridge\ClipBridge.csproj -c Release -p:UseAppHost=false
dotnet exec src\ClipBridge\bin\Release\net8.0-windows10.0.19041.0\ClipBridge.dll
```

## Running Tests

```powershell
dotnet build ClipBridge.sln -c Release
dotnet exec tests\ClipBridge.Tests\bin\Release\net8.0-windows10.0.19041.0\ClipBridge.Tests.dll
```
