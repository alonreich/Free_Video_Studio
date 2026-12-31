param([ValidateSet('full', 'quick', 'all')][string]$Mode = 'full')
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'TestHarness.ps1')
$root = Split-Path -Parent $PSScriptRoot
if (-not ('FreeVideoStudio.Core.Infrastructure.BoundedLogFile' -as [type])) {
    Add-Type -Path (Join-Path $root 'src/FreeVideoStudio.Core/Infrastructure/BoundedLogFile.cs')
}
$gateDir = Get-TestSuiteRoot $root 'Gate'
$started = Get-Date
$lease = $null
$localAiReady = $false
$oldNative = $env:FVS_TEST_NATIVE_MPV
$oldManaged = $env:FVS_TEST_OUTPUT_MANAGED

function Enter-Suite([string]$name) {
    Reset-TestOutputs $root @($name)
    $suiteDir = Get-TestSuiteRoot $root $name
    $null = New-Item -ItemType Directory -Force -Path $suiteDir
    return $suiteDir
}
function Invoke-Suite([string]$name, [string]$project, [string]$filter, [string[]]$required = @()) {
    $suiteDir = Enter-Suite $name
    $runLog = Join-Path $suiteDir 'console.log'
    $trx = Join-Path $suiteDir "$name.trx"
    $dargs = @('test', (Join-Path $root $project), '-c', 'Release', '--nologo', '-v', 'q',
        '--logger', "trx;LogFileName=$name.trx", '--results-directory', $suiteDir)
    if ($filter) { $dargs += @('--filter', $filter) }
    $dargs += @(Get-ProgressArguments)
    Show-TestProgress "SUITE $name"
    $ErrorActionPreference = 'Continue'
    & dotnet @dargs 2>&1 | ForEach-Object {
        [FreeVideoStudio.Core.Infrastructure.BoundedLogFile]::Append($runLog, $_.ToString() + [Environment]::NewLine)
        Show-TestProgress $_.ToString()
    }
    $code = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    Read-TestResults $trx $name $code $required
}
function Invoke-Check([string]$name, [string]$exe, [string[]]$arguments) {
    $runLog = Join-Path (Enter-Suite $name) 'console.log'
    Show-TestProgress "CHECK $name"
    $ErrorActionPreference = 'Continue'
    & $exe @arguments 2>&1 | ForEach-Object { [FreeVideoStudio.Core.Infrastructure.BoundedLogFile]::Append($runLog, $_.ToString() + [Environment]::NewLine) }
    $code = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    [pscustomobject]@{ Suite = $name; Name = $name; Outcome = $(if ($code -eq 0) { 'Passed' } else { 'Failed' });
        Message = $(if ($code -eq 0) { '' } else { "Exited $code; see logs\${name}_Results\console.log" }); Where = '' }
}
try {
    Set-Location $root
    $lease = Enter-TestRun $root
    $env:FVS_TEST_OUTPUT_MANAGED = '1'
    $null = Enter-Suite 'Gate'
    $env:FVS_TEST_NATIVE_MPV = '1'
    $all = @(Invoke-Check 'Harness' 'powershell' @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', 'tests/TestHarness.Tests.ps1'))
    $required = if ($Mode -eq 'quick') { @('S01','S02','S03','S04','S05','S06','S07','S08') } else { @(1..45 | ForEach-Object { 'S{0:D2}' -f $_ }) }
    $filter = if ($Mode -eq 'quick') { 'Tier=Quick' } else { '' }
    $all += Invoke-Suite 'AV' 'tests/FreeVideoStudio.AvRegression.Tests/FreeVideoStudio.AvRegression.Tests.csproj' $filter $required
    if ($Mode -ne 'quick') {
        $devPack = Join-Path $root 'developer_tools\local_ai_pack\out\pack'
        $devOrt = Join-Path $root 'developer_tools\local_ai_pack\out\ort'
        if (-not $env:FVS_TEST_LOCALAI_DIR -and (Test-Path (Join-Path $devPack 'sam2_small_encoder.onnx'))) { $env:FVS_TEST_LOCALAI_DIR = $devPack }
        if (-not $env:FVS_TEST_ORT_DIR -and (Test-Path (Join-Path $devOrt 'tiny.onnx'))) { $env:FVS_TEST_ORT_DIR = $devOrt }
        $localAiReady = [bool]$env:FVS_TEST_ORT_DIR -and [bool]$env:FVS_TEST_LOCALAI_DIR
        $devVoice = Join-Path $root 'developer_tools\local_voice_pack\out\pack'
        if (-not $env:FVS_TEST_VOICE_DIR -and (Test-Path (Join-Path $devVoice 'kokoro_v1_fp16.onnx'))) { $env:FVS_TEST_VOICE_DIR = $devVoice }
        $voiceReady = [bool]$env:FVS_TEST_VOICE_DIR
        $coreFilters = @()
        if (-not $localAiReady) { $coreFilters += 'Category!=LocalAiRuntime' }
        if (-not $voiceReady) { $coreFilters += 'Category!=LocalVoiceRuntime' }
        $coreFilter = $coreFilters -join '&'
        $all += Invoke-Suite 'Core' 'tests/FreeVideoStudio.Core.Tests/FreeVideoStudio.Core.Tests.csproj' $coreFilter
        $benchReady = $env:FVS_BENCH_COMMENTARY -eq '1'
        $appFilter = if ($benchReady) { '' } else { 'Category!=CommentaryBenchmark' }
        $all += Invoke-Suite 'App' 'tests/FreeVideoStudio.App.Tests/FreeVideoStudio.App.Tests.csproj' $appFilter
        $all += Invoke-Suite 'Verifier' 'tests/FvsVerify.Tests/FvsVerify.Tests.csproj' ''
        $all += Invoke-Check 'Sentinels' 'dotnet' @('run', '--project', 'build/FvsVerify/FvsVerify.csproj', '-c', 'Release', '--no-build')
        $all += Invoke-Check 'DevSandbox' 'powershell' @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', 'tests/DevHarness.Tests/DevSandbox.Tests.ps1')
    }
    if ($Mode -eq 'all') {
        $all += Invoke-Check 'DesktopPreview' 'dotnet' @('run', '--project', 'tests/DesktopPreviewSmoke/DesktopPreviewSmoke.csproj', '-c', 'Release')
        $all += Invoke-Check 'VideoBrowserDesktop' 'dotnet' @('run', '--project', 'tests/DesktopPreviewSmoke/DesktopPreviewSmoke.csproj', '-c', 'Release', '--no-build', '--', '--video-browser')
        $all += Invoke-Check 'MergerDesktop' 'dotnet' @('run', '--project', 'tests/DesktopPreviewSmoke/DesktopPreviewSmoke.csproj', '-c', 'Release', '--no-build', '--', '--merger')
        $all += Invoke-Check 'SpeedEditorDesktop' 'dotnet' @('run', '--project', 'tests/DesktopPreviewSmoke/DesktopPreviewSmoke.csproj', '-c', 'Release', '--no-build', '--', '--speed-editor')
        $all += Invoke-Check 'MergerMusicDesktop' 'dotnet' @('run', '--project', 'tests/DesktopPreviewSmoke/DesktopPreviewSmoke.csproj', '-c', 'Release', '--no-build', '--', '--merger-music')
        $all += Invoke-Check 'AiCaptionsDesktop' 'dotnet' @('run', '--project', 'tests/DesktopPreviewSmoke/DesktopPreviewSmoke.csproj', '-c', 'Release', '--no-build', '--', '--ai-captions')
        $all += Invoke-Check 'MergerSilentDesktop''dotnet' @('run', '--project', 'tests/DesktopPreviewSmoke/DesktopPreviewSmoke.csproj', '-c', 'Release', '--no-build', '--', '--merger', '--silent-middle')
        $all += Invoke-Check 'Media' 'dotnet' @('run', '--project', 'tests/MediaPipelineChecks/MediaPipelineChecks.csproj', '-c', 'Release', '--', '--keep-artifacts')
        $all += Invoke-Check 'DecoderSoak' 'dotnet' @('run', '--project', 'tests/MediaPipelineChecks/MediaPipelineChecks.csproj', '-c', 'Release', '--no-build', '--', '--libav-soak', '--keep-artifacts')
    }
    $failed = @($all | Where-Object Outcome -ne 'Passed')
    $passed = @($all | Where-Object Outcome -eq 'Passed').Count
    $skipped = @($all | Where-Object Outcome -eq 'NotExecuted').Count
    $elapsed = (Get-Date) - $started
    $verdict = if ($failed.Count -eq 0 -and $passed -gt 0) { 'PASS' } else { 'FAIL' }
    $summary = @("AV GATE ($Mode): $verdict - $passed passed; $($failed.Count) unsuccessful (including $skipped skipped) in $([int]$elapsed.TotalMinutes)m$($elapsed.Seconds)s")
    foreach ($group in ($all | Group-Object Suite)) {
        $ok = @($group.Group | Where-Object Outcome -eq 'Passed').Count
        $summary += "  $($group.Name): $ok passed / $($group.Count) results"
    }
    if ($Mode -ne 'quick' -and -not $localAiReady) {
        $summary += "  LOCALAITEST_01: Local AI real-model tests NOT RUN (run developer_tools\local_ai_pack\Make_Local_AI_Pack.cmd once, or set FVS_TEST_ORT_DIR and FVS_TEST_LOCALAI_DIR)"
    }
    if ($Mode -ne 'quick' -and -not $voiceReady) {
        $summary += "  LOCALAITEST_01: AI Voice real-model test NOT RUN (run developer_tools\local_voice_pack\Make_Local_Voice_Pack.cmd -NoPublish once, or set FVS_TEST_VOICE_DIR)"
    }
    if ($Mode -ne 'quick' -and -not $benchReady) {
        $summary += "  AICOMMBENCH_01: AI Commentary benchmark NOT RUN (opt-in: set FVS_BENCH_COMMENTARY=1, FVS_BENCH_FORTNITE and FVS_BENCH_EVERYDAY; 10 SYS-AICOMMREUSE)"
    }
    $lines = @()
    foreach ($failure in $failed) {
        $lines += "FAIL [$($failure.Suite)] $($failure.Name)"
        $lines += "     $($failure.Message)"
        if ($failure.Where) { $lines += "     at $($failure.Where)" }
    }
    $summary + "  Run: $($started.ToString('yyyy-MM-dd HH:mm:ss')); each suite's output: logs\<Suite>_Results\" + $lines |
        Set-Content -Encoding UTF8 (Join-Path $gateDir 'LAST_RESULT.txt')
    $summary | Write-Output
    $lines | Select-Object -First 36 | Write-Output
    if ($failed.Count -gt 12) { "More failures: logs\Gate_Results\LAST_RESULT.txt" | Write-Output }
    $result = if ($verdict -eq 'PASS') { 0 } else { 1 }
} catch {
    "AV GATE: FAIL - $($_.Exception.Message)" | Write-Output
    $result = 1
} finally {
    $env:FVS_TEST_NATIVE_MPV = $oldNative
    $env:FVS_TEST_OUTPUT_MANAGED = $oldManaged
    if ($lease) { $lease.Dispose() }
}
exit $result
