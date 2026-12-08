# MinTorrent — Minimalistic WinUI 3 Torrent Client for Windows

A modern, sleek, and lightweight BitTorrent client for Windows 10/11 built with **C#**, **WinUI 3 (Windows App SDK)**, and **MonoTorrent**.

---

## ✨ Features

- **Windows 11 Fluent Design**:
  - Native **Mica backdrop** material for a modern translucent aesthetic.
  - Custom borderless titlebar integrated into the window frame.
  - Modern Segoe Fluent iconography and rounded design language.
- **BitTorrent Protocol Engine**:
  - Powered by **MonoTorrent**, supporting BitTorrent v1 & v2, DHT (Distributed Hash Table), Local Peer Discovery (LPD), and UPnP / NAT-PMP port forwarding.
  - Support for opening `.torrent` files and parsing `magnet:` URIs.
  - **Drag and Drop**: Drag any `.torrent` file directly onto the window to begin downloading immediately.
- **Torrent Controls**:
  - Resume, pause, and stop torrents.
  - Remove torrent with the option to keep or delete downloaded data files from disk.
  - Quick action to open containing folder in Windows Explorer.
  - Copy magnet link or info hash to clipboard.
- **Real-Time Torrent & File Details**:
  - Live progress bars, transfer speeds (KB/s, MB/s), ETA remaining, and peer/seed counts.
  - Expandable inspector with **Files** breakdown (showing individual file progress and sizes) and **General Info** (Save directory, info hash, piece count, piece length).
- **Persistent State & Fast Resume**:
  - Fast-resume data is automatically cached in `%LOCALAPPDATA%\MinTorrent\Cache`.
  - Application settings and ongoing torrents are remembered across restarts in `%LOCALAPPDATA%\MinTorrent\settings.json`.
- **Speed check (one-click tuning)**:
  - Checks this PC and connection: line speed (built-in speed test against speed.cloudflare.com), network adapter and link speed, VPN, metered network, Windows Firewall rules, router port forwarding (UPnP / NAT-PMP), listening port, download drive (SSD / HDD / network, free space) and RAM.
  - Scores how well MinTorrent is set up for them, explains each finding, and fixes it with one click per item or **Optimize automatically** for all of them (the firewall fix asks for admin rights).
  - Sizes upload limit (about 80% of measured upload), connection counts, upload slots, queue length and disk cache to the measured line and hardware.
- **Speed features**:
  - Download queue: only N downloads run at once so each gets real bandwidth. Downloads that stay slow for a minute stop holding a slot. Right-click > Force start skips the queue.
  - Extra public trackers (from ngosang/trackerslist) added to public torrents. Never to private ones.
  - Tunable connection limits, connection attempts, upload slots, write/read disk cache, open-file limit, protocol encryption and Peer Exchange.
  - Untick files in the Files tab to skip them (remembered across restarts).
  - Keeps the PC awake while downloading.
  - Drop a magnet link (text) onto the window to add it.
- **Configurable Settings**:
  - Set default download location.
  - Bandwidth rate limits (max download and upload speed in KB/s).
  - Listening port and toggleable UPnP / Local Peer Discovery options.

---

## 📁 Project Structure

```text
MinTorrent/
├── MinTorrent.csproj              # Unpackaged WinUI 3 .NET 8 project
├── app.manifest                   # High-DPI and Windows 10/11 compatibility manifest
├── App.xaml / App.xaml.cs         # Application entry point and WinUI activation
├── MainWindow.xaml / .xaml.cs     # Main UI: Toolbar, Empty State, List, SelectorBar details, Status bar
├── Models/
│   ├── AppSettings.cs             # Application configuration model
│   ├── TorrentFileItem.cs         # File entry view model with individual progress
│   └── TorrentItemViewModel.cs    # Rich observable view model wrapping TorrentManager
├── Services/
│   ├── SettingsService.cs         # Persistent settings manager in LocalAppData
│   └── TorrentEngineService.cs    # Core MonoTorrent ClientEngine coordinator
├── Helpers/
│   ├── FormatHelper.cs            # Human-readable formatters (bytes, speeds, timespans)
│   └── WindowHelper.cs            # Win32 HWND interop & picker initializers
└── Dialogs/
    ├── AddMagnetDialogContent.xaml / .cs  # Modern ContentDialog for magnet links
    └── SettingsDialogContent.xaml / .cs   # Preferences dialog (paths, ports, limits)
```

---

## 🚀 How to Run & Build

### Prerequisites
- Windows 10 (version 1809 / build 17763 or higher) or Windows 11.
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

### Build from Terminal
```powershell
dotnet build -c Release
```

### Run the Client
```powershell
dotnet run
```
Or launch the compiled executable directly:
```powershell
.\bin\x64\Release\net8.0-windows10.0.19041.0\win-x64\MinTorrent.exe
```
