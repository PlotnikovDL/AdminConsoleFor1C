param([Parameter(Mandatory)][string]$PublishDirectory)

$ErrorActionPreference = 'Stop'
$PublishDirectory = (Resolve-Path -LiteralPath $PublishDirectory).Path
foreach ($relativePath in @(
    'AdminConsoleFor1C.App.exe', 'AdminConsoleFor1C.App.dll', 'AdminConsoleFor1C.App.pri', 'Assets\AppIcon.ico',
    'coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll', 'System.Private.CoreLib.dll',
    'Microsoft.UI.Xaml.dll', 'Microsoft.WindowsAppRuntime.dll',
    'ru-RU\Microsoft.ui.xaml.dll.mui', 'en-US\Microsoft.ui.xaml.dll.mui'
)) {
    if (-not (Test-Path -LiteralPath (Join-Path $PublishDirectory $relativePath) -PathType Leaf)) {
        throw "Missing payload file: $relativePath"
    }
}
if (Test-Path -LiteralPath (Join-Path $PublishDirectory 'ElevatedWorker')) {
    throw 'Unexpected legacy ElevatedWorker directory found in publish output.'
}
if (Test-Path -LiteralPath (Join-Path $PublishDirectory 'NpuDetect')) {
    throw 'Unexpected WinAppSDK AI/ML directory found in publish output: NpuDetect.'
}
$runtimeConfigPath = Join-Path $PublishDirectory 'AdminConsoleFor1C.App.runtimeconfig.json'
$configuration = Get-Content -LiteralPath $runtimeConfigPath -Raw -Encoding UTF8 | ConvertFrom-Json
if ($configuration.runtimeOptions.framework -or $configuration.runtimeOptions.frameworks -or -not $configuration.runtimeOptions.includedFrameworks) {
    throw 'A self-contained runtime is required: AdminConsoleFor1C.App.runtimeconfig.json'
}
$unexpected = @(Get-ChildItem -LiteralPath $PublishDirectory -Recurse -File | Where-Object {
    $_.Extension -in @('.pfx', '.pdb', '.binlog', '.cs', '.csproj', '.ps1', '.msix', '.appx') -or
    $_.Name -in @(
        'server-connections.json', 'credentials.dat', 'auth.json',
        'backup-jobs.json', 'backup-history.json', 'backup-credentials.dat',
        'ragent.exe', 'ras.exe', 'rac.exe', 'AppxSignature.p7x',
        'onnxruntime.dll', 'onnxruntime_providers_shared.dll', 'Microsoft.ML.OnnxRuntime.dll',
        'DirectML.dll', 'NPUDetect.dll', 'SessionHandleIPCProxyStub.dll',
        'System.Numerics.Tensors.dll', 'Microsoft.Graphics.Internal.Imaging.winmd',
        'Microsoft.Windows.Internal.Vision.winmd', 'Microsoft.Windows.PrivateCommon.winmd',
        'Microsoft.Windows.Private.Workloads.SessionManager.winmd', 'Microsoft.Windows.SemanticSearch.winmd',
        'Microsoft.WindowsAppRuntime.Insights.Resource.dll', 'WindowsAppRuntime.DeploymentExtensions.OneCore.dll',
        'WindowsAppRuntime.png'
    ) -or
    $_.Name -like 'Microsoft.Windows.AI.*' -or
    $_.Name -like 'Microsoft.Windows.Widgets.*' -or
    $_.Name -like 'Microsoft.Windows.Workloads.*' -or
    $_.Name -like 'Microsoft.Windows.Vision*' -or
    $_.Name -like 'Microsoft.Graphics.Imaging*' -or
    $_.Name -like 'WindowsAppSdk.AppxDeploymentExtensions.Desktop*' -or
    $_.Name -like 'workloads*.json'
})
if ($unexpected.Count) { throw "Unexpected distribution files: $($unexpected.FullName -join ', ')" }
$allowedLocales = [Collections.Generic.HashSet[string]]::new([string[]]@('ru', 'ru-RU', 'en', 'en-US'), [StringComparer]::OrdinalIgnoreCase)
$rootPrefix = $PublishDirectory.TrimEnd('\', '/') + '\'
$unexpectedLocales = @(Get-ChildItem -LiteralPath $PublishDirectory -Recurse -Filter '*.mui' -File | Where-Object {
    $relative = $_.FullName.Substring($rootPrefix.Length)
    $topFolder = ($relative -split '[\\/]')[0]
    -not $allowedLocales.Contains($topFolder)
})
if ($unexpectedLocales.Count) { throw "Unexpected native .mui locale files: $($unexpectedLocales.FullName -join ', ')" }
Write-Output 'EXE payload verified: single executable, allowed locales and self-contained runtimes.'
