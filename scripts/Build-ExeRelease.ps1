param(
    [string]$OutputRoot = (Join-Path $PSScriptRoot '..\artifacts\release'),
    [string]$MSBuildPath,
    [string]$InnoSetupPath,
    [ValidateSet('', 'True', 'False')][string]$PublishReadyToRun = '',
    [switch]$PublishOnly
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path $PSScriptRoot -Parent
[xml]$manifest = Get-Content -LiteralPath (Join-Path $repositoryRoot 'src\AdminConsoleFor1C.App\Package.appxmanifest') -Raw -Encoding UTF8
$version = [version]$manifest.Package.Identity.Version
if ($version.Revision -ne 0) { throw 'EXE releases use major.minor.patch versions. Set the MSIX revision component to zero.' }
$packageVersion = $version.ToString(3)
if (-not $MSBuildPath) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (-not (Test-Path -LiteralPath $vswhere)) { throw 'Visual Studio MSBuild with WinUI tools is required.' }
    $MSBuildPath = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
}
if (-not $MSBuildPath -or -not (Test-Path -LiteralPath $MSBuildPath)) { throw 'MSBuild.exe was not found.' }
& (Join-Path $PSScriptRoot 'Invoke-Tests.ps1') -Configuration Release
$runName = '{0}-exe-x64-{1}-{2}' -f $packageVersion, (Get-Date -Format 'yyyyMMdd-HHmmss'), ([Guid]::NewGuid().ToString('N').Substring(0, 6))
$outputDirectory = [IO.Path]::GetFullPath((Join-Path $OutputRoot $runName))
$publishDirectory = Join-Path $outputDirectory 'app'
New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null
Push-Location $repositoryRoot
try {
    $msbuildArgs = @(
        'src\AdminConsoleFor1C.App\AdminConsoleFor1C.App.csproj',
        '/restore', '/t:Publish', '/nologo', '/m:1', '/v:minimal',
        '/p:Configuration=Release', '/p:Platform=x64', '/p:RuntimeIdentifier=win-x64',
        '/p:PublishProfile=win-x64-unpackaged', '/p:WindowsPackageType=None', '/p:EnableWinAppRunSupport=false',
        '/p:GenerateAppxPackageOnBuild=false', '/p:SelfContained=true', '/p:WindowsAppSDKSelfContained=true',
        '/p:PublishSingleFile=false', '/p:PublishTrimmed=false', '/p:DebugType=None', '/p:DebugSymbols=false',
        "/p:Version=$packageVersion", "/p:FileVersion=$version", "/p:PublishDir=$publishDirectory\",
        "/bl:$outputDirectory\build.binlog"
    )
    if ($PublishReadyToRun -ne '') {
        $msbuildArgs += "/p:PublishReadyToRun=$PublishReadyToRun"
    }
    & $MSBuildPath @msbuildArgs
    if ($LASTEXITCODE -ne 0) { throw "App publish failed. See $outputDirectory\build.binlog." }
    & (Join-Path $PSScriptRoot 'Test-ExePayload.ps1') -PublishDirectory $publishDirectory
    & (Join-Path $PSScriptRoot 'Copy-DistributionLicenses.ps1') -PublishDirectory $publishDirectory
    $portableFileName = "AdminConsoleFor1C-$packageVersion-win-x64-portable.zip"
    $portableZipPath = Join-Path $outputDirectory $portableFileName
    $buildInfo = [ordered]@{ Version = $packageVersion; FileVersion = [string]$version; PublishDirectory = $publishDirectory }
    if (-not $PublishOnly) {
        & (Join-Path $PSScriptRoot 'Build-ExeInstaller.ps1') -PublishDirectory $publishDirectory `
            -OutputDirectory $outputDirectory -Version $packageVersion -InnoSetupPath $InnoSetupPath
        if (Test-Path -LiteralPath $portableZipPath) { throw "Output already exists: $portableZipPath" }
        Add-Type -AssemblyName System.IO.Compression
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $publishRootPrefix = $publishDirectory.TrimEnd('\', '/') + '\'
        $archive = [IO.Compression.ZipFile]::Open($portableZipPath, [IO.Compression.ZipArchiveMode]::Create, [Text.UTF8Encoding]::new($false))
        try {
            foreach ($file in (Get-ChildItem -LiteralPath $publishDirectory -Recurse -File | Sort-Object FullName)) {
                $entryName = $file.FullName.Substring($publishRootPrefix.Length).Replace('\', '/')
                [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, $entryName, [IO.Compression.CompressionLevel]::Optimal)
            }
        } finally { $archive.Dispose() }
        $portableHash = (Get-FileHash -LiteralPath $portableZipPath -Algorithm SHA256).Hash.ToLowerInvariant()
        "$portableHash  $portableFileName" | Set-Content -LiteralPath (Join-Path $outputDirectory "AdminConsoleFor1C-$packageVersion-win-x64-portable.sha256") -Encoding ASCII
        Write-Output "Portable ZIP: $portableZipPath"
        $buildInfo.PortableZip = $portableZipPath
        & (Join-Path $PSScriptRoot 'New-WinGetManifest.ps1') `
            -InstallerPath (Join-Path $outputDirectory "AdminConsoleFor1C-$packageVersion-win-x64-setup.exe") -Version $packageVersion
    }
    [IO.File]::WriteAllText((Join-Path $outputDirectory 'build-info.json'), ($buildInfo | ConvertTo-Json) + "`r`n", [Text.UTF8Encoding]::new($false))
    Write-Output "Release output: $outputDirectory"
} finally { Pop-Location }
