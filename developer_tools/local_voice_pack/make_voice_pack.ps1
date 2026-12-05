param([switch]$NoPublish)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$here = $PSScriptRoot
$repo = Resolve-Path (Join-Path $here '..\..')
$out = Join-Path $here 'out'
$upstream = Join-Path $out 'upstream'
$venv = Join-Path $out 'venv'
$py = Join-Path $venv 'Scripts\python.exe'
$pack = Join-Path $out 'pack'
$sharedPack = Join-Path $here '..\local_ai_pack\out\pack'
$pinFile = Join-Path $repo 'src\FreeVideoStudio.Core\LocalAi\Voice\LocalVoicePackFiles.cs'
$aiPinFile = Join-Path $repo 'src\FreeVideoStudio.Core\LocalAi\LocalAiPackFiles.cs'
$tag = 'localvoice-v1'
$repoSlug = 'alonreich/Free_Video_Studio'
$hf = 'https://huggingface.co/onnx-community/Kokoro-82M-v1.0-ONNX/resolve/main'
$misaki = 'https://raw.githubusercontent.com/hexgrad/misaki/main/misaki/data'
$sources = [ordered]@{
    'kokoro_v1_fp16.onnx'    = "$hf/onnx/model_fp16.onnx"
    'voice_female.bin'       = "$hf/voices/af_heart.bin"
    'voice_male.bin'         = "$hf/voices/am_fenrir.bin"
    'lexicon_us_gold.json'   = "$misaki/us_gold.json"
    'lexicon_us_silver.json' = "$misaki/us_silver.json"
}
$runtime = @('onnxruntime.dll', 'DirectML.dll')
$files = @($runtime) + @($sources.Keys)

function Step([string]$text) { Write-Host ''; Write-Host "== $text" -ForegroundColor Cyan }

New-Item -ItemType Directory -Force -Path $out, $upstream, $pack | Out-Null

Step '1/5 Kokoro-82M v1.0 (Apache-2.0), two voices and the misaki word lists (Apache-2.0)'
foreach ($name in $sources.Keys) {
    $target = Join-Path $upstream $name
    $sourceNote = $target + '.source'
    $sameSource = (Test-Path $sourceNote) -and ((Get-Content -LiteralPath $sourceNote -Raw).Trim() -eq $sources[$name])
    if (-not (Test-Path $target) -or -not $sameSource) {
        Write-Host "Downloading $name"
        Invoke-WebRequest -Uri $sources[$name] -OutFile ($target + '.part') -UseBasicParsing
        Move-Item -LiteralPath ($target + '.part') -Destination $target -Force
        Set-Content -LiteralPath $sourceNote -Value $sources[$name] -NoNewline
    }
    if ($name -ne 'kokoro_v1_fp16.onnx') { Copy-Item -LiteralPath $target -Destination (Join-Path $pack $name) -Force }
}

Step '2/5 Make the model run on DirectML (same maths, checked on the processor)'
if (-not (Test-Path $py)) { & python -m venv $venv; if ($LASTEXITCODE -ne 0) { throw 'python -m venv failed.' } }
& $py -I -m pip install -q onnx onnxruntime numpy
if ($LASTEXITCODE -ne 0) { throw 'pip install failed.' }
& $py -I (Join-Path $here 'patch_kokoro_dml.py') --model (Join-Path $upstream 'kokoro_v1_fp16.onnx') --out (Join-Path $pack 'kokoro_v1_fp16.onnx') --voice (Join-Path $upstream 'voice_female.bin')
if ($LASTEXITCODE -ne 0) { throw 'The DirectML patch failed its check; nothing was changed in the pack.' }

Step '3/5 Shared Microsoft runtime DLLs (the same pinned files as the PC tracking pack)'
$aiPins = Get-Content -Raw $aiPinFile
foreach ($name in $runtime) {
    $source = Join-Path $sharedPack $name
    if (-not (Test-Path $source)) { throw "Run developer_tools\local_ai_pack\Make_Local_AI_Pack.cmd -NoPublish first: $source is missing." }
    $hash = (Get-FileHash $source -Algorithm SHA256).Hash
    if ($aiPins -notmatch [regex]::Escape($hash)) { throw "$name in $sharedPack does not match the PC tracking pack pin." }
    Copy-Item -LiteralPath $source -Destination (Join-Path $pack $name) -Force
}

