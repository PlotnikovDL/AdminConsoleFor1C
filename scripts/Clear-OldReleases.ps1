[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'Medium')]
param(
    [string]$ReleaseRoot,
    [ValidateRange(1, 100)][int]$Keep = 3
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($ReleaseRoot)) {
    $ReleaseRoot = Join-Path $PSScriptRoot '..\artifacts\release'
}
if (-not (Test-Path -LiteralPath $ReleaseRoot -PathType Container)) {
    Write-Output "Release directory does not exist: $ReleaseRoot"
    return
}

$resolvedRoot = (Resolve-Path -LiteralPath $ReleaseRoot).Path
$directories = @(Get-ChildItem -LiteralPath $resolvedRoot -Directory |
    Sort-Object -Property @(
        @{ Expression = { $_.LastWriteTimeUtc }; Descending = $true },
        @{ Expression = { $_.Name }; Descending = $true }
    ))

$toRemove = @($directories | Select-Object -Skip $Keep)
if ($toRemove.Count -eq 0) {
    Write-Output "Nothing to remove in $resolvedRoot ($($directories.Count) release folder(s), keeping $Keep)."
    return
}

$removed = 0
foreach ($directory in $toRemove) {
    if ($PSCmdlet.ShouldProcess($directory.FullName, 'Remove old release directory')) {
        Remove-Item -LiteralPath $directory.FullName -Recurse -Force
        $removed++
    }
}

Write-Output "Removed $removed of $($toRemove.Count) old release folder(s) from $resolvedRoot (kept $Keep newest)."
