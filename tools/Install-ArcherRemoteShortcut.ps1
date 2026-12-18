#Requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$SshHost,
    [Parameter(Mandatory=$true)][string]$SshUser,
    [Parameter(Mandatory=$true)][string]$IdentityFile,
    [string]$InstallDirectory = (Join-Path $env:LOCALAPPDATA 'ArcherRemote'),
    [string]$DesktopDirectory = [Environment]::GetFolderPath('DesktopDirectory')
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot 'ArcherRemoteLauncher.ps1'
. $source -FunctionsOnly
$identity = (Resolve-Path -LiteralPath $IdentityFile).ProviderPath
if (-not (Test-Path -LiteralPath $identity -PathType Leaf)) { throw 'Existing SSH key or public identity file required.' }
$null = New-ArcherSshArguments $SshHost $SshUser $identity
if (-not (Test-Path -LiteralPath $DesktopDirectory -PathType Container)) { throw 'Windows desktop directory is unavailable.' }
$install = [System.IO.Path]::GetFullPath($InstallDirectory)
$launcher = Join-Path $install 'ArcherRemoteLauncher.ps1'
$settingsFile = Join-Path $install 'settings.json'
$openLink = Join-Path $DesktopDirectory 'Archer (Server).lnk'
$closeLink = Join-Path $DesktopDirectory 'Archer (Disconnect).lnk'
# First installation never overwrites an existing launcher, settings or shortcut.
foreach ($p in @($launcher,$settingsFile,$openLink,$closeLink)) {
    if (Test-Path -LiteralPath $p) { throw 'A remote launcher already exists. Review the existing installation before replacing it.' }
}
# Create only the user-owned files and links, not any SSH or service changes.
# Use CreateNew for the file writes; do not overwrite another concurrent setup.
New-Item -Path $install -ItemType Directory -Force | Out-Null
$created = New-Object System.Collections.Generic.List[string]
try {
    [System.IO.File]::Copy($source, $launcher, $false)
    $created.Add($launcher)
    $config = @{sshHost=$SshHost;sshUser=$SshUser;identityFile=$identity} | ConvertTo-Json -Compress
    $file = [System.IO.File]::Open($settingsFile,[System.IO.FileMode]::CreateNew,[System.IO.FileAccess]::Write)
    $created.Add($settingsFile)
    try {
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($config)
        $file.Write($bytes,0,$bytes.Length)
    } finally { $file.Dispose() }
    $shell = New-Object -ComObject WScript.Shell
    $ps = Join-Path $PSHOME 'powershell.exe'
    foreach ($spec in @(@{path=$openLink;extra='';description='Open the private Archer server'},@{path=$closeLink;extra=' -Disconnect';description='Close the private Archer connection (not the server)'})) {
        if (Test-Path -LiteralPath $spec.path) { throw 'Shortcut already exists.' }
        $shortcut = $shell.CreateShortcut($spec.path)
        $shortcut.TargetPath = $ps
        $shortcut.Arguments = '-NoLogo -NoProfile -WindowStyle Hidden -ExecutionPolicy RemoteSigned -File "' + $launcher + '"' + $spec.extra
        $shortcut.WorkingDirectory = $install
        $shortcut.Description = $spec.description
        $shortcut.IconLocation = (Join-Path $env:SystemRoot 'System32\shell32.dll') + ',14'
        $shortcut.Save()
        $created.Add($spec.path)
    }
} catch {
    foreach ($p in $created) { Remove-Item -LiteralPath $p -Force -ErrorAction SilentlyContinue }
    throw
}
Write-Host 'Created Archer (Server) and Archer (Disconnect). No server settings or credentials were changed.'
