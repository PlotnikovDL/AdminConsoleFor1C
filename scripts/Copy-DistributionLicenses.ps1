param([Parameter(Mandatory)][string]$PublishDirectory)

$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path $PSScriptRoot -Parent
$PublishDirectory = (Resolve-Path -LiteralPath $PublishDirectory).Path
$licenseDirectory = Join-Path $PublishDirectory 'Licenses'
if (Test-Path -LiteralPath $licenseDirectory) {
    Remove-Item -LiteralPath $licenseDirectory -Recurse -Force
}
New-Item -ItemType Directory -Path $licenseDirectory -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $repositoryRoot 'LICENSE') -Destination (Join-Path $PublishDirectory 'LICENSE.txt') -Force
Get-ChildItem -LiteralPath (Join-Path $repositoryRoot 'packaging\licenses') -File | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination $licenseDirectory -Force
}

$assetsPath = Join-Path $repositoryRoot 'src\AdminConsoleFor1C.App\obj\project.assets.json'
if (-not (Test-Path -LiteralPath $assetsPath -PathType Leaf)) {
    throw "Project assets file was not found: $assetsPath"
}
$appAssets = Get-Content -LiteralPath $assetsPath -Raw -Encoding UTF8 | ConvertFrom-Json

# Skip direct packages whose assets were explicitly excluded (ExcludeAssets="all" -> include="None").
$excludedPackages = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($framework in $appAssets.project.frameworks.PSObject.Properties) {
    if (-not $framework.Value.dependencies) { continue }
    foreach ($dependency in $framework.Value.dependencies.PSObject.Properties) {
        if ($dependency.Value.include -eq 'None') {
            [void]$excludedPackages.Add($dependency.Name)
        }
    }
}

$notices = [Collections.Generic.List[string]]::new()
$notices.Add('Third-party components used by AdminConsoleFor1C')
$notices.Add('The application MIT license does not replace the licenses of its dependencies.')
$notices.Add('Original license and notice files are included in this directory where provided by each package.')

$resolvedPackages = @{}
$packageEntries = @($appAssets.libraries.PSObject.Properties | Sort-Object Name)
foreach ($entry in $packageEntries) {
    if ($entry.Value.type -ne 'package') { continue }
    $parts = $entry.Name.Split('/', 2)
    $packageId = $parts[0]
    $packageVersion = if ($parts.Length -gt 1) { $parts[1] } else { '' }
    if ($packageId -like 'Microsoft.Windows.SDK.BuildTools*' -or $excludedPackages.Contains($packageId)) { continue }

    $packageDirectory = $null
    foreach ($folder in $appAssets.packageFolders.PSObject.Properties.Name) {
        $candidate = Join-Path $folder $entry.Value.path
        if (Test-Path -LiteralPath $candidate) { $packageDirectory = $candidate; break }
    }
    if (-not $packageDirectory) { throw "Restored package was not found: $($entry.Name)" }

    $nuspecFile = Get-ChildItem -LiteralPath $packageDirectory -Filter '*.nuspec' -File | Select-Object -First 1
    [xml]$nuspec = Get-Content -LiteralPath $nuspecFile.FullName -Raw -Encoding UTF8
    $metadata = $nuspec.package.metadata
    $repoUrl = if ($metadata.repository -and $metadata.repository.url) { ([string]$metadata.repository.url).TrimEnd('/') -replace '\.git$', '' } else { '' }
    $repoCommit = if ($metadata.repository -and $metadata.repository.commit) { [string]$metadata.repository.commit } else { '' }
    $licenseText = if ($metadata.license -is [Xml.XmlElement]) { $metadata.license.InnerText } else { [string]$metadata.license }

    $resolvedPackages[$packageId] = [PSCustomObject]@{
        Id            = $packageId
        Version       = $packageVersion
        License       = $licenseText
        RepositoryUrl = $repoUrl
        Commit        = $repoCommit
    }

    $notices.Add('')
    $notices.Add($entry.Name)
    $notices.Add('Authors: ' + [string]$metadata.authors)
    if ($licenseText) { $notices.Add('License: ' + $licenseText) }
    if ($metadata.licenseUrl) { $notices.Add('License URL: ' + [string]$metadata.licenseUrl) }
    if ($repoUrl) { $notices.Add('Source: ' + $repoUrl) }
    if ($repoCommit) { $notices.Add('Commit: ' + $repoCommit) }

    $prefix = $entry.Name.Replace('/', '-')
    foreach ($relativePath in @($entry.Value.files | Where-Object { $_ -match '(?i)(^|/)(licen[cs]e[^/]*|notice[^/]*|third-party-notices[^/]*)$' })) {
        $sourcePath = Join-Path $packageDirectory $relativePath
        $targetName = $prefix + '-' + $relativePath.Replace('/', '-')
        Copy-Item -LiteralPath $sourcePath -Destination (Join-Path $licenseDirectory $targetName) -Force
    }
}

