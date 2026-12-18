#Requires -Version 5.1
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$launcher = Join-Path $root 'tools\ArcherRemoteLauncher.ps1'
$installer = Join-Path $root 'tools\Install-ArcherRemoteShortcut.ps1'
function Assert([bool]$Condition,[string]$Message) {
    if (-not $Condition) { throw $Message }
}
foreach ($path in @($launcher,$installer,$PSCommandPath)) {
    $tokens = $null
    $errors = $null
    [void][System.Management.Automation.Language.Parser]::ParseFile($path,[ref]$tokens,[ref]$errors)
    Assert ($errors.Count -eq 0) ('PowerShell parse failed: ' + ($errors | Out-String))
}
. $launcher -FunctionsOnly
$argsText = New-ArcherSshArguments 'example.invalid' 'owner' 'C:\Users\Example User\.ssh\archer'
foreach ($value in @('-F none','-nNT','BatchMode=yes','IdentitiesOnly=yes','StrictHostKeyChecking=yes','ForwardAgent=no','ForwardX11=no','GatewayPorts=no','ExitOnForwardFailure=yes','-L 127.0.0.1:5087:127.0.0.1:5087','owner@example.invalid','"C:\Users\Example User\.ssh\archer"')) {
    Assert ($argsText.Contains($value)) ('Missing SSH safety option: ' + $value)
}
Assert (-not $argsText.Contains('0.0.0.0:')) 'Wildcard listener is forbidden.'
foreach ($tuple in @(
    @('-oProxyCommand=bad','owner','C:\key'),
    @('example.invalid -o RemoteCommand=bad','owner','C:\key'),
    @('example.invalid','-o','C:\key'),
    @('example.invalid','owner@bad','C:\key'),
    @('example.invalid','owner','relative.key'),
    @('example.invalid','owner','C:\key" -L bad'),
    @('example.invalid','owner','C:\trailing\')
)) {
    $rejected = $false
    try { $null = New-ArcherSshArguments $tuple[0] $tuple[1] $tuple[2] } catch { $rejected = $true }
    Assert $rejected 'Unsafe SSH input was accepted.'
}
$exe = 'C:\Windows\System32\OpenSSH\ssh.exe'
$pidFixture = 1234
$started = '2026-12-18T00:00:00.0000000Z'
$line = '"' + $exe + '" ' + $argsText
$listener = [pscustomobject]@{LocalAddress='127.0.0.1';OwningProcess=$pidFixture}
$fixture = [pscustomobject]@{ProcessId=$pidFixture;ExecutablePath=$exe;CommandLine=$line}
$p = @{Listeners=@($listener);ProcessInfo=$fixture;OwnerSid='S-1-5-21-100';ExpectedOwnerSid='S-1-5-21-100';ExpectedProcessId=$pidFixture;ExpectedExecutable=$exe;ExpectedArguments=$argsText;ExpectedStarted=$started;ActualStarted=$started}
Assert (Test-ArcherTunnelIdentity @p) 'Exact owned SSH tunnel rejected.'
foreach ($pair in @(
    @{Key='OwnerSid';Value='S-1-5-21-999'},
    @{Key='ActualStarted';Value='2026-12-18T00:00:01.0000000Z'},
    @{Key='Listeners';Value=@()},
    @{Key='Listeners';Value=@($listener,$listener)},
    @{Key='Listeners';Value=@([pscustomobject]@{LocalAddress='0.0.0.0';OwningProcess=$pidFixture})},
    @{Key='Listeners';Value=@([pscustomobject]@{LocalAddress='127.0.0.1';OwningProcess=9999})},
    @{Key='ProcessInfo';Value=[pscustomobject]@{ProcessId=9999;ExecutablePath=$exe;CommandLine=$line}},
    @{Key='ProcessInfo';Value=[pscustomobject]@{ProcessId=$pidFixture;ExecutablePath='C:\Other\ssh.exe';CommandLine=$line}},
    @{Key='ProcessInfo';Value=[pscustomobject]@{ProcessId=$pidFixture;ExecutablePath=$exe;CommandLine=$line+' -R bad'}},
    @{Key='ProcessInfo';Value=[pscustomobject]@{ProcessId=$pidFixture;ExecutablePath=$exe;CommandLine='unrelated '+$line}}
)) {
    $q = $p.Clone()
    $q[$pair.Key] = $pair.Value
    Assert (-not (Test-ArcherTunnelIdentity @q)) ('Mismatched process was accepted: '+$pair.Key)
}
Write-Host 'PASS: strict SSH arguments, exact loopback listener, owner, process identity, command line and start time.'

# Exercise actual .lnk creation, but never launch them or contact a server.
$testRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('ArcherShortcutChecks-'+[guid]::NewGuid())
try {
    $fakeDesktop = Join-Path $testRoot 'Desktop'
    $fakeInstall = Join-Path $testRoot 'Remote'
    $key = Join-Path $testRoot 'synthetic key.pub'
    New-Item -Path $fakeDesktop -ItemType Directory -Force | Out-Null
    'SYNTHETIC FIXTURE; NOT AN SSH KEY' | Set-Content -LiteralPath $key -Encoding ASCII
    & $installer -SshHost 'example.invalid' -SshUser 'owner' -IdentityFile $key -InstallDirectory $fakeInstall -DesktopDirectory $fakeDesktop
    $settingsPath = Join-Path $fakeInstall 'settings.json'
    $settings = Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json
    Assert ($settings.sshHost -ceq 'example.invalid' -and $settings.sshUser -ceq 'owner' -and $settings.identityFile -ceq $key) 'Incorrect connection settings.'
    Assert (@($settings.PSObject.Properties.Name).Count -eq 3) 'Stored an unexpected credential or setting.'
    $shell = New-Object -ComObject WScript.Shell
    $links = @('Archer (Server).lnk','Archer (Disconnect).lnk')
    foreach ($name in $links) {
        $path = Join-Path $fakeDesktop $name
        Assert (Test-Path -LiteralPath $path -PathType Leaf) ('Missing shortcut '+$name)
        $link = $shell.CreateShortcut($path)
        Assert ($link.TargetPath -ieq (Join-Path $PSHOME 'powershell.exe')) 'Shortcut does not target Windows PowerShell.'
        Assert ($link.Arguments.Contains('RemoteSigned') -and -not $link.Arguments.Contains('Bypass')) 'Shortcut weakened script execution policy.'
        Assert ($link.Arguments.Contains('ArcherRemoteLauncher.ps1')) 'Shortcut has no installed launcher.'
        Assert ($link.Arguments.EndsWith(' -Disconnect') -eq ($name -eq $links[1])) 'Incorrect disconnect behavior.'
    }
    $before = (Get-FileHash -LiteralPath $settingsPath).Hash
    $rejected = $false
    try { & $installer -SshHost 'different.invalid' -SshUser 'owner' -IdentityFile $key -InstallDirectory $fakeInstall -DesktopDirectory $fakeDesktop } catch { $rejected = $true }
    Assert $rejected 'Existing installation was silently overwritten.'
    Assert ((Get-FileHash -LiteralPath $settingsPath).Hash -eq $before) 'Existing settings changed.'
    Write-Host 'PASS: actual two Windows shortcuts, config stores only metadata, repeat install refuses replacement.'
} finally {
    Remove-Item -LiteralPath $testRoot -Recurse -Force -ErrorAction SilentlyContinue
}
