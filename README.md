# ⚡ ClutterSweep

A lightweight, native Windows 10/11 one-click PC clutter cleaner and **Sysinternals RAMMap-inspired** memory optimizer built with C# and WPF (.NET 8).

## Features

- **RAMMap Kernel Memory Engine**: Direct Windows NT kernel memory-list commands (`NtSetSystemInformation` & `SetSystemFileCacheSize`):
  - Empty Standby List & Priority-0 Standby List
  - Empty Working Sets (system-wide as Admin, user processes in Standard Mode)
  - Empty System Working Set (file cache)
  - Empty Modified Page List
  - Combine Memory Lists
- **Windows Junk & Temp Cleaner**: Safely scans and cleans `%TEMP%`, `C:\Windows\Temp`, Recycle Bin, DirectX/NVIDIA/AMD/Intel shader caches, crash dumps & WER reports, Windows Update & Delivery Optimization caches, and optional Prefetch.
- **Safe Browser Cache Cleaner**: Clears HTTP/Code/GPU caches for Chrome, Edge, Brave, and Firefox without touching logins, cookies, history, or bookmarks.
- **System Quick-Fixes**: One-click DNS resolver cache flush and Explorer thumbnail/icon cache cleanup.
- **System Tray & Auto-Clean**: Minimizes quietly to the tray and can automatically purge Standby RAM when memory usage crosses your configured threshold.

## Download & Run

1. Download `ClutterSweep.exe` from the [Releases](../../releases) page.
2. Requires [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/en-us/download/dotnet/8.0).
3. Launch `ClutterSweep.exe` and click **Restart as Admin** in the sidebar for full RAMMap Standby List and Windows Temp privileges.

## Build from Source

```powershell
dotnet publish ClutterSweep.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```
