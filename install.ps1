# Builds MinTorrent and installs it for the current user (no admin rights needed).
$ErrorActionPreference = 'Stop'

$installDir = Join-Path $env:LOCALAPPDATA "Programs\MinTorrent"
$targetExe = Join-Path $installDir "MinTorrent.exe"

# 0. Make sure it isn't running, wipe the old program files (leftover runtime DLLs from a previous
#    build confuse the .NET host), then publish a self-contained build so no .NET install is needed.
#    User data lives in %LOCALAPPDATA%\MinTorrent, not here, so it is untouched.
#    Ask it to quit the normal way first (it usually lives in the tray, with no window to close), so it
#    stops torrents and saves fast-resume data; force only if it doesn't exit.
$running = @(Get-Process MinTorrent -ErrorAction SilentlyContinue)
if ($running.Count -gt 0) {
    if (Test-Path $targetExe) { Start-Process -FilePath $targetExe -ArgumentList '--exit' -Wait }
    foreach ($p in $running) {
        if (-not $p.WaitForExit(20000)) { $p | Stop-Process -Force }
    }
}
Start-Sleep -Milliseconds 500
if (Test-Path $installDir) { Remove-Item -Recurse -Force $installDir }
dotnet publish "$PSScriptRoot\MinTorrent.csproj" -c Release --self-contained true -o $installDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }
if (-not (Test-Path $targetExe)) { throw "Publish did not produce $targetExe" }

$wsh = New-Object -ComObject WScript.Shell
function New-Shortcut($path) {
    $s = $wsh.CreateShortcut($path)
    $s.TargetPath = $targetExe
    $s.WorkingDirectory = $installDir
    $s.IconLocation = "$targetExe,0"
    $s.Description = "Minimal torrent client: download torrents and magnet links"
    $s.Save()
    Write-Host "Created shortcut: $path"
}

# 1. Start Menu and Desktop shortcuts. Start search matches the start of each word in the name, so
#    "MinTorrent" alone isn't found by typing "torrent"; the Start Menu entry says it in its own word.
$programs = [Environment]::GetFolderPath('Programs')
Remove-Item (Join-Path $programs "MinTorrent.lnk") -ErrorAction SilentlyContinue
New-Shortcut (Join-Path $programs "MinTorrent - Torrent client.lnk")
New-Shortcut (Join-Path ([Environment]::GetFolderPath('Desktop')) "MinTorrent.lnk")

# 2. Add to User PATH if not already present
$userPath = [Environment]::GetEnvironmentVariable('Path', [EnvironmentVariableTarget]::User)
if (($userPath -split ';') -notcontains $installDir) {
    [Environment]::SetEnvironmentVariable('Path', "$userPath;$installDir".TrimStart(';'), [EnvironmentVariableTarget]::User)
    Write-Host "Added MinTorrent to User PATH"
} else {
    Write-Host "MinTorrent already in User PATH"
}

# 3. Open magnet links and .torrent files with MinTorrent (current user only; a default the user picked
#    in Settings > Default apps still wins, and MinTorrent is offered there).
$reg = Start-Process -FilePath $targetExe -ArgumentList '--register' -Wait -PassThru
if ($reg.ExitCode -eq 0) { Write-Host "Magnet links and .torrent files now open in MinTorrent" }
else { Write-Warning "Couldn't register for magnet links (see %LOCALAPPDATA%\MinTorrent\crash.log)" }

# 4. Refresh Explorer's icon cache so shortcuts show the new icon right away.
Start-Process -FilePath "$env:SystemRoot\System32\ie4uinit.exe" -ArgumentList '-show' -ErrorAction SilentlyContinue

Write-Host "Installed to $installDir"
