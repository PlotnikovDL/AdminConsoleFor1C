param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [string]$OutputDirectory = '',
    [switch]$SkipBuild,
    [switch]$SkipTests,
    [switch]$SkipSlopwatch,
    [switch]$SkipVulnerabilities,
    [switch]$IncludeLiveUi,
    [string]$UiExecutablePath = '',
    [int]$UiProcessId = 0,
    [string]$UiSections = '',
    [switch]$Strict
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)

$repositoryRoot = Split-Path $PSScriptRoot -Parent
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $repositoryRoot 'artifacts\quality-audit'
}
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$OutputDirectory = (Resolve-Path -LiteralPath $OutputDirectory).Path

$findings = [System.Collections.Generic.List[object]]::new()
$stages = [System.Collections.Generic.List[object]]::new()

function Add-Finding {
    param(
        [string]$Stage,
        [ValidateSet('Error', 'Warning', 'Info')][string]$Severity,
        [string]$Rule,
        [string]$Location,
        [string]$Message
    )
    $findings.Add([pscustomobject]@{
        Stage    = $Stage
        Severity = $Severity
        Rule     = $Rule
        Location = $Location
        Message  = $Message
    })
}

function Add-StageResult {
    param(
        [string]$Name,
        [ValidateSet('Passed', 'Warning', 'Failed', 'Skipped')][string]$Status,
        [string]$Summary
    )
    $stages.Add([pscustomobject]@{
        Name    = $Name
        Status  = $Status
        Summary = $Summary
    })
    $tag = switch ($Status) {
        'Passed'  { '[PASS]' }
        'Warning' { '[WARN]' }
        'Failed'  { '[FAIL]' }
        'Skipped' { '[SKIP]' }
    }
    Write-Output "$tag ${Name}: $Summary"
}

