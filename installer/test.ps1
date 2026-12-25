# Installs, updates and removes NEXUS for the current user and checks each step.
param([Parameter(Mandatory)][string]$Setup, [ValidateSet('install','update','uninstall')][string]$Step)
$ErrorActionPreference = 'Stop'
$dir = "$env:LOCALAPPDATA\Programs\NEXUS Browser"
$data = "$env:LOCALAPPDATA\NEXUS\Browser"
$startLink = "$env:APPDATA\Microsoft\Windows\Start Menu\Programs\NEXUS Browser.lnk"
$desktopLink = [Environment]::GetFolderPath('Desktop') + '\NEXUS Browser.lnk'
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\NEXUS Browser'
function Check($condition, $what) { if (-not $condition) { throw "FAILED: $what" }; Write-Host "ok  $what" }
function Run($file, $arguments) { (Start-Process $file $arguments -Wait -PassThru).ExitCode }

switch ($Step) {
  'install' {
    Check ((Run $Setup '/S') -eq 0) 'silent install'
    Check (Test-Path "$dir\NEXUS.exe") 'program files'
    Check (Test-Path $startLink) 'Start menu shortcut'
    Check (Test-Path $desktopLink) 'desktop shortcut'
    $id = (New-Object -ComObject Shell.Application).Namespace((Split-Path $startLink)).ParseName('NEXUS Browser.lnk').ExtendedProperty('System.AppUserModel.ID')
    Check ($id -eq 'NEXUS.Browser') "shortcut application id: $id"
    Check ((Get-ItemProperty $key).DisplayVersion) 'listed in installed apps'
    Check ((Get-ItemProperty 'HKCU:\Software\RegisteredApplications').'NEXUS Browser') 'offered as default browser'
    Check (Test-Path "$dir\MicrosoftEdgeWebview2Setup.exe") 'WebView2 setup included'
    $run = Get-Item 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -ErrorAction Ignore
    Check (-not ($run.Property -match 'NEXUS')) 'no autostart entry'
  }
  'update' {
    # The browser is open during the update and must save its tabs and close by itself.
    New-Item -ItemType Directory -Force "$data\Profile" | Out-Null
    '[{"Url":"https://example.com/","Title":"Keep me","Folder":"","Added":"2026-01-01T00:00:00Z"}]' | Set-Content "$data\Profile\bookmarks.json" -Encoding utf8
    Remove-Item $desktopLink
    'left over' | Set-Content "$dir\not-ours.txt"
    $browser = Start-Process "$dir\NEXUS.exe" -PassThru
    Start-Sleep 5
    Check (-not $browser.HasExited) 'browser running before the update'
    Check ((Run $Setup '/S') -eq 0) 'silent update'
    Check ($browser.WaitForExit(1000)) 'running browser closed'
    Check (Test-Path "$dir\NEXUS.exe") 'program files after the update'
    Check ((Get-Content "$data\Profile\bookmarks.json" -Raw) -match 'Keep me') 'profile kept'
    Check ((Get-Content "$data\Backup\bookmarks.json" -Raw) -match 'Keep me') 'profile backed up'
    Check ((Get-Content "$data\Profile\session.json" -Raw) -match '"CleanExit": true') 'session saved'
    Check (-not (Test-Path $desktopLink)) 'deleted desktop shortcut stays deleted'
    Remove-Item "$dir\not-ours.txt"
  }
  'uninstall' {
    # The uninstaller continues from a temporary copy, so wait for its last step.
    Run "$dir\Uninstall.exe" '/S' | Out-Null
    for ($i = 0; $i -lt 60 -and ((Test-Path $dir) -or (Test-Path $key)); $i++) { Start-Sleep 1 }
    Check (-not (Test-Path $dir)) 'program folder removed'
    Check (-not (Test-Path $startLink)) 'Start menu shortcut removed'
    Check (-not (Test-Path $key)) 'removed from installed apps'
    Check (-not (Test-Path 'HKCU:\Software\Clients\StartMenuInternet\NEXUS Browser')) 'browser registration removed'
    Check (Test-Path "$data\Profile\bookmarks.json") 'profile kept by default'
  }
}
