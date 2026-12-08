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
- **Lives in the system tray**: closing the window keeps downloads running. Click the tray icon to show or hide the window; right-click > Exit (or Ctrl+Q) quits. Optionally starts in the tray when you sign in.
- **Reliable downloads** (stress-tested against MonoTorrent with clean stops, hard kills and write errors, finished files verified byte-for-byte):
  - Exit and Pause stop torrents cleanly and save their progress; Windows shutdown or sign-out does too.
  - After a crash, kill or power cut, the files on disk are re-checked so nothing already downloaded is fetched again.
  - Torrents that hit an error (full disk, unplugged drive, locked file) retry on their own with growing pauses.
  - After sleep or a network change MinTorrent asks for fresh peers right away.
  - Warns when the drive can't hold what's left to download, and notifies when a download finishes or fails.
  - The torrent list is saved atomically with a backup copy, so a damaged settings file can't lose it.
- **Opens magnet links and .torrent files**: `install.ps1` registers MinTorrent for both (current user, no admin). Clicking a magnet link opens the Add dialog in the running window; a second launch always goes to the window that's already open. If another app is set as default, Settings > Default app shows where to switch.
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
├── Program.cs                     # Single instance: a second launch hands its magnet/.torrent to the open window
├── App.xaml / App.xaml.cs         # Application startup and activation
├── MainWindow.xaml / .xaml.cs     # Toolbar, torrent list, details panel, drag & drop, status bar
├── install.ps1                    # Builds and installs for the current user, registers magnet/.torrent
├── Assets/                        # App icon (make-icon.ps1 regenerates it)
├── Models/                        # Settings model, torrent and file view models
├── Services/
│   ├── TorrentEngineService.cs    # MonoTorrent engine: add/remove, queue, persistence
│   ├── OptimizerService.cs        # Speed check: evaluates and fixes settings
│   ├── SpeedTestService.cs        # Line speed test against speed.cloudflare.com
│   ├── SystemProbe.cs             # Reads disk, network, firewall facts
│   ├── PublicTrackerService.cs    # Extra public tracker list
│   ├── FileAssociationService.cs  # Opens magnet links / .torrent files with MinTorrent
│   └── SettingsService.cs         # settings.json in %LOCALAPPDATA%\MinTorrent
├── Views/OptimizerView.xaml       # Speed check page
├── Dialogs/                       # Add magnet and Settings dialogs
└── Helpers/                       # Formatting, converters, window interop (DPI, minimum size)
```

---

## 🚀 How to Run & Build

### Prerequisites
- Windows 10 (version 1809 / build 17763 or higher) or Windows 11.
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

### Install
Download `MinTorrent-*-win-x64.zip` from Releases, unzip it anywhere and run `MinTorrent.exe` (no .NET install needed).
To make magnet links and .torrent files open in it, use **Settings > Default app**. Or build and install from source with `.\install.ps1`.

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
