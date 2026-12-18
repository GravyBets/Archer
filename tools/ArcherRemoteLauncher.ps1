#Requires -Version 5.1
param(
    [switch]$Disconnect,
    [switch]$FunctionsOnly
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function New-ArcherSshArguments {
    param([string]$SshHost, [string]$SshUser, [string]$IdentityFile)
    # Never allow an option, a shell command, or a non-absolute key path.
    if ($SshHost -cnotmatch '\A[A-Za-z0-9][A-Za-z0-9.-]{0,252}\z' -or
        $SshUser -cnotmatch '\A[A-Za-z0-9_][A-Za-z0-9_.-]{0,63}\z' -or
        $IdentityFile -notmatch '\A[A-Za-z]:\\[^"\r\n]+\z' -or
        $IdentityFile.EndsWith('\')) {
        throw 'Invalid remote access configuration.'
    }
    return '-F none -nNT -o BatchMode=yes -o IdentitiesOnly=yes -o StrictHostKeyChecking=yes -o UpdateHostKeys=no -o ForwardAgent=no -o ForwardX11=no -o GatewayPorts=no -o ExitOnForwardFailure=yes -o ConnectTimeout=10 -o ServerAliveInterval=15 -o ServerAliveCountMax=3 -i "' + $IdentityFile + '" -L 127.0.0.1:5087:127.0.0.1:5087 ' + $SshUser + '@' + $SshHost
}

function Test-ArcherTunnelIdentity {
    param(
        [object[]]$Listeners, [object]$ProcessInfo, [string]$OwnerSid,
        [string]$ExpectedOwnerSid, [int]$ExpectedProcessId, [string]$ExpectedExecutable,
        [string]$ExpectedArguments, [string]$ExpectedStarted, [string]$ActualStarted
    )
    if ($null -eq $ProcessInfo -or $ExpectedProcessId -le 0 -or
        [string]::IsNullOrWhiteSpace($ExpectedStarted) -or $ActualStarted -cne $ExpectedStarted -or
        $null -eq $Listeners -or $Listeners.Count -ne 1 -or $Listeners[0].LocalAddress -cne '127.0.0.1' -or
        $Listeners[0].OwningProcess -ne $ExpectedProcessId -or $ProcessInfo.ProcessId -ne $ExpectedProcessId -or
        $ProcessInfo.ExecutablePath -ine $ExpectedExecutable -or $OwnerSid -cne $ExpectedOwnerSid -or
        [string]::IsNullOrWhiteSpace($ProcessInfo.CommandLine)) { return $false }
    # Start-Process quotes the executable path; verify all arguments, not
    # a substring or just the executable name. Reject any extra options.
    $line = $ProcessInfo.CommandLine.TrimEnd()
    $quoted = '"' + $ExpectedExecutable + '" ' + $ExpectedArguments
    $plain = $ExpectedExecutable + ' ' + $ExpectedArguments
    return $line -ceq $quoted -or $line -ceq $plain
}

# Allows isolated Windows CI to load pure policy functions without network,
# secrets, UI, filesystem writes or starting/stopping a process.
if ($FunctionsOnly) { return }

Add-Type -AssemblyName System.Windows.Forms
$launched = $null
$held = $false
$mutex = $null
try {
    $mutex = New-Object System.Threading.Mutex($false, 'Local\ArcherRemoteLauncher5087')
    try { $held = $mutex.WaitOne(1000) } catch [System.Threading.AbandonedMutexException] { $held = $true }
    if (-not $held) { throw 'Archer is already opening. Please wait a moment.' }

    $settings = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'settings.json') -Raw | ConvertFrom-Json
    $ssh = Join-Path $env:SystemRoot 'System32\OpenSSH\ssh.exe'
    $marker = Join-Path $PSScriptRoot 'tunnel.json'
    $url = 'http://127.0.0.1:5087'
    $argsText = New-ArcherSshArguments $settings.sshHost $settings.sshUser $settings.identityFile
    if (-not (Test-Path -LiteralPath $ssh -PathType Leaf)) { throw 'Windows OpenSSH Client is missing.' }
    $ownerSid = [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value

    function Get-Listeners {
        @(Get-NetTCPConnection -State Listen -LocalPort 5087 -ErrorAction SilentlyContinue)
    }
    function Test-OwnedTunnel([int]$processId, [string]$started) {
        try {
            $p = Get-CimInstance Win32_Process -Filter "ProcessId=$processId"
            if ($null -eq $p) { return $false }
            $owner = Invoke-CimMethod -InputObject $p -MethodName GetOwnerSid
            if ($owner.ReturnValue -ne 0) { return $false }
            $actual = (Get-Process -Id $processId).StartTime.ToUniversalTime().ToString('o')
            return (Test-ArcherTunnelIdentity -Listeners @(Get-Listeners) -ProcessInfo $p `
                -OwnerSid $owner.Sid -ExpectedOwnerSid $ownerSid -ExpectedProcessId $processId `
                -ExpectedExecutable $ssh -ExpectedArguments $argsText -ExpectedStarted $started -ActualStarted $actual)
        } catch { return $false }
    }
    function Test-ArcherHealth {
        # Direct loopback request without the machine's proxy or redirects.
        $request = $null
        $response = $null
        $reader = $null
        try {
            $request = [System.Net.WebRequest]::Create($url + '/api/health')
            $request.Proxy = $null
            $request.AllowAutoRedirect = $false
            $request.Timeout = 2000
            $request.ReadWriteTimeout = 2000
            $response = $request.GetResponse()
            if ([int]$response.StatusCode -ne 200) { return $false }
            $reader = New-Object System.IO.StreamReader($response.GetResponseStream())
            $buffer = New-Object char[] 4097
            $count = $reader.ReadBlock($buffer, 0, $buffer.Length)
            if ($count -lt 1 -or $count -gt 4096) { return $false }
            $result = (-join $buffer[0..($count-1)]) | ConvertFrom-Json
            return $result.status -eq 'ok' -and $result.application -eq 'Archer'
        } catch { return $false }
        finally {
            if ($null -ne $reader) { $reader.Dispose() }
            if ($null -ne $response) { $response.Dispose() }
            if ($null -ne $request) { $request.Abort() }
        }
    }

    $existing = @(Get-Listeners)
    if ($existing.Count -gt 0) {
        $saved = $null
        try { $saved = Get-Content -LiteralPath $marker -Raw | ConvertFrom-Json } catch {}
        if ($null -eq $saved -or -not (Test-OwnedTunnel ([int]$saved.processId) ([string]$saved.started))) {
            throw 'Port 5087 is occupied by another app or an unrecognized tunnel. Close the old local Archer or previous manual tunnel yourself. No process was stopped.'
        }
        $processId = [int]$saved.processId
        $started = [string]$saved.started
        if ($Disconnect) {
            # A retained Process handle plus start time avoids blindly stopping a
            # reused PID. Reverify ownership immediately before terminating it.
            $own = Get-Process -Id $processId
            $null = $own.Handle
            if ($own.StartTime.ToUniversalTime().ToString('o') -cne $started -or -not (Test-OwnedTunnel $processId $started)) {
                throw 'The tunnel changed; nothing was stopped.'
            }
            $own.Kill()
            Remove-Item -LiteralPath $marker -ErrorAction SilentlyContinue
            [void][System.Windows.Forms.MessageBox]::Show('Private desktop connection closed. Archer is still running on the server.', 'Archer', 'OK', 'Information')
            return
        }
    } else {
        if ($Disconnect) { return }
        if (-not (Test-Path -LiteralPath $settings.identityFile -PathType Leaf)) { throw 'The existing SSH identity file is missing.' }
        $launched = Start-Process -FilePath $ssh -ArgumentList $argsText -WindowStyle Hidden -PassThru
        $null = $launched.Handle
        $processId = $launched.Id
        $started = $launched.StartTime.ToUniversalTime().ToString('o')
    }

    $deadline = [DateTime]::UtcNow.AddSeconds(25)
    $ready = $false
    while ([DateTime]::UtcNow -lt $deadline) {
        if ($null -ne $launched -and $launched.HasExited) {
            throw 'Private connection failed. Check internet access, the trusted SSH host, and whether your existing key is unlocked in Windows ssh-agent.'
        }
        if ((Test-OwnedTunnel $processId $started) -and (Test-ArcherHealth) -and (Test-OwnedTunnel $processId $started)) {
            $ready = $true
            break
        }
        Start-Sleep -Milliseconds 400
    }
    if (-not $ready) { throw 'Archer did not respond through the private connection. Check network and server health.' }
    @{processId=$processId; started=$started} | ConvertTo-Json -Compress | Set-Content -LiteralPath $marker -Encoding UTF8
    Start-Process ($url + '/')
    $launched = $null
} catch {
    # Never stop an already-existing app or try to repair SSH permissions.
    if ($null -ne $launched) {
        try { if (-not $launched.HasExited) { $launched.Kill() } } catch {}
    }
    [void][System.Windows.Forms.MessageBox]::Show($_.Exception.Message, 'Archer — could not open', 'OK', 'Warning')
    exit 1
} finally {
    if ($held -and $null -ne $mutex) { $mutex.ReleaseMutex() }
    if ($null -ne $mutex) { $mutex.Dispose() }
}
