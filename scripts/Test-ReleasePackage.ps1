param([Parameter(Mandatory)][string]$PackagePath)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$package = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $PackagePath).Path)
$entries = [Collections.Generic.Dictionary[string, IO.Compression.ZipArchiveEntry]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($entry in $package.Entries) { $entries.Add($entry.FullName, $entry) }
function Read-PackageText([string]$Name) {
    if (-not $entries.ContainsKey($Name)) { throw "Missing package entry: $Name" }
    $entry = $entries[$Name]
    $reader = [IO.StreamReader]::new($entry.Open())
    try { return $reader.ReadToEnd() } finally { $reader.Dispose() }
}
try {
    foreach ($name in @(
        'AppxManifest.xml', 'resources.pri', 'AdminConsoleFor1C.App.exe',
        'AdminConsoleFor1C.App.dll', 'AdminConsoleFor1C.App.runtimeconfig.json',
        'coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll', 'System.Private.CoreLib.dll',
        'Microsoft.UI.Xaml.dll', 'Microsoft.WindowsAppRuntime.dll', 'Assets/AppIcon.ico',
        'ru-RU/Microsoft.ui.xaml.dll.mui', 'en-US/Microsoft.ui.xaml.dll.mui'
    )) {
        if (-not $entries.ContainsKey($name)) { throw "Missing package entry: $name" }
    }

    [xml]$manifest = Read-PackageText 'AppxManifest.xml'
    if ($manifest.Package.Identity.ProcessorArchitecture -ne 'x64') { throw 'Expected x64 package.' }
    $frameworkDependencies = @($manifest.Package.Dependencies.ChildNodes | Where-Object LocalName -eq 'PackageDependency')
    if ($frameworkDependencies.Count -gt 0) { throw "Unexpected external package dependencies: $($frameworkDependencies.Name -join ', ')" }
    $config = (Read-PackageText 'AdminConsoleFor1C.App.runtimeconfig.json') | ConvertFrom-Json
    if ($config.runtimeOptions.framework -or $config.runtimeOptions.frameworks) { throw 'Framework-dependent runtime: AdminConsoleFor1C.App.runtimeconfig.json' }
    if (-not $config.runtimeOptions.includedFrameworks) { throw 'Bundled runtime not declared: AdminConsoleFor1C.App.runtimeconfig.json' }
    $unexpectedFiles = @($package.Entries | Where-Object {
        $_.FullName -match '(?i)(\.(pfx|pdb|binlog|cs|csproj|ps1)$|(^|/)(ElevatedWorker/|NpuDetect/|server-connections\.json|credentials\.dat|auth\.json|\.git/|ragent\.exe|ras\.exe|rac\.exe|onnxruntime(_providers_shared)?\.dll|Microsoft\.ML\.OnnxRuntime\.dll|DirectML\.dll|NPUDetect\.dll|SessionHandleIPCProxyStub\.dll|System\.Numerics\.Tensors\.dll|Microsoft\.Windows\.AI\.|Microsoft\.Windows\.Widgets\.|Microsoft\.Windows\.Workloads\.|Microsoft\.Windows\.Vision|Microsoft\.Windows\.Internal\.Vision\.winmd|Microsoft\.Windows\.PrivateCommon\.winmd|Microsoft\.Windows\.Private\.Workloads\.SessionManager\.winmd|Microsoft\.Windows\.SemanticSearch\.winmd|Microsoft\.Graphics\.Imaging|Microsoft\.Graphics\.Internal\.Imaging\.winmd|Microsoft\.WindowsAppRuntime\.Insights\.Resource\.dll|WindowsAppRuntime\.DeploymentExtensions\.OneCore\.dll|WindowsAppRuntime\.png|WindowsAppSdk\.AppxDeploymentExtensions\.Desktop|workloads.*\.json$))'
    })
    if ($unexpectedFiles.Count) { throw "Unexpected release files: $($unexpectedFiles.FullName -join ', ')" }
    $unexpectedLocales = @($package.Entries | Where-Object {
        $_.FullName -like '*.mui' -and $_.FullName -notmatch '(?i)^(ru|ru-RU|en|en-US)/'
    })
    if ($unexpectedLocales.Count) { throw "Unexpected native .mui locale entries: $($unexpectedLocales.FullName -join ', ')" }
    Write-Output "Package structure verified: $($manifest.Package.Identity.Name) $($manifest.Package.Identity.Version), x64, $($package.Entries.Count) entries."
}
finally { $package.Dispose() }
