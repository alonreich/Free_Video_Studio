param([switch]$SkipKnownDefects)
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'TestHarness.ps1')
$root = Split-Path -Parent $PSScriptRoot
$testFiles = @(
    [pscustomobject]@{ File = 'tests/FreeVideoStudio.Core.Tests/QaPersistenceChaosTests.cs'; Project = 'tests/FreeVideoStudio.Core.Tests/FreeVideoStudio.Core.Tests.csproj'; Class = 'FreeVideoStudio.Core.Tests.QaPersistenceChaosTests'; Suite = 'Core' },
    [pscustomobject]@{ File = 'tests/FreeVideoStudio.App.Tests/QaEditorStateTests.cs'; Project = 'tests/FreeVideoStudio.App.Tests/FreeVideoStudio.App.Tests.csproj'; Class = 'FreeVideoStudio.App.Tests.QaEditorStateTests'; Suite = 'App' }
)
$suiteDir = Get-TestSuiteRoot $root 'Qa'
$saved = @{}
foreach ($name in @('FVS_QA_RUN_KNOWN_DEFECTS', 'FVS_QA_ARTIFACTS', 'FVS_TEST_SUITE_READY_Core', 'FVS_TEST_SUITE_READY_App')) {
    $saved[$name] = [Environment]::GetEnvironmentVariable($name)
}
$lease = $null
$exit = 0
try {
    Set-Location $root
    $lease = Enter-TestRun $root
    $null = New-Item -ItemType Directory -Force -Path $suiteDir
    $env:FVS_QA_RUN_KNOWN_DEFECTS = $(if ($SkipKnownDefects) { '0' } else { '1' })
    $env:FVS_TEST_SUITE_READY_Core = '1'
    $env:FVS_TEST_SUITE_READY_App = '1'
    foreach ($entry in $testFiles) {
        $stem = [IO.Path]::GetFileNameWithoutExtension($entry.File)
        $artifacts = Join-Path $suiteDir $stem
        $log = Join-Path $suiteDir "$stem.log"
        Remove-TestOutput $root $artifacts
        $null = New-Item -ItemType Directory -Force -Path (Join-Path $artifacts 'work')
        $null = New-Item -ItemType Directory -Force -Path (Join-Path $root "logs\$($entry.Suite)_Results\work")
        $env:FVS_QA_ARTIFACTS = Join-Path $artifacts 'work'
        $trx = Join-Path $artifacts "$stem.trx"
        $dargs = @('test', (Join-Path $root $entry.Project), '-c', 'Release', '--nologo', '-v', 'q',
            '--filter', "FullyQualifiedName~$($entry.Class)", '--logger', "trx;LogFileName=$stem.trx",
            '--logger', 'console;verbosity=normal', '--results-directory', $artifacts)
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
        if ($fail -gt 0 -or $rows.Count -eq 0) { $exit = 1 }
    }
} catch {
    "QA TESTS: FAIL - $($_.Exception.Message)" | Write-Output
    $exit = 1
} finally {
    foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
    if ($lease) { $lease.Dispose() }
}
exit $exit
