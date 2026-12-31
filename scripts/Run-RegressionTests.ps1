# Standalone regression test build & run script (Roslyn C# 7.3 via Visual Studio + vswhere).
# Usage:
#   powershell -ExecutionPolicy Bypass -File .\scripts\Run-RegressionTests.ps1
#   powershell -ExecutionPolicy Bypass -File .\scripts\Run-RegressionTests.ps1 -Suite Ingest
#   powershell -ExecutionPolicy Bypass -File .\scripts\Run-RegressionTests.ps1 -Suite Transcoder -KeepArtifacts
[CmdletBinding()]
param(
    [ValidateSet('All', 'Ingest', 'Transcoder')]
    [string]$Suite = 'All',
    [switch]$KeepArtifacts
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot

# 1) Locate Roslyn csc.exe through vswhere (never use legacy Framework\v4.0.30319 csc.exe)
$vswhere = @(
    (Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'),
    (Join-Path $env:ProgramFiles 'Microsoft Visual Studio\Installer\vswhere.exe')
) | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1
if (-not $vswhere -or -not (Test-Path -LiteralPath $vswhere)) {
    throw 'vswhere.exe not found. Install Visual Studio with the MSBuild workload.'
}
$csc = @(& $vswhere -latest -products * -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\Roslyn\csc.exe') |
    Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1
if (-not $csc -or -not (Test-Path -LiteralPath $csc)) {
    throw 'Roslyn csc.exe not found via vswhere. Install Visual Studio 2019/2022/2026 or later with .NET desktop build tools.'
}
$cscVersion = (& $csc -version).Trim()
Write-Output "Roslyn csc: $csc (version $cscVersion)"

# 2) Locate .NET Framework 4.8 reference assemblies
$refRoot = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8'
if (-not (Test-Path -LiteralPath $refRoot)) {
    throw ".NET Framework 4.8 reference assemblies not found at $refRoot. Install .NET Framework 4.8 Developer Pack / Targeting Pack."
}
$refNames = @(
    'System.dll', 'System.Data.dll', 'System.Drawing.dll', 'System.Runtime.Serialization.dll',
    'System.Windows.Forms.dll', 'System.Xml.dll', 'Microsoft.CSharp.dll', 'System.Core.dll',
    'System.Xml.Linq.dll', 'System.Xaml.dll', 'WindowsBase.dll', 'PresentationCore.dll', 'PresentationFramework.dll'
)
$refArgs = @()
foreach ($name in $refNames) {
    $p = Join-Path $refRoot $name
    if (-not (Test-Path -LiteralPath $p)) { throw "Missing reference assembly: $p" }
    $refArgs += "/r:$p"
}

# 3) Prepare isolated temp build directory
$workRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('PuddingRegressionBuild_' + [System.Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $workRoot -Force | Out-Null

function Invoke-ExternalWithTimeout {
    param(
        [string]$FilePath,
        [string[]]$Arguments,
        [string]$WorkingDirectory,
        [hashtable]$EnvironmentVariables,
        [int]$TimeoutSeconds
    )
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $FilePath
    $psi.Arguments = ($Arguments | ForEach-Object {
        $s = [string]$_
        if ($s -match '[\s"]') { '"' + ($s -replace '"', '\"') + '"' } else { $s }
    }) -join ' '
    $psi.WorkingDirectory = $WorkingDirectory
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    foreach ($k in $EnvironmentVariables.Keys) { $psi.EnvironmentVariables[$k] = [string]$EnvironmentVariables[$k] }
    $p = New-Object System.Diagnostics.Process
    $p.StartInfo = $psi
    [void]$p.Start()
    $outTask = $p.StandardOutput.ReadToEndAsync()
    $errTask = $p.StandardError.ReadToEndAsync()
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $exited = $p.WaitForExit($TimeoutSeconds * 1000)
    if (-not $exited) {
        try { $p.Kill() } catch {}
        [void]$p.WaitForExit(5000)
    }
    [void][System.Threading.Tasks.Task]::WaitAll(@($outTask, $errTask), 5000)
    $code = if ($exited) { $p.ExitCode } else { -999 }
    $result = [PSCustomObject]@{
        Exited = $exited
        ExitCode = $code
        StdOut = $outTask.Result
        StdErr = $errTask.Result
        ElapsedSeconds = [Math]::Round($sw.Elapsed.TotalSeconds, 2)
    }
    $p.Dispose()
    return $result
}

function Build-AndRunSuite {
    param(
        [string]$Label,
        [string]$CoreDir,
        [string]$TestFile,
        [string]$MainClass,
        [string]$ExeName,
        [string]$ManifestPath,
        [int]$TimeoutSeconds,
        [hashtable]$ExtraEnv,
        [scriptblock]$PassCheck
    )
    $suiteDir = Join-Path $workRoot $Label
    New-Item -ItemType Directory -Path $suiteDir -Force | Out-Null
    $outExe = Join-Path $suiteDir $ExeName
    $coreFiles = @(Get-ChildItem -LiteralPath $CoreDir -Filter '*.cs' -File | Sort-Object Name | ForEach-Object { $_.FullName })

    $cscArgs = @(
        '/nologo', '/nostdlib+', "/r:$(Join-Path $refRoot 'mscorlib.dll')",
        '/target:exe', '/platform:x64', '/langversion:7.3', '/optimize+', '/warn:4',
        "/main:$MainClass", "/out:$outExe"
    )
    if ($ManifestPath -and (Test-Path -LiteralPath $ManifestPath)) {
        $cscArgs += "/win32manifest:$ManifestPath"
    }
    $cscArgs += $coreFiles + @($TestFile) + $refArgs

    Write-Output "[$Label] Compiling Core + Tests with /langversion:7.3 ..."
    # Pass csc args directly so quoted paths with spaces are preserved by PowerShell native invocation
    $compileLog = Join-Path $suiteDir 'csc.log'
    & $csc @cscArgs 2>&1 | Tee-Object -FilePath $compileLog | Out-Null
    $compileExit = $LASTEXITCODE
    $compileText = Get-Content -LiteralPath $compileLog -Raw -ErrorAction SilentlyContinue
    if ($null -eq $compileText) { $compileText = '' }
    $warnings = @($compileText -split "`r?`n" | Where-Object { $_ -match ': warning [A-Z]+\d+' })
    if ($compileExit -ne 0 -or $warnings.Count -gt 0) {
        $compileText | Write-Output
        throw "[$Label] Roslyn compilation failed or produced warnings (exit=$compileExit, warnings=$($warnings.Count))"
    }
    Write-Output "[$Label] Compile OK (exit=0, warnings=0)"

    $envMap = @{ }
    foreach ($k in $ExtraEnv.Keys) { $envMap[$k] = [string]$ExtraEnv[$k].Replace('{WORK}', $suiteDir) }
    $run = Invoke-ExternalWithTimeout -FilePath $outExe -Arguments @() -WorkingDirectory $suiteDir -EnvironmentVariables $envMap -TimeoutSeconds $TimeoutSeconds
    $run.StdOut | Out-File -LiteralPath (Join-Path $suiteDir 'stdout.log') -Encoding utf8
    $run.StdErr | Out-File -LiteralPath (Join-Path $suiteDir 'stderr.log') -Encoding utf8

    Write-Output "[$Label] Ran in $($run.ElapsedSeconds)s: exit=$($run.ExitCode), timedOut=$(-not $run.Exited)"
    $tailLines = @(($run.StdOut -split "`r?`n") | Where-Object { $_.Trim().Length -gt 0 } | Select-Object -Last 3)
    foreach ($line in $tailLines) { Write-Output "  | $line" }
    if ($run.StdErr.Trim().Length -gt 0) { Write-Output "  [stderr] $($run.StdErr.Trim())" }

    if (-not $run.Exited -or $run.ExitCode -ne 0) {
        throw "[$Label] Test process failed (exit=$($run.ExitCode), timedOut=$(-not $run.Exited))"
    }
    if (-not (& $PassCheck $run.StdOut)) {
        throw "[$Label] Pass marker/group count verification failed."
    }
    Write-Output "[$Label] PASS"
}

# Snapshot real thumbnail cache to remove only newly created test thumbnails afterwards
$realThumb = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Pudding\ThumbCache'
$preThumbs = @{}
if (Test-Path -LiteralPath $realThumb) {
    Get-ChildItem -LiteralPath $realThumb -Filter '*.jpg' -File -ErrorAction SilentlyContinue |
        ForEach-Object { $preThumbs[$_.FullName] = $true }
}

try {
    if ($Suite -eq 'All' -or $Suite -eq 'Ingest') {
        Build-AndRunSuite -Label 'Ingest' `
            -CoreDir (Join-Path $repoRoot 'ingest\Core') `
            -TestFile (Join-Path $repoRoot 'ingest\Tests\PuddingRegressionTests.cs') `
            -MainClass 'PuddingIngest.Tests.PuddingRegressionTests' `
            -ExeName 'PuddingRegressionTests.exe' `
            -ManifestPath (Join-Path $repoRoot 'ingest\app.manifest') `
            -TimeoutSeconds 180 `
            -ExtraEnv @{ PUDDING_SETTINGS_APPDATA = '{WORK}\cfg' } `
            -PassCheck {
                param([string]$out)
                $banners = ([regex]::Matches($out, '(?m)^\[\d+\] ')).Count
                $ok = $out.Contains('[ALL PASS]') -and $banners -eq 126 -and $out.Contains('[1] ') -and $out.Contains('[128] ')
                if (-not $ok) { Write-Output "  [check] allPass=$($out.Contains('[ALL PASS]')) numberedBanners=$banners (expected 126)" }
                return $ok
            }
    }
    if ($Suite -eq 'All' -or $Suite -eq 'Transcoder') {
        $transCore = Join-Path $repoRoot 'transcoder\Core'
        $transTest = Join-Path $repoRoot 'transcoder\Tests\TranscoderRegressionTests.cs'
        if ($Suite -eq 'All' -and (-not (Test-Path -LiteralPath $transCore) -or -not (Test-Path -LiteralPath $transTest))) {
            Write-Output '[Transcoder] Skipped (transcoder/ source directory not present in this checkout).'
        }
        else {
            Build-AndRunSuite -Label 'Transcoder' `
                -CoreDir $transCore `
                -TestFile $transTest `
                -MainClass 'NrawTranscoder.Tests.TranscoderRegressionTests' `
                -ExeName 'TranscoderRegressionTests.exe' `
                -ManifestPath '' `
                -TimeoutSeconds 120 `
                -ExtraEnv @{ NX_SETTINGS_APPDATA = '{WORK}\nx_cfg' } `
                -PassCheck {
                    param([string]$out)
                    $tBanners = ([regex]::Matches($out, '(?m)^\[T[1-5]\] ')).Count
                    $ok = $out.Contains('[ALL PASS]') -and $tBanners -eq 5
                    if (-not $ok) { Write-Output "  [check] allPass=$($out.Contains('[ALL PASS]')) tBanners=$tBanners (expected 5)" }
                    return $ok
                }
        }
    }
    Write-Output '[ALL SUITES PASSED] Regression test build and execution completed with exit code 0.'
}
finally {
    $removedNew = 0
    if (Test-Path -LiteralPath $realThumb) {
        Get-ChildItem -LiteralPath $realThumb -Filter '*.jpg' -File -ErrorAction SilentlyContinue | ForEach-Object {
            if (-not $preThumbs.ContainsKey($_.FullName)) {
                Remove-Item -LiteralPath $_.FullName -Force -ErrorAction SilentlyContinue
                $removedNew++
            }
        }
    }
    Write-Output "ThumbCache cleanup: removed $removedNew newly created test thumbnail(s)."
    if (-not $KeepArtifacts) {
        $ErrorActionPreference = 'Stop'
        $target = $workRoot
        if (-not [string]::IsNullOrWhiteSpace($target)) {
            $target = [System.IO.Path]::GetFullPath($target)
            $tempRootFull = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath())
            if ($target.StartsWith($tempRootFull, [StringComparison]::OrdinalIgnoreCase) -and $target -ne $tempRootFull) {
                if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Recurse -Force -ErrorAction SilentlyContinue }
            }
        }
    } else {
        Write-Output "Kept test artifacts at: $workRoot"
    }
}