function Write-Pins([bool]$released) {
    $rows = foreach ($name in $files) {
        $item = Get-Item (Join-Path $pack $name)
        $hash = (Get-FileHash $item.FullName -Algorithm SHA256).Hash
        $url = if ($runtime -contains $name) { 'LocalAiPackManifest.ReleaseBaseUrl' } else { 'LocalVoicePackManifest.ReleaseBaseUrl' }
        "        new(`"$name`", $url + `"$name`", $($item.Length), `"$hash`"),"
    }
    $flag = if ($released) { 'true' } else { 'false' }
    $text = @(
        'namespace FreeVideoStudio.Core.LocalAi.Voice;', '',
        'internal static class LocalVoicePackFiles', '{',
        "    public const bool Released = $flag;", '',
        '    public static readonly LocalAiPackFile[] All =', '    [') + $rows + @('    ];', '}')
    [IO.File]::WriteAllText($pinFile, ($text -join "`r`n") + "`r`n", (New-Object Text.UTF8Encoding($false)))
}

Step '4/5 Pins'
Write-Pins $false
$total = ($files | ForEach-Object { (Get-Item (Join-Path $pack $_)).Length } | Measure-Object -Sum).Sum
Write-Host ("Pack: {0} files, {1:N1} MB. Pins written to {2} (Released = false)." -f $files.Count, ($total / 1MB), $pinFile)
Write-Host "Development: set FVS_LOCAL_VOICE_PACK_DIR=$pack (dev.cmd) or FVS_TEST_VOICE_DIR=$pack (real-model tests)."

if ($NoPublish) { Write-Host 'Not published (-NoPublish).'; exit 0 }

Step "5/5 Publish to the GitHub pre-release $tag"
$voiceOnly = @($sources.Keys)
Write-Host "This uploads $($voiceOnly.Count) files to https://github.com/$repoSlug/releases/tag/$tag as a PRE-RELEASE (the runtime DLLs stay on localai-v1)."
$answer = Read-Host 'Publish now? [Y/N]'
if ($answer.Trim() -notmatch '^(y|yes)$') { Write-Host 'Not published.'; exit 2 }

$previousPreference = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
& gh release view $tag --repo $repoSlug *> $null
$releaseExists = $LASTEXITCODE -eq 0
$ErrorActionPreference = $previousPreference
if (-not $releaseExists) {
    & gh release create $tag --repo $repoSlug --title 'Local voice pack v1' --notes 'Optional AI Voice pack (Kokoro-82M, Apache-2.0). Not an app release.' --prerelease
    if ($LASTEXITCODE -ne 0) { throw 'gh release create failed.' }
}
& gh release upload $tag --repo $repoSlug --clobber @($voiceOnly | ForEach-Object { Join-Path $pack $_ })
if ($LASTEXITCODE -ne 0) { throw 'gh release upload failed.' }

$bad = @()
foreach ($name in $voiceOnly) {
    $tmp = Join-Path $out ('check-' + $name)
    try {
        Invoke-WebRequest -Uri "https://github.com/$repoSlug/releases/download/$tag/$name" -OutFile $tmp -UseBasicParsing
        if ((Get-FileHash $tmp -Algorithm SHA256).Hash -ne (Get-FileHash (Join-Path $pack $name) -Algorithm SHA256).Hash) { $bad += $name }
    } catch { $bad += "$name ($($_.Exception.Message))" }
    finally { if (Test-Path $tmp) { Remove-Item -LiteralPath $tmp -Force } }
}
if ($bad.Count -gt 0) { Write-Host "NOT switched on. Bad downloads: $($bad -join ', ')" -ForegroundColor Red; exit 1 }
Write-Pins $true
Write-Host 'Published and verified. LocalVoicePackFiles.cs now says Released = true. Run tests\run-av-tests.cmd, then commit it.' -ForegroundColor Green
