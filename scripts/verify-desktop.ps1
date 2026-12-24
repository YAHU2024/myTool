#Requires -Version 5.1
[CmdletBinding()]
param(
    [switch]$Full,
    [switch]$NoRestore
)

$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT' -or -not [Environment]::UserInteractive) {
    throw 'Requires an interactive Windows desktop with WebView2.'
}

function Invoke-DesktopDotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($args[0]) failed ($LASTEXITCODE)." }
}

$previousMath = $env:QUICKTRANSLATE_TEST_MATH
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $env:QUICKTRANSLATE_TEST_MATH = '1'
    $demo = 'scripts/FormulaDemo/FormulaDemo.csproj'
    $tests = 'QuickTranslate.Tests/QuickTranslate.Tests.csproj'
    $options = @('-c', 'Release', '-p:BaseOutputPath=.build-output/desktop/', '-v:minimal')
    if ($NoRestore) { $options += '--no-restore' }
    Invoke-DesktopDotnet build $demo @options
    if (-not $Full) {
        $options += @('--filter', 'FullyQualifiedName~Markdown|FullyQualifiedName~MathFormulaRendererTests|FullyQualifiedName~FloatingWindowFollowUpTests|FullyQualifiedName~LogViewerWindowTests|FullyQualifiedName~LoggingAndMetricsTests')
    }
    Invoke-DesktopDotnet test $tests @options
    $exe = Get-Item 'scripts/FormulaDemo/.build-output/desktop/Release/*/FormulaDemo.exe'
    if (@($exe).Count -ne 1) { throw 'Expected a single demo target.' }
    # This is an interactive WPF window. Bound only the child launched by this run.
    $start = [Diagnostics.ProcessStartInfo]::new($exe.FullName, '--verify')
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $process = [Diagnostics.Process]::Start($start)
    try {
        $output = $process.StandardOutput.ReadToEndAsync()
        $errors = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(60000)) {
            $process.Kill()
            throw 'Desktop verification timed out.'
        }
        if ($process.ExitCode -ne 0) {
            throw "Desktop verification failed ($($process.ExitCode)). $($errors.GetAwaiter().GetResult())"
        }
        Write-Output $output.GetAwaiter().GetResult()
        foreach ($name in 'integrity', 'selection', 'wide-0', 'wide-1', 'wide-2', 'large', 'nested', 'code-end', 'thought') {
            $snapshot = Join-Path $exe.DirectoryName "preview-$name.png"
            if (!(Test-Path -LiteralPath $snapshot) -or (Get-Item -LiteralPath $snapshot).LastWriteTimeUtc -lt $process.StartTime.ToUniversalTime()) {
                throw "Missing desktop snapshot for $name."
            }
        }
    }
    finally {
        $process.Dispose()
    }
}
finally {
    $env:QUICKTRANSLATE_TEST_MATH = $previousMath
    Pop-Location
}
