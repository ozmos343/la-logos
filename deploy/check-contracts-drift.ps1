# contracts drift gate (deck docs/module-feed.md,
# external modules ruling): the vendored compile-only
# subset in module/CasuDeck.Contracts.Reference must
# match the deck contracts source it was copied from.
# fails when the deck contract version moves past the
# vendored one or any member la.logos uses changed
# signature -- re-vendor from deck source, then bump.
param(
  [string]$ContractsUrl = 'https://raw.githubusercontent.com/casuconsulto/casu-deck/main/wpf/CasuDeck.Contracts/Contracts.cs',
  [string]$VendoredPath = 'module/CasuDeck.Contracts.Reference/Contracts.cs'
)
$ErrorActionPreference = 'Stop'
$deck = (Invoke-WebRequest $ContractsUrl `
  -UseBasicParsing).Content
$vendored = Get-Content $VendoredPath -Raw

function ContractCurrent([string]$text) {
  if ($text -match 'class ContractVersion[\s\S]*?const int Current = (\d+)') {
    return [int]$Matches[1]
  }
  throw 'ContractVersion.Current not found'
}
$deckCurrent = ContractCurrent $deck
$vendoredCurrent = ContractCurrent $vendored
if ($deckCurrent -ne $vendoredCurrent) {
  throw "contracts drift: deck contract $deckCurrent, vendored subset $vendoredCurrent -- re-vendor module/CasuDeck.Contracts.Reference from deck source"
}

# every member signature la.logos compiles against, as
# normalized text that must appear in BOTH sources.
$members = @(
  'class ModuleCommandDescriptor',
  'class ModuleSettingsRowDescriptor',
  'class ModuleWindowDescriptor',
  'class ModuleDependencyDescriptor',
  'class ModuleDependencyState',
  'interface IModuleWindowHandle',
  'class ModuleIniWrite',
  'interface IModuleHostContext',
  'interface ICasuModule',
  'ModuleDependencyState GetDependencyState(',
  'GetDependencyStates()',
  'bool KeybindCaptureSuspended',
  'void SetHoldEscArmed(string slug, bool armed)',
  'void SetHoldEnterArmed(string slug, bool armed)',
  'string? GetIniValue(string section, string key)',
  'Task SetIniValuesAsync(',
  'IReadOnlyDictionary<string, string>',
  'GetIniSection(string section)',
  'IModuleWindowHandle RegisterWindow(object window,',
  'void SetStatusChip(string id, string? label,',
  'void ShowToast(string title, string body,',
  'void ShowInfo(string message)',
  'void ShowError(string message)',
  'void Log(string message)',
  'void LogError(string message, Exception? error)',
  'string ModuleDir { get; }',
  'string InstallDir { get; }',
  'IReadOnlyList<ModuleDependencyDescriptor>',
  'void OnKeybindCaptureSuspendChanged(',
  'void Initialize(IModuleHostContext host)',
  'string? CaptureSnapshot()',
  'void RestoreSnapshot(string? snapshotJson)',
  'void Activate()',
  'void OnConfigChanged()',
  'string? ExecuteCommand(string action)',
  'void Drain()',
  'public string Executable { get; set; }',
  'public string HealthUrl { get; set; }',
  'public int MaxRestarts { get; set; } = 5;',
  'public int RestartWindowSeconds { get; set; }',
  'public int BackoffMs { get; set; } = 500;',
  'public int StopTimeoutMs { get; set; } = 3000;'
)
function Normalize([string]$text) {
  return ($text -replace '\s+', ' ')
}
$deckN = Normalize $deck
$vendoredN = Normalize $vendored
foreach ($m in $members) {
  $mn = Normalize $m
  if (-not $vendoredN.Contains($mn)) {
    throw "drift gate list stale: '$m' not in vendored subset"
  }
  if (-not $deckN.Contains($mn)) {
    throw "contracts drift: '$m' not in deck contracts source -- signature changed, re-vendor"
  }
}
Write-Host "contracts drift gate: contract $deckCurrent, $($members.Count) members match deck source"