$runtimeConfig = Get-Content -LiteralPath (Join-Path $PublishDirectory 'AdminConsoleFor1C.App.runtimeconfig.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$runtimeVersion = ($runtimeConfig.runtimeOptions.includedFrameworks | Where-Object name -eq 'Microsoft.NETCore.App').version
if (-not $runtimeVersion) { throw 'Could not determine the bundled Microsoft.NETCore.App version.' }
$runtimePackagePath = $null
foreach ($folder in $appAssets.packageFolders.PSObject.Properties.Name) {
    $candidate = Join-Path $folder "microsoft.netcore.app.runtime.win-x64\$runtimeVersion"
    if (Test-Path -LiteralPath $candidate) { $runtimePackagePath = $candidate; break }
}
if (-not $runtimePackagePath) { throw 'The bundled .NET runtime license package was not found.' }
foreach ($name in @('LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT')) {
    Copy-Item -LiteralPath (Join-Path $runtimePackagePath $name) -Destination (Join-Path $licenseDirectory ("dotnet-$runtimeVersion-$name")) -Force
}

$notices.Add('')
$notices.Add("Microsoft.NETCore.App $runtimeVersion; license and third-party notices: dotnet-$runtimeVersion-*.TXT")

if ($resolvedPackages.ContainsKey('FluentIcons.WinUI')) {
    $fi = $resolvedPackages['FluentIcons.WinUI']
    $fiUrl = if ($fi.RepositoryUrl) { $fi.RepositoryUrl } else { 'https://github.com/davidxuang/FluentIcons' }
    $fiDetails = @("version $($fi.Version)")
    if ($fi.Commit) { $fiDetails += "commit $($fi.Commit)" }
    $fiDetails += 'MIT; see FluentIcons.LICENSE.txt'
    $notices.Add("FluentIcons: $fiUrl ($($fiDetails -join ', '))")
    $notices.Add("Fluent UI System Icons: https://github.com/microsoft/fluentui-system-icons (MIT; bundled via FluentIcons.WinUI $($fi.Version); see FluentUI-System-Icons.LICENSE.txt)")
}

if ($resolvedPackages.ContainsKey('WinUI.TableView')) {
    $tv = $resolvedPackages['WinUI.TableView']
    $tvUrl = if ($tv.RepositoryUrl) { $tv.RepositoryUrl } else { 'https://github.com/w-ahmad/WinUI.TableView' }
    $tvDetails = @("version $($tv.Version)")
    if ($tv.Commit) { $tvDetails += "commit $($tv.Commit)" }
    $tvDetails += 'MIT; see WinUI.TableView.LICENSE.txt'
    $notices.Add("WinUI.TableView: $tvUrl ($($tvDetails -join ', '))")
}

$utf8NoBom = [Text.UTF8Encoding]::new($false)
[IO.File]::WriteAllLines((Join-Path $licenseDirectory 'THIRD-PARTY-NOTICES.txt'), $notices, $utf8NoBom)
Write-Output "Distribution licenses copied: $licenseDirectory"
