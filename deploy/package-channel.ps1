# package the la.logos module channel artifact + manifest.
# shape per deck docs/module-feed.md (external modules):
# rolling release module-la.logos carries
# module-la.logos.json + casu-deck-module-la.logos.zip;
# component entry mirrors manifest-v2 (own version/build,
# artifact urls mirror-first, per-file hashes covering
# dll, private deps, brain sidecar, worker, module.json).
# also asserts the contract-16 agreement: module.json
# dependency == Logos.Core BrainDependency values, brain
# sha256 == the shipped brain file, and the compiled dll
# carries the same sha (utf16 constant).
param(
  [Parameter(Mandatory = $true)][string]$ModuleDir,
  [Parameter(Mandatory = $true)][string]$OutDir,
  [Parameter(Mandatory = $true)][int]$Build,
  [Parameter(Mandatory = $true)][string]$Sha,
  [int]$BaseSnapshot = 445
)
$ErrorActionPreference = 'Stop'

$manifestPath = Join-Path $ModuleDir 'module.json'
$manifest = Get-Content $manifestPath -Raw | ConvertFrom-Json
if ($manifest.id -ne 'la.logos') { throw "module.json id $($manifest.id)" }
if ($manifest.contract_version -ne 16) {
  throw "module.json contract_version $($manifest.contract_version), want 16"
}
if (Test-Path (Join-Path $ModuleDir 'CasuDeck.Contracts.dll')) {
  throw 'contracts reference shipped; it must stay compile-only'
}
$dep = $manifest.dependencies[0]
$expectedArgs = @('-model-dir', '{ini:logos.model_dir=}',
  '-python', '{ini:logos.python=python}', '-threads', '4',
  '-phoneme-model-dir', '{ini:logos.phoneme_model_dir=}',
  '-streaming-model-dir', '{ini:logos.streaming_model_dir=}')
if ($dep.id -ne 'brain' -or
    $dep.executable -ne 'logos-brain.exe' -or
    $dep.health_url -ne 'http://127.0.0.1:47841/status' -or
    $dep.required -ne $true -or
    $dep.restart -ne 'on-failure' -or
    $dep.max_restarts -ne 5 -or
    $dep.restart_window_seconds -ne 60 -or
    $dep.backoff_ms -ne 500 -or
    $dep.stop_timeout_ms -ne 3000 -or
    ($dep.args -join "`n") -ne ($expectedArgs -join "`n")) {
  throw 'module.json dependency disagrees with BrainDependency declaration'
}
# deck command ids must start with the module prefix
# ("logos."): host refuses the whole generation
# otherwise (build 13 shipped dictation.* ids, caps did
# nothing on device). scan declared ids in source and
# the compiled core dll strings.
$repoRoot = Split-Path $PSScriptRoot -Parent
$idSources = @(
  (Join-Path $repoRoot 'module/la.logos/LogosModule.cs'),
  (Join-Path $repoRoot 'shell/Logos.Core/HoldEdges.cs'))
foreach ($src in $idSources) {
  foreach ($m in [regex]::Matches(
      (Get-Content $src -Raw),
      'Id\s*=\s*"([^"]+\.[^"]+)"|const string (?:Slug|ToggleId|CancelId|StatusId) = "([^"]+)"')) {
    $id = @($m.Groups[1].Value, $m.Groups[2].Value) | Where-Object { $_ } |
      Select-Object -First 1
    if (-not $id.StartsWith('logos.')) {
      throw "command id '$id' in $src must start with module 'logos.'"
    }
  }
}
$coreDll = Join-Path $ModuleDir 'Logos.Core.dll'
$coreLatin = [Text.Encoding]::Latin1.GetString(
  [IO.File]::ReadAllBytes($coreDll))
