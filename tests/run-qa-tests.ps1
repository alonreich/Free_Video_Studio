param([switch]$SkipKnownDefects, [switch]$NoRestore, [switch]$EditingWorkflows, [string]$TestFile)
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'TestHarness.ps1')
$root = Split-Path -Parent $PSScriptRoot
$classes = [ordered]@{ Core = @('QaPersistenceChaosTests'); App = @('QaEditorStateTests') }
if ($EditingWorkflows) {
    $classes.Core += @('GranularEditSessionTests', 'CropEditSessionTests', 'MergerPreviewPlanTests',
        'MergerQualitySizeTests', 'MergerCanvasTextTests', 'MusicPlaylistTests', 'VoiceOverTimingTests', 'CaptionTimelineTests')
    $classes.App += @('MusicWizardResultPlanTests', 'AiQaAudit8Tests', 'SettingsTransactionTests')
}
$testFiles = foreach ($suite in $classes.Keys) {
    $project = "FreeVideoStudio.$suite.Tests"
    foreach ($class in $classes[$suite]) {
        [pscustomobject]@{ File = "tests/$project/$class.cs"; Project = "tests/$project/$project.csproj"; Class = "$project.$class"; Suite = $suite }
    }
}
if ($EditingWorkflows) {
    $av = 'FreeVideoStudio.AvRegression.Tests'
    $testFiles += @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot "$av/Scenarios") -Filter '*Tests.cs' -File | Sort-Object Name | ForEach-Object {
        [pscustomobject]@{ File = "tests/$av/Scenarios/$($_.Name)"; Project = "tests/$av/$av.csproj"; Class = "$av.$($_.BaseName)"; Suite = 'AV' }
    })
}
if ($TestFile) {
    $testFiles = @($testFiles | Where-Object { [IO.Path]::GetFileNameWithoutExtension($_.File) -eq $TestFile })
    if ($testFiles.Count -ne 1) { throw "Unknown QA test file in the selected workflows: $TestFile" }
}
$suiteDir = Get-TestSuiteRoot $root 'Qa'
$saved = @{}
foreach ($name in @('FVS_QA_RUN_KNOWN_DEFECTS', 'FVS_QA_ARTIFACTS', 'FVS_PROGRAMDATA_ROOT', 'FVS_DEV_LOG_DIR',
        'DOTNET_CLI_TELEMETRY_OPTOUT', 'DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE')) {
    $saved[$name] = [Environment]::GetEnvironmentVariable($name)
}
$lease = $null
$exit = 0
try {
    Set-Location $root
    $lease = Enter-TestRun $root
    $null = New-Item -ItemType Directory -Force -Path $suiteDir
    $env:FVS_QA_RUN_KNOWN_DEFECTS = $(if ($SkipKnownDefects) { '0' } else { '1' })
    if ($NoRestore) {
        $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
        $env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'
    }
    foreach ($entry in $testFiles) {
        $stem = [IO.Path]::GetFileNameWithoutExtension($entry.File)
        $artifacts = Join-Path $suiteDir $stem
        $log = Join-Path $suiteDir "$stem.log"
        Remove-TestOutput $root $artifacts
        $null = New-Item -ItemType Directory -Force -Path (Join-Path $artifacts 'work')
        $env:FVS_QA_ARTIFACTS = Join-Path $artifacts 'work'
        $env:FVS_PROGRAMDATA_ROOT = Join-Path $env:FVS_QA_ARTIFACTS 'state'
        $env:FVS_DEV_LOG_DIR = Join-Path $env:FVS_QA_ARTIFACTS 'diagnostics'
        $trx = Join-Path $artifacts "$stem.trx"
        $dargs = @('test', (Join-Path $root $entry.Project), '-c', 'Release', '--nologo', '-v', 'q',
            '--filter', "FullyQualifiedName~$($entry.Class)", '--logger', "trx;LogFileName=$stem.trx",
            '--logger', 'console;verbosity=normal', '--results-directory', $artifacts)
        if ($NoRestore) { $dargs += @('--no-restore', '-p:UsedAvaloniaProducts=', '-p:EnableSourceControlManagerQueries=false') }
        $ErrorActionPreference = 'Continue'
        $output = @(& dotnet @dargs 2>&1 | ForEach-Object { $_.ToString() })
        $code = $LASTEXITCODE
        $ErrorActionPreference = 'Stop'
        $rows = @()
        if (Test-Path -LiteralPath $trx -PathType Leaf) {
            $settings = [Xml.XmlReaderSettings]::new()
            $settings.DtdProcessing = [Xml.DtdProcessing]::Prohibit
            $reader = [Xml.XmlReader]::Create($trx, $settings)
            try { $xml = [Xml.XmlDocument]::new(); $xml.XmlResolver = $null; $xml.Load($reader) } finally { $reader.Dispose() }
            $rows = @($xml.SelectNodes('//*[local-name()="UnitTestResult"]'))
        }
        $pass = @($rows | Where-Object { $_.outcome -eq 'Passed' }).Count
        $fail = @($rows | Where-Object { $_.outcome -eq 'Failed' }).Count
        $notRun = @($rows | Where-Object { $_.outcome -notin @('Passed', 'Failed') }).Count
        $summary = @("QA TEST FILE: $($entry.File)", "RESULT: PASS=$pass FAIL=$fail NOT RUN=$notRun (dotnet exit $code; known defects run: $($env:FVS_QA_RUN_KNOWN_DEFECTS -eq '1'))")
        foreach ($row in $rows) {
            $outcome = switch ($row.outcome) { 'Passed' { 'PASS' } 'Failed' { 'FAIL' } default { 'NOT RUN' } }
            $summary += "  $outcome $($row.testName)"
            $message = $row.SelectSingleNode('*[local-name()="Output"]/*[local-name()="ErrorInfo"]/*[local-name()="Message"]')
            if ($message) { $summary += "       " + (([string]$message.InnerText) -replace '\s+', ' ').Trim() }
        }
        if ($rows.Count -eq 0) { $summary += '  NOT RUN: no test results were produced; see the dotnet output below.' }
        Set-Content -Encoding UTF8 -LiteralPath $log -Value ($summary + @('', '--- dotnet test output ---') + $output)
        $summary | Select-Object -First 2 | Write-Output
        "  log: logs\Qa_Results\$stem.log" | Write-Output
        if ($code -ne 0 -or $fail -gt 0 -or $rows.Count -eq 0) { $exit = 1 }
    }
} catch {
    "QA TESTS: FAIL - $($_.Exception.Message)" | Write-Output
    $exit = 1
} finally {
    foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
    if ($lease) { $lease.Dispose() }
}
exit $exit
