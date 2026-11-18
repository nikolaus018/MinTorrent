$installDir = "C:\Users\admin\AppData\Local\Programs\MinTorrent"
$targetExe = Join-Path $installDir "MinTorrent.exe"

# 1. Create Start Menu Shortcut
$startMenuDir = [Environment]::GetFolderPath('Programs')
$wsh = New-Object -ComObject WScript.Shell
$startShortcut = $wsh.CreateShortcut((Join-Path $startMenuDir "MinTorrent.lnk"))
$startShortcut.TargetPath = $targetExe
$startShortcut.WorkingDirectory = $installDir
$startShortcut.Description = "Minimalistic WinUI 3 Torrent Client"
$startShortcut.Save()
Write-Host "Created Start Menu shortcut: $(Join-Path $startMenuDir 'MinTorrent.lnk')"

# 2. Create Desktop Shortcut
$desktopDir = [Environment]::GetFolderPath('Desktop')
$desktopShortcut = $wsh.CreateShortcut((Join-Path $desktopDir "MinTorrent.lnk"))
$desktopShortcut.TargetPath = $targetExe
$desktopShortcut.WorkingDirectory = $installDir
$desktopShortcut.Description = "Minimalistic WinUI 3 Torrent Client"
$desktopShortcut.Save()
Write-Host "Created Desktop shortcut: $(Join-Path $desktopDir 'MinTorrent.lnk')"

# 3. Add to User PATH if not already present
$userPath = [Environment]::GetEnvironmentVariable('Path', [EnvironmentVariableTarget]::User)
if ($userPath -notlike "*$installDir*") {
    $newPath = "$userPath;$installDir"
    [Environment]::SetEnvironmentVariable('Path', $newPath, [EnvironmentVariableTarget]::User)
    Write-Host "Added MinTorrent to User PATH"
} else {
    Write-Host "MinTorrent already in User PATH"
}
