param(
    [Parameter(Mandatory)][string]$Installer,
    [Parameter(Mandatory)][ValidatePattern('^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$')][string]$Version
)
$ErrorActionPreference = 'Stop'
# This intentionally modifies a disposable runner's real per-user install locations.
if (!$IsWindows -or $env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'Installer smoke checks may run only on a disposable GitHub-hosted Windows runner.'
}
$Installer = (Resolve-Path -LiteralPath $Installer).Path
$installation = Join-Path $env:LOCALAPPDATA 'Programs/Clipboard'
$data = Join-Path $env:LOCALAPPDATA 'Clipboard'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'Clipboard (Windows).lnk'
$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Clipboard.Windows_is1'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
if ((Test-Path $installation) -or (Test-Path $data) -or (Test-Path $shortcut) -or (Test-Path $uninstallKey)) {
    throw 'Smoke checks require an empty runner without Clipboard installation or user data.'
}
if (Get-ItemProperty -Path $runKey -Name 'Clipboard.Windows' -ErrorAction SilentlyContinue) {
    throw 'Smoke checks require no existing Clipboard startup registration.'
}
function Invoke-Setup([string]$Path) {
    $process = Start-Process -FilePath $Path -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-' -WindowStyle Hidden -Wait -PassThru
    return $process.ExitCode
}
function Assert-Data {
    if ((Get-Content (Join-Path $data 'history-smoke.txt') -Raw).Trim() -ne 'preserve history' -or
        (Get-Content (Join-Path $data 'settings.json') -Raw).Trim() -ne '{"StartAtLogin":true}') {
        throw 'Installer changed application data.'
    }
}
New-Item -ItemType Directory -Path $data, $installation -Force | Out-Null
Set-Content (Join-Path $data 'history-smoke.txt') 'preserve history'
Set-Content (Join-Path $data 'settings.json') '{"StartAtLogin":true}'
# A legacy script installation must be rejected before any files are replaced.
Set-Content (Join-Path $installation 'Clipboard.package.json') '{"Product":"Clipboard.Windows"}'
if ((Invoke-Setup $Installer) -eq 0) { throw 'Setup accepted a legacy installation.' }
if (!(Test-Path (Join-Path $installation 'Clipboard.package.json')) -or (Test-Path $uninstallKey)) {
    throw 'Legacy installation was changed.'
}
Remove-Item -LiteralPath (Join-Path $installation 'Clipboard.package.json')
Remove-Item -LiteralPath $installation
Assert-Data

if ((Invoke-Setup $Installer) -ne 0) { throw 'Clean installation failed.' }
$executable = Join-Path $installation 'Clipboard.exe'
if (!(Test-Path $executable) -or (Get-Item $executable).VersionInfo.FileVersion -ne "$Version.0") {
    throw 'Installed executable/version is incorrect.'
}
$shell = New-Object -ComObject WScript.Shell
if (!(Test-Path $shortcut) -or $shell.CreateShortcut($shortcut).TargetPath -ne $executable) {
    throw 'Start shortcut is missing or incorrect.'
}
$registration = Get-ItemProperty -LiteralPath $uninstallKey
if ($registration.DisplayVersion -ne $Version -or $registration.InstallLocation.TrimEnd('\') -ne $installation) {
    throw 'Installed apps registration is incorrect.'
}
foreach ($notice in 'LICENSE', 'THIRD_PARTY_NOTICES.md', 'APACHE-2.0.txt', 'Licenses') {
    if (!(Test-Path (Join-Path $installation $notice))) { throw "Missing notice: $notice" }
}
foreach ($legacy in 'Clipboard.package.json', 'Install.ps1', 'Uninstall.ps1') {
    if (Test-Path (Join-Path $installation $legacy)) { throw "Legacy installer file included: $legacy" }
}
$mutex = [Threading.Mutex]::new($false, 'Local\Clipboard.Windows')
try {
    if ((Invoke-Setup $Installer) -eq 0) { throw 'Setup accepted a running Clipboard mutex.' }
} finally { $mutex.Dispose() }
New-Item -Path $runKey -Force | Out-Null
$ownedCommand = '"' + $executable + '" --background'
Set-ItemProperty -Path $runKey -Name 'Clipboard.Windows' -Value $ownedCommand
if ((Invoke-Setup $Installer) -ne 0) { throw 'Reinstallation failed.' }
if ((Get-ItemProperty $runKey).'Clipboard.Windows' -ne $ownedCommand) { throw 'Reinstall changed startup registration.' }
Assert-Data
if ((Invoke-Setup (Join-Path $installation 'unins000.exe')) -ne 0) { throw 'Uninstallation failed.' }
if ((Test-Path $executable) -or (Test-Path $shortcut) -or (Test-Path $uninstallKey) -or
    (Get-ItemProperty -Path $runKey -Name 'Clipboard.Windows' -ErrorAction SilentlyContinue)) {
    throw 'Uninstall left owned application registration or files.'
}
Assert-Data
# Removing this installation must preserve startup owned by another copy.
if ((Invoke-Setup $Installer) -ne 0) { throw 'Second clean installation failed.' }
$otherCommand = '"C:\Other Clipboard\Clipboard.exe" --background'
Set-ItemProperty -Path $runKey -Name 'Clipboard.Windows' -Value $otherCommand
if ((Invoke-Setup (Join-Path $installation 'unins000.exe')) -ne 0) { throw 'Second uninstallation failed.' }
if ((Get-ItemProperty $runKey).'Clipboard.Windows' -ne $otherCommand) { throw 'Uninstall removed an unrelated startup command.' }
Assert-Data
if (Get-Process Clipboard -ErrorAction SilentlyContinue) { throw 'Installer unexpectedly launched Clipboard.' }
Write-Output 'Installer smoke checks passed: legacy/running guards, clean install, reinstall, uninstall, ownership, and data preservation.'