function Get-RepoTrackedFiles {
    param([string]$Root)
    $files = & git -C $Root ls-files 2>$null
    if ($LASTEXITCODE -eq 0 -and $files) {
        return @($files | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
    }
    return @(Get-ChildItem -LiteralPath $Root -Recurse -File |
        Where-Object { $_.FullName -notmatch '\\(bin|obj|\.git|artifacts|publish|TestResults)\\' } |
        ForEach-Object { $_.FullName.Substring($Root.Length + 1).Replace('\', '/') })
}

Push-Location $repositoryRoot
try {
    $trackedFiles = Get-RepoTrackedFiles -Root $repositoryRoot

    # =========================================================================
    # Stage 1: Build + Roslyn / WinUIAnalyzer / Meziantou.Analyzer
    # =========================================================================
    if (-not $SkipBuild) {
        $buildArgs = @('build', 'AdminConsoleFor1C.slnx', '-c', $Configuration, '--nologo', '--no-incremental')
        $prevErrorPref = $ErrorActionPreference
        $ErrorActionPreference = 'Continue'
        $buildOutput = & dotnet @buildArgs 2>&1
        $buildExit = $LASTEXITCODE
        $ErrorActionPreference = $prevErrorPref

        $uniqueWarnings = [System.Collections.Generic.Dictionary[string, object]]::new([StringComparer]::OrdinalIgnoreCase)
        $uniqueErrors = [System.Collections.Generic.Dictionary[string, object]]::new([StringComparer]::OrdinalIgnoreCase)

        foreach ($lineObj in $buildOutput) {
            $line = [string]$lineObj
            if ($line -match '^\s*(?:[0-9]+>)?(.+?)\((\d+)(?:,\d+(?:,\d+,\d+)?)?\):\s+(warning|error)\s+([A-Z]+\d+):\s*(.+?)(?:\s+\[[^\]]+\])?\s*$') {
                $filePath = $Matches[1].Trim()
                $lineNum = $Matches[2]
                $kind = $Matches[3]
                $diagId = $Matches[4]
                $msg = $Matches[5].Trim()
                if ($filePath.StartsWith($repositoryRoot, [StringComparison]::OrdinalIgnoreCase)) {
                    $filePath = $filePath.Substring($repositoryRoot.Length + 1).Replace('\', '/')
                }
                $key = "$filePath`:$lineNum`:$diagId"
                $entry = [pscustomobject]@{ Id = $diagId; Location = "${filePath}:${lineNum}"; Message = $msg }
                if ($kind -eq 'error') {
                    $uniqueErrors[$key] = $entry
                } else {
                    $uniqueWarnings[$key] = $entry
                }
            }
        }

        foreach ($e in $uniqueErrors.Values) {
            Add-Finding -Stage 'Build' -Severity 'Error' -Rule $e.Id -Location $e.Location -Message $e.Message
        }

        $wuiCount = 0
        foreach ($w in $uniqueWarnings.Values) {
            $sev = 'Warning'
            if ($w.Id -like 'WUI*') {
                $wuiCount++
                $sev = 'Error'
            }
            Add-Finding -Stage 'Build' -Severity $sev -Rule $w.Id -Location $w.Location -Message $w.Message
        }

        $warnCount = $uniqueWarnings.Count
        $errCount = $uniqueErrors.Count
        if ($buildExit -ne 0 -or $errCount -gt 0 -or $wuiCount -gt 0) {
            Add-StageResult -Name 'Build & Analyzers' -Status 'Failed' -Summary "exit=$buildExit, errors=$errCount, WUI=$wuiCount, warnings=$warnCount"
        } elseif ($warnCount -gt 0) {
            $status = if ($Strict) { 'Failed' } else { 'Warning' }
            Add-StageResult -Name 'Build & Analyzers' -Status $status -Summary "0 errors, 0 WUI findings, $warnCount analyzer warning(s)"
        } else {
            Add-StageResult -Name 'Build & Analyzers' -Status 'Passed' -Summary '0 errors, 0 warnings (WinUIAnalyzer + .NET + Meziantou)'
        }
    } else {
        Add-StageResult -Name 'Build & Analyzers' -Status 'Skipped' -Summary 'Skipped via -SkipBuild'
    }

    # =========================================================================
    # Stage 2: Static WinUI 3 / XAML / C# / Repo Hygiene Audit
    # =========================================================================
    $staticErrorsBefore = ($findings | Where-Object { $_.Severity -eq 'Error' }).Count
    $staticWarningsBefore = ($findings | Where-Object { $_.Severity -eq 'Warning' }).Count

    $xamlFiles = @($trackedFiles | Where-Object { $_ -like 'src/*.xaml' -or $_ -like 'src/*/*.xaml' -or $_ -match '^src/.*\.xaml$' })
    $bindingCount = 0

    foreach ($relPath in $xamlFiles) {
        $fullPath = Join-Path $repositoryRoot ($relPath.Replace('/', '\'))
        if (-not (Test-Path -LiteralPath $fullPath)) { continue }
        $text = [IO.File]::ReadAllText($fullPath, [Text.UTF8Encoding]::new($false, $true))
        $lines = $text -split "`r?`n"

        # 2.1 Legacy UWP XAML namespaces / APIs
        for ($i = 0; $i -lt $lines.Count; $i++) {
            if ($lines[$i] -match 'Windows\.UI\.Xaml|Windows\.UI\.Core') {
                Add-Finding -Stage 'StaticXaml' -Severity 'Error' -Rule 'XAML001' -Location "${relPath}:$($i + 1)" -Message 'Legacy UWP namespace detected; use Microsoft.UI.Xaml.'
            }
        }

        # 2.2 Hardcoded hex colors outside ThemeDictionaries / AppThemeResources
        $isThemeDictFile = $relPath -eq 'src/AdminConsoleFor1C.App/Styles/AppThemeResources.xaml'
        if (-not $isThemeDictFile) {
            $inThemeDict = $false
            for ($i = 0; $i -lt $lines.Count; $i++) {
                $line = $lines[$i]
                if ($line -match '<ResourceDictionary\.ThemeDictionaries') { $inThemeDict = $true }
                if (-not $inThemeDict -and $line -match '(?:Background|Foreground|BorderBrush|Fill|Stroke|Color)\s*=\s*"#[0-9A-Fa-f]{6,8}"') {
                    Add-Finding -Stage 'StaticXaml' -Severity 'Warning' -Rule 'XAML002' -Location "${relPath}:$($i + 1)" -Message 'Hardcoded hex color in XAML outside ThemeDictionaries; prefer {ThemeResource}.'
                }
                if ($line -match '</ResourceDictionary\.ThemeDictionaries>') { $inThemeDict = $false }
            }
        }

        # 2.3 ThemeDictionaries must include HighContrast when overriding Light or Default
        if ($text -match '<ResourceDictionary\.ThemeDictionaries>') {
            $hasLightOrDefault = ($text -match 'x:Key="Light"') -or ($text -match 'x:Key="Default"')
            $hasHighContrast = $text -match 'x:Key="HighContrast"'
            if ($hasLightOrDefault -and -not $hasHighContrast) {
                Add-Finding -Stage 'StaticXaml' -Severity 'Error' -Rule 'XAML003' -Location $relPath -Message 'ThemeDictionaries defines Light/Default without an explicit HighContrast dictionary.'
            }
        }

        # 2.4 ContentDialog subclasses should use DefaultContentDialogStyle
        if ($relPath -match '^src/.*/Dialogs/.*\.xaml$' -and $text -match '<ContentDialog\b') {
            if ($text -notmatch 'DefaultContentDialogStyle') {
                Add-Finding -Stage 'StaticXaml' -Severity 'Warning' -Rule 'XAML004' -Location $relPath -Message 'ContentDialog subclass does not reference DefaultContentDialogStyle.'
            }
        }

        # 2.5 Reflection {Binding ...} inventory (excluding TemplateBinding and TableViewBound/TextColumn)
        for ($i = 0; $i -lt $lines.Count; $i++) {
            $line = $lines[$i]
            if ($line -match '\{Binding\b' -and $line -notmatch 'TableViewTextColumn|TableViewBoundColumn|Binding\s*=\s*"\{Binding') {
                $bindingCount++
                Add-Finding -Stage 'StaticXaml' -Severity 'Info' -Rule 'XAML005' -Location "${relPath}:$($i + 1)" -Message 'Runtime {Binding} found; verify whether compiled {x:Bind} can be used.'
            }
        }

        # 2.6 XML structural checks: icon-only buttons accessibility & InfoBar IsOpen OneWay pitfall
        try {
            [xml]$xmlDoc = $text
            $allElements = $xmlDoc.SelectNodes('//*')
            foreach ($el in $allElements) {
                $localName = $el.LocalName

                if ($localName -in @('Button', 'ToggleButton', 'DropDownButton', 'AppBarButton')) {
                    $hasVisibleTextAttr = $false
                    foreach ($attrName in @('Content', 'Label')) {
                        $val = $el.GetAttribute($attrName)
                        if (-not [string]::IsNullOrWhiteSpace($val)) { $hasVisibleTextAttr = $true; break }
                    }
                    $hasVisualChild = $el.SelectNodes('.//*[local-name()="StackPanel" or local-name()="Grid" or substring(local-name(), string-length(local-name()) - 3) = "Icon"]').Count -gt 0
                    if (-not $hasVisibleTextAttr -and $hasVisualChild) {
                        $hasA11yName = $false
                        foreach ($attr in $el.Attributes) {
                            if ($attr.LocalName -eq 'AutomationProperties.Name' -and -not [string]::IsNullOrWhiteSpace($attr.Value)) {
                                $hasA11yName = $true
                                break
                            }
                        }
                        if (-not $hasA11yName) {
                            $elName = $el.GetAttribute('Name', 'http://schemas.microsoft.com/winfx/2006/xaml')
                            if ([string]::IsNullOrWhiteSpace($elName)) { $elName = $localName }
                            Add-Finding -Stage 'StaticXaml' -Severity 'Warning' -Rule 'A11Y001' -Location $relPath -Message "Composite/icon $localName ('$elName') lacks AutomationProperties.Name (WinUI UIA Name is null for StackPanel/icon content)."
                        }
                    }
                }

                if ($localName -eq 'InfoBar') {
                    $isOpen = $el.GetAttribute('IsOpen')
                    $isClosable = $el.GetAttribute('IsClosable')
                    $closedHandler = $el.GetAttribute('Closed')
                    if ($isOpen -match 'x:Bind' -and $isOpen -match 'OneWay' -and $isClosable -ne 'False' -and [string]::IsNullOrWhiteSpace($closedHandler)) {
                        Add-Finding -Stage 'StaticXaml' -Severity 'Warning' -Rule 'XAML006' -Location $relPath -Message 'InfoBar binds IsOpen OneWay without IsClosable="False" or Closed handler (close button breaks OneWay binding).'
                    }
                }
            }
        } catch {
            Add-Finding -Stage 'StaticXaml' -Severity 'Error' -Rule 'XAML000' -Location $relPath -Message "Invalid XML: $($_.Exception.Message)"
        }
    }

    # 2.7 C# architecture & WinUI rules
    $csFiles = @($trackedFiles | Where-Object { $_ -match '^src/.*\.cs$' })
    foreach ($relPath in $csFiles) {
        $fullPath = Join-Path $repositoryRoot ($relPath.Replace('/', '\'))
        if (-not (Test-Path -LiteralPath $fullPath)) { continue }
        $text = [IO.File]::ReadAllText($fullPath, [Text.UTF8Encoding]::new($false, $true))
        $lines = $text -split "`r?`n"

        # Clean architecture layer boundary check
        if ($relPath -like 'src/AdminConsoleFor1C.Core/*' -or $relPath -like 'src/AdminConsoleFor1C.Application/*') {
            for ($i = 0; $i -lt $lines.Count; $i++) {
                if ($lines[$i] -match '^\s*using\s+(Microsoft\.UI\.|Windows\.UI\.|System\.ServiceProcess)') {
                    Add-Finding -Stage 'StaticCode' -Severity 'Error' -Rule 'ARCH001' -Location "${relPath}:$($i + 1)" -Message 'Core/Application layer must not depend on WinUI or Windows Services.'
                }
            }
        }

        # Legacy UWP runtime APIs in C#
        for ($i = 0; $i -lt $lines.Count; $i++) {
            if ($lines[$i] -match '\bWindows\.UI\.Xaml\b|\bCoreDispatcher\b|ApplicationView\.GetForCurrentView|Window\.Current\b') {
                Add-Finding -Stage 'StaticCode' -Severity 'Error' -Rule 'WINUI001' -Location "${relPath}:$($i + 1)" -Message 'Legacy UWP API detected; use WinUI 3 / Windows App SDK equivalent.'
            }
            if ($lines[$i] -match '\basync\s+void\s+([A-Za-z0-9_]+)\s*\(([^)]*)\)') {
                $methodName = $Matches[1]
                $params = $Matches[2]
                $isLikelyEventHandler = ($params -match 'EventArgs|RoutedEventArgs|sender|NavigationView|SelectorBar|InfoBar|ContentDialog|Window') -or ($methodName -match '^On[A-Z]|_[A-Z]')
                if (-not $isLikelyEventHandler) {
                    Add-Finding -Stage 'StaticCode' -Severity 'Warning' -Rule 'CS001' -Location "${relPath}:$($i + 1)" -Message "async void method '$methodName' outside event handler; prefer async Task."
                }
            }
        }
    }

    # 2.8 Repo hygiene: PowerShell 5.1 UTF-8 BOM for Cyrillic, secrets/PII paths, tracked .lic
    foreach ($relPath in $trackedFiles) {
        if ($relPath -match '\.lic$') {
            Add-Finding -Stage 'Hygiene' -Severity 'Error' -Rule 'SEC001' -Location $relPath -Message 'License file (.lic) must not be tracked in Git.'
            continue
        }
        if ($relPath -match '\.(png|jpg|jpeg|ico|pfx|cer|msix|msixbundle|exe|dll|zip)$') { continue }
        $fullPath = Join-Path $repositoryRoot ($relPath.Replace('/', '\'))
        if (-not (Test-Path -LiteralPath $fullPath)) { continue }

        $bytes = [IO.File]::ReadAllBytes($fullPath)
        $hasUtf8Bom = ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF)
        $text = [Text.UTF8Encoding]::new($false).GetString($bytes)

        if ($relPath -match '\.ps1$' -and $text -match '[\u0400-\u04FF]' -and -not $hasUtf8Bom) {
            Add-Finding -Stage 'Hygiene' -Severity 'Error' -Rule 'PS001' -Location $relPath -Message 'PowerShell script with Cyrillic must be saved with UTF-8 BOM for PowerShell 5.1.'
        }

        if ($relPath -notmatch '^(\.slopwatch/|docs/screenshots/)' -and $relPath -ne 'scripts/Invoke-QualityAudit.ps1') {
            $lines = $text -split "`r?`n"
            for ($i = 0; $i -lt $lines.Count; $i++) {
                $line = $lines[$i]
                if ($line -match 'sk-[A-Za-z0-9]{20,}|ghp_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}') {
                    Add-Finding -Stage 'Hygiene' -Severity 'Error' -Rule 'SEC002' -Location "${relPath}:$($i + 1)" -Message 'Potential API token or secret detected.'
                }
                if ($line -match 'C:\\Users\\([A-Za-z0-9._-]+)') {
                    $u = $Matches[1]
                    if ($u -notin @('admin', 'user', 'username', 'Public', 'Default', 'runneradmin', 'Example')) {
                        Add-Finding -Stage 'Hygiene' -Severity 'Error' -Rule 'SEC003' -Location "${relPath}:$($i + 1)" -Message "Hardcoded local user path 'C:\Users\$u' detected."
                    }
                }
            }
        }
    }

    # 2.9 Git diff whitespace / conflict marker check
    $prevErrorPref = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    $diffCheck = & git -C $repositoryRoot diff --check 2>&1
    $diffCheckExit = $LASTEXITCODE
    $ErrorActionPreference = $prevErrorPref
    if ($diffCheckExit -ne 0 -and $diffCheck) {
        $hasConflict = ($diffCheck | Where-Object { $_ -match 'conflict marker' }).Count -gt 0
        $sev = if ($hasConflict) { 'Error' } else { 'Warning' }
        Add-Finding -Stage 'Hygiene' -Severity $sev -Rule 'GIT001' -Location 'working-tree' -Message ("git diff --check reported issues: " + (($diffCheck | Select-Object -First 3) -join '; '))
    }

    $staticErrors = ($findings | Where-Object { $_.Severity -eq 'Error' }).Count - $staticErrorsBefore
    $staticWarnings = ($findings | Where-Object { $_.Severity -eq 'Warning' }).Count - $staticWarningsBefore
    if ($staticErrors -gt 0) {
        Add-StageResult -Name 'Static XAML/C#/Hygiene' -Status 'Failed' -Summary "$staticErrors error(s), $staticWarnings warning(s), $bindingCount {Binding} info"
    } elseif ($staticWarnings -gt 0) {
        $status = if ($Strict) { 'Failed' } else { 'Warning' }
        Add-StageResult -Name 'Static XAML/C#/Hygiene' -Status $status -Summary "0 errors, $staticWarnings warning(s), $bindingCount {Binding} info"
    } else {
        Add-StageResult -Name 'Static XAML/C#/Hygiene' -Status 'Passed' -Summary "0 errors, 0 warnings ($($xamlFiles.Count) XAML, $($csFiles.Count) C#, $bindingCount {Binding} info)"
    }

    # =========================================================================
    # Stage 3: Slopwatch Anti-Slop Check
    # =========================================================================
    if (-not $SkipSlopwatch) {
        $manifestPath = Join-Path $repositoryRoot '.config\dotnet-tools.json'
        $baselinePath = Join-Path $repositoryRoot '.slopwatch\baseline.json'
        if ((Test-Path -LiteralPath $manifestPath) -and (Test-Path -LiteralPath $baselinePath)) {
            $prevErrorPref = $ErrorActionPreference
            $ErrorActionPreference = 'Continue'
            $null = & dotnet tool restore --verbosity quiet 2>&1
            $slopOut = & dotnet slopwatch analyze --exclude "artifacts/**" "publish/**" "TestResults/**" --fail-on warning --stats 2>&1
            $slopExit = $LASTEXITCODE
            $ErrorActionPreference = $prevErrorPref

            if ($slopExit -ne 0) {
                $summaryLine = ($slopOut | Select-Object -First 10) -join ' | '
                Add-Finding -Stage 'Slopwatch' -Severity 'Error' -Rule 'SLOP' -Location '.slopwatch/baseline.json' -Message "New AI-slop pattern(s) detected: $summaryLine"
                Add-StageResult -Name 'Slopwatch Anti-Slop' -Status 'Failed' -Summary "New slop patterns detected (exit=$slopExit)"
            } else {
                $statsLine = ($slopOut | Where-Object { $_ -match '^Stats:' } | Select-Object -First 1)
                Add-StageResult -Name 'Slopwatch Anti-Slop' -Status 'Passed' -Summary $(if ($statsLine) { [string]$statsLine } else { '0 new issues' })
            }
        } else {
            Add-StageResult -Name 'Slopwatch Anti-Slop' -Status 'Skipped' -Summary 'Manifest or .slopwatch/baseline.json not found'
        }
    } else {
        Add-StageResult -Name 'Slopwatch Anti-Slop' -Status 'Skipped' -Summary 'Skipped via -SkipSlopwatch'
    }

    # =========================================================================
    # Stage 4: Unit Tests & ViewModel State Checks
    # =========================================================================
    if (-not $SkipTests) {
        $testScript = Join-Path $PSScriptRoot 'Invoke-Tests.ps1'
        $prevErrorPref = $ErrorActionPreference
        $ErrorActionPreference = 'Continue'
        $testOutput = @()
        $testExit = 0
        try {
            $testOutput = & $testScript -Configuration $Configuration -NoBuild:(-not $SkipBuild) 2>&1
            $testExit = $LASTEXITCODE
        } catch {
            $testOutput = @($_.Exception.Message)
            $testExit = if ($LASTEXITCODE -ne 0) { $LASTEXITCODE } else { 1 }
        } finally {
            $ErrorActionPreference = $prevErrorPref
        }

        if ($testExit -ne 0) {
            $tail = ($testOutput | Select-Object -Last 8) -join ' | '
            Add-Finding -Stage 'Tests' -Severity 'Error' -Rule 'TEST001' -Location 'scripts/Invoke-Tests.ps1' -Message "Tests failed (exit=$testExit): $tail"
            Add-StageResult -Name 'Unit & State Tests' -Status 'Failed' -Summary "Failed with exit code $testExit"
        } else {
            Add-StageResult -Name 'Unit & State Tests' -Status 'Passed' -Summary 'xUnit suites + Infobase/Session/ClusterLicense state checks passed'
        }
    } else {
        Add-StageResult -Name 'Unit & State Tests' -Status 'Skipped' -Summary 'Skipped via -SkipTests'
    }

    # =========================================================================
    # Stage 5: NuGet Security & Vulnerability Scan
    # =========================================================================
    if (-not $SkipVulnerabilities) {
        $prevErrorPref = $ErrorActionPreference
        $ErrorActionPreference = 'Continue'
        $vulnJsonRaw = & dotnet list AdminConsoleFor1C.slnx package --vulnerable --include-transitive --format json 2>&1
        $vulnExit = $LASTEXITCODE
        $ErrorActionPreference = $prevErrorPref

        $jsonStart = -1
        for ($i = 0; $i -lt $vulnJsonRaw.Count; $i++) {
            if ([string]$vulnJsonRaw[$i] -match '^\s*\{') { $jsonStart = $i; break }
        }
        if ($vulnExit -eq 0 -and $jsonStart -ge 0) {
            try {
                $vulnObj = ($vulnJsonRaw[$jsonStart..($vulnJsonRaw.Count - 1)] -join "`n") | ConvertFrom-Json
                $vulnCount = 0
                foreach ($proj in $vulnObj.projects) {
                    foreach ($fw in $proj.frameworks) {
                        foreach ($bucket in @($fw.topLevelPackages, $fw.transitivePackages)) {
                            foreach ($pkg in $bucket) {
                                foreach ($v in $pkg.vulnerabilities) {
                                    $vulnCount++
                                    Add-Finding -Stage 'Security' -Severity 'Error' -Rule 'NUGET-VULN' -Location $pkg.id -Message "$($pkg.resolvedVersion) ($($v.severity)): $($v.advisoryurl)"
                                }
                            }
                        }
                    }
                }
                if ($vulnCount -gt 0) {
                    Add-StageResult -Name 'NuGet Vulnerabilities' -Status 'Failed' -Summary "$vulnCount vulnerable package reference(s) found"
                } else {
                    Add-StageResult -Name 'NuGet Vulnerabilities' -Status 'Passed' -Summary '0 known vulnerable packages (direct + transitive)'
                }
            } catch {
                Add-StageResult -Name 'NuGet Vulnerabilities' -Status 'Warning' -Summary "Could not parse vulnerability JSON: $($_.Exception.Message)"
            }
        } else {
            Add-StageResult -Name 'NuGet Vulnerabilities' -Status 'Skipped' -Summary 'NuGet vulnerability feed unavailable (offline or feed error)'
        }
    } else {
        Add-StageResult -Name 'NuGet Vulnerabilities' -Status 'Skipped' -Summary 'Skipped via -SkipVulnerabilities'
    }

    # =========================================================================
    # Stage 6: Live Window UI & Axe.Windows Accessibility Audit (opt-in)
    # =========================================================================
    if ($IncludeLiveUi) {
        $uiAuditProj = Join-Path $repositoryRoot 'tests\AdminConsoleFor1C.UiAudit\AdminConsoleFor1C.UiAudit.csproj'
        if (-not (Test-Path -LiteralPath $uiAuditProj)) {
            Add-Finding -Stage 'LiveUi' -Severity 'Error' -Rule 'UI000' -Location 'tests/AdminConsoleFor1C.UiAudit' -Message 'Live UI audit harness project not found.'
            Add-StageResult -Name 'Live UI & Axe.Windows' -Status 'Failed' -Summary 'Harness project missing'
        } else {
            $uiOutDir = Join-Path $OutputDirectory 'live-ui'
            New-Item -ItemType Directory -Path $uiOutDir -Force | Out-Null

            $exeToRun = $UiExecutablePath
            if ($UiProcessId -le 0 -and [string]::IsNullOrWhiteSpace($exeToRun)) {
                $appStageDir = Join-Path $OutputDirectory 'live-ui-app'
                Write-Output "Preparing unpackaged WinUI 3 binary for live UI audit in $appStageDir ..."
                $prevErrorPref = $ErrorActionPreference
                $ErrorActionPreference = 'Continue'
                $pubOut = & dotnet publish 'src\AdminConsoleFor1C.App\AdminConsoleFor1C.App.csproj' `
                    -c $Configuration -r win-x64 `
                    -p:Platform=x64 -p:WindowsPackageType=None -p:EnableWinAppRunSupport=false `
                    -p:GenerateAppxPackageOnBuild=false -p:SelfContained=true -p:WindowsAppSDKSelfContained=true `
                    -p:PublishReadyToRun=false -p:PublishTrimmed=false `
                    -o $appStageDir --nologo 2>&1
                $pubExit = $LASTEXITCODE
                $ErrorActionPreference = $prevErrorPref
                if ($pubExit -ne 0) {
                    Add-Finding -Stage 'LiveUi' -Severity 'Error' -Rule 'UI001' -Location 'AdminConsoleFor1C.App' -Message ("Unpackaged publish for UI audit failed: " + (($pubOut | Select-Object -Last 6) -join ' | '))
                    Add-StageResult -Name 'Live UI & Axe.Windows' -Status 'Failed' -Summary "Unpackaged publish failed (exit=$pubExit)"
                } else {
                    $exeToRun = Join-Path $appStageDir 'AdminConsoleFor1C.App.exe'
                }
            }

            if ($UiProcessId -gt 0 -or (-not [string]::IsNullOrWhiteSpace($exeToRun) -and (Test-Path -LiteralPath $exeToRun))) {
                $auditArgs = @('run', '--project', $uiAuditProj, '-c', $Configuration, '--', '--out', $uiOutDir)
                if ($UiProcessId -gt 0) {
                    $auditArgs += @('--pid', [string]$UiProcessId)
                } else {
                    $auditArgs += @('--exe', $exeToRun)
                }
                if (-not [string]::IsNullOrWhiteSpace($UiSections)) {
                    $auditArgs += @('--sections', $UiSections)
                }

                $prevErrorPref = $ErrorActionPreference
                $ErrorActionPreference = 'Continue'
                $uiOut = & dotnet @auditArgs 2>&1
                $uiExit = $LASTEXITCODE
                $ErrorActionPreference = $prevErrorPref

                $uiReportPath = Join-Path $uiOutDir 'ui-audit-report.json'
                if (Test-Path -LiteralPath $uiReportPath) {
                    $uiReport = [IO.File]::ReadAllText($uiReportPath, [Text.UTF8Encoding]::new($false)) | ConvertFrom-Json
                    $navFailures = 0
                    foreach ($sec in $uiReport.sections) {
                        if (-not $sec.navigated) {
                            $navFailures++
                            Add-Finding -Stage 'LiveUi' -Severity 'Error' -Rule 'UI003' -Location "$($sec.section)" -Message "Failed to navigate to section '$($sec.section)' during live UI audit."
                        }
                        foreach ($err in $sec.axeErrors) {
                            $sev = if ($Strict) { 'Error' } else { 'Warning' }
                            $errLabel = if ([string]::IsNullOrWhiteSpace($err.name)) { "aid=$($err.automationId)" } elseif ($err.name.Length -gt 60) { $err.name.Substring(0, 60) + "..." } else { $err.name }
                            Add-Finding -Stage 'LiveUi' -Severity $sev -Rule $err.ruleId -Location "$($sec.section) / $($err.controlType) '$errLabel'" -Message $err.description
                        }
                        foreach ($issue in $sec.uiaIssues) {
                            Add-Finding -Stage 'LiveUi' -Severity 'Warning' -Rule $issue.ruleId -Location "$($sec.section) / $($issue.controlType)" -Message $issue.message
                        }
                    }
                    $axeTotal = [int]$uiReport.totalAxeErrors
                    $uiaTotal = [int]$uiReport.totalUiaIssues
                    $secCount = @($uiReport.sections).Count
                    if ($navFailures -gt 0) {
                        Add-StageResult -Name 'Live UI & Axe.Windows' -Status 'Failed' -Summary "$navFailures of $secCount section(s) failed navigation ($axeTotal Axe, $uiaTotal UIA)"
                    } elseif ($uiExit -ne 0 -and $axeTotal -eq 0) {
                        Add-Finding -Stage 'LiveUi' -Severity 'Error' -Rule 'UI002' -Location 'AdminConsoleFor1C.UiAudit' -Message ("Live UI audit runner failed: " + (($uiOut | Select-Object -Last 6) -join ' | '))
                        Add-StageResult -Name 'Live UI & Axe.Windows' -Status 'Failed' -Summary "Harness error (exit=$uiExit)"
                    } elseif ($axeTotal -gt 0 -or $uiaTotal -gt 0) {
                        $status = if ($Strict) { 'Failed' } else { 'Warning' }
                        Add-StageResult -Name 'Live UI & Axe.Windows' -Status $status -Summary "$secCount section(s) scanned, $axeTotal Axe.Windows finding(s), $uiaTotal UIA layout/name note(s)"
                    } else {
                        Add-StageResult -Name 'Live UI & Axe.Windows' -Status 'Passed' -Summary "$secCount section(s) scanned, 0 Axe.Windows errors, screenshots saved"
                    }
                } else {
                    Add-Finding -Stage 'LiveUi' -Severity 'Error' -Rule 'UI002' -Location 'AdminConsoleFor1C.UiAudit' -Message ("No ui-audit-report.json produced (exit=$uiExit): " + (($uiOut | Select-Object -Last 6) -join ' | '))
                    Add-StageResult -Name 'Live UI & Axe.Windows' -Status 'Failed' -Summary "No report generated (exit=$uiExit)"
                }
            }
        }
    } else {
        $winappCmd = Get-Command 'winapp' -ErrorAction SilentlyContinue
        $hint = if ($winappCmd) { 'Pass -IncludeLiveUi for Axe.Windows + screenshots (winapp CLI also available)' } else { 'Pass -IncludeLiveUi on Windows desktop for Axe.Windows + screenshots' }
        Add-StageResult -Name 'Live UI & Axe.Windows' -Status 'Skipped' -Summary $hint
    }

    # =========================================================================
    # Write JSON & Markdown reports
    # =========================================================================
    $errorFindings = @($findings | Where-Object { $_.Severity -eq 'Error' })
    $warningFindings = @($findings | Where-Object { $_.Severity -eq 'Warning' })
    $infoFindings = @($findings | Where-Object { $_.Severity -eq 'Info' })
    $failedStages = @($stages | Where-Object { $_.Status -eq 'Failed' })

    $reportObj = [ordered]@{
        generatedAtUtc = (Get-Date).ToUniversalTime().ToString('o')
        configuration  = $Configuration
        strict         = [bool]$Strict
        passed         = ($failedStages.Count -eq 0)
        counts         = [ordered]@{
            errors   = $errorFindings.Count
            warnings = $warningFindings.Count
            info     = $infoFindings.Count
        }
        stages         = $stages
        findings       = $findings
    }

    $jsonPath = Join-Path $OutputDirectory 'audit-report.json'
    $mdPath = Join-Path $OutputDirectory 'audit-report.md'
    $utf8NoBom = [Text.UTF8Encoding]::new($false)
    [IO.File]::WriteAllText($jsonPath, ($reportObj | ConvertTo-Json -Depth 6), $utf8NoBom)

    $md = [System.Text.StringBuilder]::new()
    [void]$md.AppendLine('# Quality Audit Report - AdminConsoleFor1C')
    [void]$md.AppendLine()
    [void]$md.AppendLine("- Generated (UTC): $($reportObj.generatedAtUtc)")
    [void]$md.AppendLine("- Configuration: ``$Configuration`` (Strict: ``$($Strict.IsPresent)``)")
    [void]$md.AppendLine("- Result: **$($(if ($reportObj.passed) { 'PASSED' } else { 'FAILED' }))** (Errors: $($errorFindings.Count), Warnings: $($warningFindings.Count), Info: $($infoFindings.Count))")
    [void]$md.AppendLine()
    [void]$md.AppendLine('## Stages')
    [void]$md.AppendLine()
    [void]$md.AppendLine('| Stage | Status | Summary |')
    [void]$md.AppendLine('| --- | --- | --- |')
    foreach ($s in $stages) {
        [void]$md.AppendLine("| $($s.Name) | $($s.Status) | $($s.Summary.Replace('|', '\|')) |")
    }

    if ($errorFindings.Count -gt 0 -or $warningFindings.Count -gt 0) {
        [void]$md.AppendLine()
        [void]$md.AppendLine('## Summary by Rule')
        [void]$md.AppendLine()
        [void]$md.AppendLine('| Severity | Rule | Count | Sample |')
        [void]$md.AppendLine('| --- | --- | ---: | --- |')
        $grouped = @($findings | Where-Object { $_.Severity -ne 'Info' } | Group-Object Severity, Rule | Sort-Object Count -Descending)
        foreach ($g in $grouped) {
            $first = $g.Group[0]
            $sampleMsg = "$($first.Location): $($first.Message)".Replace('|', '\|')
            if ($sampleMsg.Length -gt 140) { $sampleMsg = $sampleMsg.Substring(0, 137) + '...' }
            [void]$md.AppendLine("| $($first.Severity) | ``$($first.Rule)`` | $($g.Count) | $sampleMsg |")
        }
    }

    [IO.File]::WriteAllText($mdPath, $md.ToString(), $utf8NoBom)

    Write-Output ''
    Write-Output "Audit report written to: $mdPath"
    if (-not $reportObj.passed) {
        Write-Output "QUALITY AUDIT FAILED ($($failedStages.Count) failed stage(s), $($errorFindings.Count) error(s))."
        exit 1
    }
    Write-Output "QUALITY AUDIT PASSED (0 blocking errors, $($warningFindings.Count) warning(s))."
}
finally {
    Pop-Location
}
