param(
    [Parameter(Mandatory)][string]$WorkerPath,
    [Parameter(Mandatory)][string]$ServiceName,
    [Parameter(Mandatory)][string]$ResultPath,
    [Parameter(Mandatory)][string]$StatusPath
)
$ErrorActionPreference = 'Stop'
$status = [ordered]@{ ExitCode = $null; Error = $null }
$pipe = $null
$worker = $null
if (-not ('PackagedWorkerPipeNative' -as [type])) {
    Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
public static class PackagedWorkerPipeNative {
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint processId);
}
'@
}
try {
    if ($ServiceName -notmatch '^AdminConsoleFor1C-PackageTest-[0-9a-f]{32}$') { throw 'Expected a unique package-test service name.' }
    if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) { throw 'The test service must not exist.' }

    $pipeName = 'AdminConsoleFor1C-Result-' + [Guid]::NewGuid().ToString('N')
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    try {
        $pipeSecurity = New-Object System.IO.Pipes.PipeSecurity
        $pipeSecurity.SetAccessRuleProtection($true, $false)
        $pipeSecurity.AddAccessRule((New-Object System.IO.Pipes.PipeAccessRule(
            (New-Object System.Security.Principal.SecurityIdentifier([System.Security.Principal.WellKnownSidType]::NetworkSid, $null)),
            [System.IO.Pipes.PipeAccessRights]::FullControl,
            [System.Security.AccessControl.AccessControlType]::Deny)))
        $pipeSecurity.AddAccessRule((New-Object System.IO.Pipes.PipeAccessRule(
            $identity.User,
            [System.IO.Pipes.PipeAccessRights]::FullControl,
            [System.Security.AccessControl.AccessControlType]::Allow)))
        $pipeSecurity.AddAccessRule((New-Object System.IO.Pipes.PipeAccessRule(
            (New-Object System.Security.Principal.SecurityIdentifier([System.Security.Principal.WellKnownSidType]::BuiltinAdministratorsSid, $null)),
            ([System.IO.Pipes.PipeAccessRights]::ReadWrite -bor [System.IO.Pipes.PipeAccessRights]::Synchronize),
            [System.Security.AccessControl.AccessControlType]::Allow)))
    }
    finally { $identity.Dispose() }

    $pipe = New-Object System.IO.Pipes.NamedPipeServerStream(
        $pipeName,
        [System.IO.Pipes.PipeDirection]::In,
        1,
        [System.IO.Pipes.PipeTransmissionMode]::Byte,
        [System.IO.Pipes.PipeOptions]::Asynchronous,
        0,
        0,
        $pipeSecurity)
    $connectTask = $pipe.WaitForConnectionAsync()

    $worker = Start-Process -FilePath $WorkerPath -Verb RunAs -WindowStyle Hidden -PassThru `
        -ArgumentList @('--elevated-worker', 'service', 'start', '--name', $ServiceName, '--result-pipe', $pipeName, '--parent-pid', [string]$PID)

    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    while (-not $connectTask.IsCompleted -and [DateTime]::UtcNow -lt $deadline) {
        if ($worker.WaitForExit(100)) {
            $connectTask.Wait(1000) | Out-Null
            break
        }
    }

    if ($connectTask.Status -eq [System.Threading.Tasks.TaskStatus]::RanToCompletion) {
        [uint32]$clientPid = 0
        if (-not [PackagedWorkerPipeNative]::GetNamedPipeClientProcessId($pipe.SafePipeHandle, [ref]$clientPid)) {
            throw (New-Object System.ComponentModel.Win32Exception([System.Runtime.InteropServices.Marshal]::GetLastWin32Error()))
        }
        if ($clientPid -ne [uint32]$worker.Id) {
            throw "Unexpected client PID $clientPid connected to worker result pipe (expected $($worker.Id))."
        }

        $readExactly = {
            param([System.IO.Stream]$Stream, [int]$Count, [DateTime]$ReadDeadline)
            $buffer = New-Object byte[] $Count
            $offset = 0
            while ($offset -lt $Count) {
                $remainingMs = [int][Math]::Ceiling(($ReadDeadline - [DateTime]::UtcNow).TotalMilliseconds)
                if ($remainingMs -le 0) { throw 'Timed out reading worker result pipe.' }
                $readTask = $Stream.ReadAsync($buffer, $offset, $Count - $offset)
                if (-not $readTask.Wait($remainingMs)) { throw 'Timed out reading worker result pipe.' }
                $read = $readTask.GetAwaiter().GetResult()
                if ($read -le 0) { throw 'Unexpected end of worker result pipe.' }
                $offset += $read
            }
            return ,$buffer
        }
        $lengthBytes = & $readExactly $pipe 4 $deadline
        $length = [BitConverter]::ToInt32($lengthBytes, 0)
        if ($length -le 0 -or $length -gt 131072) { throw "Invalid worker result payload length: $length." }
        $payload = & $readExactly $pipe $length $deadline
        $resultDirectory = Split-Path -Parent $ResultPath
        if ($resultDirectory) { New-Item -ItemType Directory -Path $resultDirectory -Force | Out-Null }
        [IO.File]::WriteAllBytes($ResultPath, $payload)
    }
    elseif (-not $worker.HasExited) {
        throw 'Worker timed out waiting for result pipe connection.'
    }

    if (-not $worker.WaitForExit(15000)) { throw 'Worker timed out waiting for exit.' }
    $status.ExitCode = $worker.ExitCode
}
catch {
    $status.Error = $_.Exception.ToString()
    if ($worker -and -not $worker.HasExited) {
        Stop-Process -Id $worker.Id -Force -ErrorAction SilentlyContinue
    }
}
finally {
    if ($pipe) { $pipe.Dispose() }
    $temporaryStatus = $StatusPath + '.tmp'
    $status | ConvertTo-Json | Set-Content -LiteralPath $temporaryStatus -Encoding UTF8
    Move-Item -LiteralPath $temporaryStatus -Destination $StatusPath -Force
}