foreach ($id in @('logos.hold', 'logos.toggle',
    'logos.cancel', 'logos.status')) {
  $idUtf16 = [Text.Encoding]::Latin1.GetString(
    [Text.Encoding]::Unicode.GetBytes($id))
  if (-not $coreLatin.Contains($id) -and
      -not $coreLatin.Contains($idUtf16)) {
    throw "compiled core does not carry command id $id"
  }
}
$brainPath = Join-Path $ModuleDir 'logos-brain.exe'
$brainSha = (Get-FileHash $brainPath -Algorithm SHA256).Hash.ToLowerInvariant()
if ($dep.sha256 -ne $brainSha) {
  throw "dependency sha256 $($dep.sha256) != brain file $brainSha"
}
$dllPath = Join-Path $ModuleDir 'CasuDeck.LaLogos.dll'
$dllBytes = [IO.File]::ReadAllBytes($dllPath)
$dllLatin = [Text.Encoding]::Latin1.GetString($dllBytes)
$shaUtf16 = [Text.Encoding]::Latin1.GetString(
  [Text.Encoding]::Unicode.GetBytes($brainSha))
if (-not $dllLatin.Contains($brainSha) -and
    -not $dllLatin.Contains($shaUtf16)) {
  throw 'compiled module does not carry the brain sha256; code/manifest would disagree'
}
$dllSha = (Get-FileHash $dllPath -Algorithm SHA256).Hash.ToLowerInvariant()
if ($manifest.sha256 -ne $dllSha) {
  throw "module.json sha256 $($manifest.sha256) != dll $dllSha"
}
# one computed version stamp everywhere: module.json
# version == dll informational version == channel
# component version. host refused build 12 for bare
# 0.2.0 in module.json vs full stamp in the dll.
$version = $manifest.version
if ($version -notmatch "\+build\.$Build\.$Sha$") {
  throw "module.json version $version is not the full stamp for build $Build sha $Sha"
}
$versionUtf16 = [Text.Encoding]::Latin1.GetString(
  [Text.Encoding]::Unicode.GetBytes($version))
if (-not $dllLatin.Contains($version) -and
    -not $dllLatin.Contains($versionUtf16)) {
  throw "compiled module does not carry version stamp $version; module.json/dll would disagree"
}
if ($manifest.build -ne $Build) {
  throw "module.json build $($manifest.build) != channel build $Build"
}

New-Item -ItemType Directory -Force $OutDir | Out-Null
$zipName = 'casu-deck-module-la.logos.zip'
$zipPath = Join-Path $OutDir $zipName
if (Test-Path $zipPath) { Remove-Item $zipPath }
Compress-Archive -Path (Join-Path $ModuleDir '*') `
  -DestinationPath $zipPath

$files = Get-ChildItem $ModuleDir -Recurse -File |
  Sort-Object FullName | ForEach-Object {
    $rel = $_.FullName.Substring(
      (Resolve-Path $ModuleDir).Path.Length + 1) `
      -replace '\\', '/'
    [ordered]@{
      path = "modules/la.logos/$rel"
      artifact_path = $rel
      sha256 = (Get-FileHash $_.FullName `
        -Algorithm SHA256).Hash.ToLowerInvariant()
      size = $_.Length
    }
  }
$channel = [ordered]@{
  channel_version = 1
  module_id = 'la.logos'
  base_snapshot = $BaseSnapshot
  sha = $Sha
  published_at = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
  component = [ordered]@{
    id = 'module:la.logos'
    kind = 'module'
    version = $version
    build = $Build
    history_url = 'https://github.com/casuconsulto/la-logos/commits/main/module/la.logos'
    history_paths = @('module/la.logos',
      'shell/Logos.Core', 'cmd/logos-brain', 'asr')
    artifact_name = $zipName
    artifact_urls = @(
      "https://up.casuconsulto.click/deck/casu-deck-module-la.logos-$Build.zip",
      "https://github.com/casuconsulto/la-logos/releases/download/module-la.logos/$zipName")
    artifact_sha256 = (Get-FileHash $zipPath `
      -Algorithm SHA256).Hash.ToLowerInvariant()
    artifact_size = (Get-Item $zipPath).Length
    files = @($files)
  }
}
$channelPath = Join-Path $OutDir 'module-la.logos.json'
$channel | ConvertTo-Json -Depth 6 |
  Set-Content $channelPath -Encoding utf8
Write-Host "channel: la.logos $version, $($files.Count) files, artifact $($channel.component.artifact_size) bytes"
$files | ForEach-Object {
  Write-Host ("  {0} {1:N0} bytes {2}" -f `
    $_.artifact_path, $_.size, $_.sha256.Substring(0, 12))
}
