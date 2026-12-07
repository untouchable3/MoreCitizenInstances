param(
    [Parameter(Mandatory=$true)][string]$GameDirectory,
    [string]$ModPath = '',
    [string]$HarmonyDirectory
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $ModPath) { $ModPath = Join-Path $root 'dist\MoreCitizenInstances\MoreCitizenInstances.dll' }
$managed = Join-Path $GameDirectory 'Cities_Data\Managed'
if (!$HarmonyDirectory) {
    $steamapps = Split-Path -Parent (Split-Path -Parent $GameDirectory)
    $HarmonyDirectory = Join-Path $steamapps 'workshop\content\255710\2040656402'
}
[void][Reflection.Assembly]::LoadFrom((Join-Path $HarmonyDirectory 'CitiesHarmony.Harmony.dll'))
foreach ($name in 'UnityEngine','ColossalManaged','ICities','Assembly-CSharp','ICSharpCode.SharpZipLib') {
    [void][Reflection.Assembly]::LoadFrom((Join-Path $managed "$name.dll"))
}
$mod = [Reflection.Assembly]::LoadFrom((Resolve-Path $ModPath).Path)
$flags = [Reflection.BindingFlags]'Public,NonPublic,Instance,Static'
$catalogType = $mod.GetType('MoreCitizenInstances.CompatibilitySnapshot',$true)
$diagnostics = $mod.GetType('MoreCitizenInstances.Diagnostics',$true)
$settings = $mod.GetType('MoreCitizenInstances.SettingsPage',$true)
function Check($condition, [string]$failure) { if (-not $condition) { throw $failure } }

$catalog = $catalogType.GetField('Catalog',$flags).GetValue($null)
$snapshot = [Activator]::CreateInstance($catalogType,$true)
$first = $catalog[0]
$name = $first.GetType().GetField('Name',$flags).GetValue($first)
$reviewed = $first.GetType().GetField('ReviewedBuild',$flags).GetValue($first)
$names = @($catalog | ForEach-Object { $_.GetType().GetField('Name',$flags).GetValue($_) })
Check ($names.Count -eq ($names | Sort-Object -Unique).Count -and
    $names -contains 'NodeControllerRenewal') 'Expected distinct entries including Node Controller Renewal'
$add = $catalogType.GetMethod('Add',$flags)
foreach ($state in @($null,$false,$true,$false,$null)) {
    [void]$add.Invoke($snapshot, @($name, '11.0', $reviewed, $state))
}
$other = [guid]::NewGuid()
[void]$add.Invoke($snapshot, @($name.ToLowerInvariant(),'11.0',$other,$false))
$list = $catalogType.GetMethod('Builds',$flags).Invoke($snapshot,@($name))
Check ($list.Count -eq 2) 'Different builds must remain distinct'
$stateProp = $list[0].GetType().GetProperty('State',$flags)
Check ($stateProp.GetValue($list[0],$null) -eq '已启用' -and $stateProp.GetValue($list[1],$null) -eq '已停用') 'Misreported enabled state'
[void]$add.Invoke($snapshot, @('AnotherMod','1.2',[guid]::NewGuid(),$null))
$others = $catalogType.GetMethod('OtherAssemblies',$flags).Invoke($snapshot,$null)
Check ($others.Count -eq 1 -and $others[0].GetType().GetField('Name',$flags).GetValue($others[0]) -eq 'AnotherMod' -and
    $others[0].GetType().GetField('Version',$flags).GetValue($others[0]) -eq '1.2' -and $stateProp.GetValue($others[0],$null) -eq '已加载') 'Unreviewed assembly table cells'
$report = $catalogType.GetMethod('Report',$flags).Invoke($snapshot,$null)
foreach ($phrase in @($reviewed.ToString(),$other.ToString(),'与离线扫描版本一致','此构建未经扫描','未检测到','TM:PE')) {
    Check ($report.Contains($phrase)) "Missing compatibility report item $phrase"
}
Check ($settings.GetMethod('Add',$flags).GetParameters().Length -eq 3) 'Missing settings page entry'
Check ($settings.GetMethod('CompatibilityPage',$flags) -and $settings.GetMethod('DiagnosticsPage',$flags)) 'Missing settings tab'
Add-Type -Path (Join-Path $GameDirectory 'Mono\lib\mono\2.0\Mono.Cecil.dll')
$moduleIL = ([Mono.Cecil.AssemblyFactory]::GetAssembly($ModPath)).MainModule
$settingsIL = $moduleIL.Types | Where-Object Name -eq SettingsPage
$table = $settingsIL.Methods | Where-Object Name -eq TableRow
$cells = @($table.Body.Instructions | Where-Object { $_.Operand.Name -eq 'Cell' })
Check ($cells.Count -eq 4) 'Expected four aligned cells per compatibility table row'
$page = $settingsIL.Methods | Where-Object Name -eq CompatibilityPage
Check (($page.Body.Instructions.Operand.Name -contains 'TableRow') -and ($page.Body.Instructions.Operand.Name -notcontains 'Note') -and
    ($page.Body.Instructions.Operand.Name -notcontains 'AddButton') -and !$settings.GetMethod('SelectRow',$flags)) 'Compatibility entries must use the table without expandable notes'
Write-Output 'PASS: compatibility catalog, known/unknown builds, duplicates, disabled/unregistered states and both compiled settings pages'

$feature = $settings.GetMethod('AdapterFeature',$flags)
$hooks = $mod.GetType('MoreCitizenInstances.OverflowHooks',$true)
foreach ($case in @(@('WatchIt','WatchItActive','实例计数'),@('LoadingScreenModRevisited','LoadRecoveryActive','行人清理'))) {
    $active = $hooks.GetField($case[1],$flags)
    $previous = $active.GetValue($null)
    try {
        $active.SetValue($null,$false)
        Check ($feature.Invoke($null,@($case[0],$list[0],1)) -eq '未启用') 'Inactive adapter shown as active'
        $active.SetValue($null,$true)
        Check ($feature.Invoke($null,@($case[0],$list[0],1)) -eq $case[2]) 'Missing active adapter function'
        Check ($feature.Invoke($null,@($case[0],$list[0],2)) -eq '待确认') 'Ambiguous build shown as active'
        Check ($feature.Invoke($null,@($case[0],$list[1],1)) -eq '未启用') 'Disabled plugin shown as active'
    } finally { $active.SetValue($null,$previous) }
}
Check ($feature.Invoke($null,@('TrafficManager',$list[0],1)) -eq '未启用') 'Inactive TM:PE integration shown as active'
Check ($feature.Invoke($null,@('GameAnarchy',$list[0],1)) -eq '—') 'Build review mistaken for an active adapter'
Check ($feature.Invoke($null,@('MovableBridge',$list[0],1)) -eq '未启用') 'Unbound bridge adapter shown as active'
Check ($feature.Invoke($null,@('NodeControllerRenewal',$list[0],1)) -eq '未启用') 'Unbound node gap adapter shown as active'
Write-Output 'PASS: compact compatibility rows reflect active, inactive, disabled and ambiguous adapter states'

$language = $mod.GetType('MoreCitizenInstances.ModLanguage',$true)
$languageIL = $moduleIL.Types | Where-Object Name -eq ModLanguage
$buildUi = $settingsIL.Methods | Where-Object Name -eq Build
$changeLanguage = $settingsIL.Methods | Where-Object Name -eq OnLanguageChanged
$readLanguage = $languageIL.Methods | Where-Object Name -eq Load
$writeLanguage = $languageIL.Methods | Where-Object Name -eq Select
Check (($buildUi.Body.Instructions.Operand.Name -contains 'AddDropdown') -and
    ($changeLanguage.Body.Instructions.Operand.Name -contains 'UpdateTabTitles') -and
    ($changeLanguage.Body.Instructions.Operand.Name -contains 'RefreshLanguage') -and
    ($readLanguage.Body.Instructions.Operand.Name -contains 'get_value') -and
    ($writeLanguage.Body.Instructions.Operand.Name -contains 'set_value')) 'Language settings must rebuild the page and use the game preference'
$chosenLanguage = $language.GetField('selected',$flags)
$normalizeLanguage = $language.GetMethod('Normalize',$flags)
$previous = $chosenLanguage.GetValue($null)
try {
    Check ($normalizeLanguage.Invoke($null,@([int]1)) -eq 1 -and $normalizeLanguage.Invoke($null,@([int]17)) -eq 0) 'Invalid saved language fallback'
    $chosenLanguage.SetValue($null,[int]1)
    Check ($stateProp.GetValue($list[0],$null) -eq 'Enabled' -and
        $feature.Invoke($null,@('TrafficManager',$list[0],1)) -eq 'Inactive') 'English labels did not reach actual settings readouts'
    $chosenLanguage.SetValue($null,[int]0)
    Check ($stateProp.GetValue($list[0],$null) -eq '已启用' -and
        $feature.Invoke($null,@('TrafficManager',$list[0],1)) -eq '未启用') 'Chinese labels not restored'
} finally { $chosenLanguage.SetValue($null,$previous) }
Write-Output 'PASS: the language dropdown uses the saved game preference, refreshes the UI, and both languages reach the settings readouts.'

$record = $diagnostics.GetMethod('Record',$flags)
Check ([string]::IsNullOrEmpty($diagnostics.GetProperty('Status',$flags).GetValue($null,$null))) 'Idle diagnostics should have no export prompt'
Check ([string]::IsNullOrEmpty($diagnostics.GetProperty('LastProbe',$flags).GetValue($null,$null))) 'Idle diagnostics should have no tool prompt'
for ($i=0; $i -lt 230; $i++) { [void]$record.Invoke($null,@("event.$i!")) }
$probe = $diagnostics.GetMethod('RecordProbe',$flags)
[void]$probe.Invoke($null,@('高位网格检查'))
$events = $diagnostics.GetMethod('EventSnapshot',$flags).Invoke($null,$null)
Check ($events.Split(@("`r`n"),[StringSplitOptions]::None).Count -eq 200) 'Event limit mismatch'
Check (-not $events.Contains('event.30!') -and $events.Contains('event.31!') -and $events.Contains('高位网格检查')) 'Event retention order'
Check ($diagnostics.GetProperty('LastProbe',$flags).GetValue($null,$null) -eq '高位网格检查') 'Probe readback'
Write-Output 'PASS: bounded event journal, probe feedback and Unicode round trip'

Add-Type -AssemblyName System.IO.Compression.FileSystem
$testRoot = Join-Path (Join-Path $root 'artifacts/build') ('mci-diagnostics-test-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($testRoot)
$write = $diagnostics.GetMethod('WriteBundle',$flags)
function Read-Entry($zip,$item) {
    $reader = [IO.StreamReader]::new($zip.GetEntry($item).Open(),[Text.Encoding]::UTF8)
    try { $reader.ReadToEnd() } finally { $reader.Dispose() }
}
function Check-LogsWithoutSave($writeArguments) {
    $archive = [IO.Compression.ZipFile]::OpenRead($write.Invoke($null,$writeArguments))
    try {
        Check ($archive.Entries.Count -eq 4 -and $null -eq $archive.GetEntry('save/latest.crp')) 'Partial or unexpected save attachment'
        Check ($writeArguments[6].Contains('本次未附上存档') -and (Read-Entry $archive 'summary.txt').Contains($writeArguments[6])) 'Missing attachment outcome'
        Check ((Read-Entry $archive 'game-log-tail.txt').EndsWith('中文-tail')) 'Logs lost when the save could not be attached'
    } finally { $archive.Dispose() }
}
$originalCodePage = [ICSharpCode.SharpZipLib.Zip.ZipConstants]::DefaultCodePage
try {
    # Desktop .NET usually provides CP437. Force the same missing-encoding path
    # as the game's Mono runtime, using the game's own ZIP library.
    [ICSharpCode.SharpZipLib.Zip.ZipConstants]::DefaultCodePage = 65534
    $legacyFailed = $false
    try { [void][ICSharpCode.SharpZipLib.Zip.ZipConstants]::ConvertToArray('summary.txt') }
    catch [System.NotSupportedException] { $legacyFailed = $true }
    catch [System.ArgumentException] { $legacyFailed = $true }
    Check $legacyFailed 'The legacy ZIP encoding must be unavailable during this test'
    $log = Join-Path $testRoot 'large.log'
    [IO.File]::WriteAllText($log,('old-marker' + ('A' * 530000) + '中文-tail'),[Text.Encoding]::UTF8)
    [object[]]$arguments = New-Object object[] 7
    [Array]::Copy([string[]]@($testRoot,'测试摘要',$report,$events,$log),$arguments,5)
    $zipPath = $write.Invoke($null,$arguments)
    $second = $write.Invoke($null,$arguments)
    Check ($second -ne $zipPath) 'Exports collided'
    $zip = [IO.Compression.ZipFile]::OpenRead($zipPath)
    try {
        Check ($zip.Entries.Count -eq 4) 'Wrong archive manifest'
        Check ((Read-Entry $zip 'summary.txt') -eq '测试摘要') 'Summary round trip'
        Check ((Read-Entry $zip 'compatibility.txt') -eq $report) 'Compatibility report round trip'
        Check ((Read-Entry $zip 'mci-events.txt') -eq $events) 'Event log round trip'
        $tail = Read-Entry $zip 'game-log-tail.txt'
        Check ($tail.EndsWith('中文-tail') -and -not $tail.Contains('old-marker') -and $tail.Length -le 524320) 'Log tail bound or ordering'
    } finally { $zip.Dispose() }
    $attachmentType = $mod.GetType('MoreCitizenInstances.LatestSaveAttachment',$true)
    $selectSave = $attachmentType.GetMethod('Select',$flags)
    $older = Join-Path $testRoot 'older.crp'
    $latest = Join-Path $testRoot '城市快照.crp'
    $later = Join-Path $testRoot 'next.crp'
    $outside = Join-Path (Split-Path -Parent $testRoot) 'RunDualPoolSelfTest.exe'
    [IO.File]::WriteAllText($older,'older')
    $bytes = New-Object byte[] 137013
    ([Random]::new(618)).NextBytes($bytes)
    [IO.File]::WriteAllBytes($latest,$bytes)
    [IO.File]::SetLastWriteTimeUtc($older,[DateTime]::UtcNow.AddDays(-1))
    $selected = $selectSave.Invoke($null,@($testRoot.psobject.BaseObject,[string[]]@($latest,$older,$log,$outside)))
    $preview = $attachmentType.GetProperty('Preview',$flags).GetValue($selected,$null)
    Check ($preview.Contains('城市快照.crp') -and $preview.Contains('MiB') -and $preview.Contains([IO.File]::GetLastWriteTime($latest).ToString('yyyy-MM-dd HH:mm:ss'))) 'Preview name, size or saved time missing'
    $arguments[5] = $selected.psobject.BaseObject
    [IO.File]::WriteAllText($later,'newer save created after preview')
    [IO.File]::SetLastWriteTimeUtc($later,[DateTime]::UtcNow.AddMinutes(1))
    $zip = [IO.Compression.ZipFile]::OpenRead($write.Invoke($null,$arguments))
    try {
        Check ($zip.Entries.Count -eq 5 -and $arguments[6].Contains($preview)) 'Missing selected save or metadata'
        $inputStream = $zip.GetEntry('save/latest.crp').Open()
        try { Check ((Get-FileHash -InputStream $inputStream).Hash -eq (Get-FileHash $latest).Hash) 'Attached bytes differ from previewed save' }
        finally { $inputStream.Dispose() }
        Check ((Read-Entry $zip 'summary.txt').Contains($preview)) 'Archive lacks original filename and time'
    } finally { $zip.Dispose() }
    $writer = [IO.File]::Open($latest,'Open','Write','ReadWrite')
    try { Check-LogsWithoutSave $arguments } finally { $writer.Dispose() }
    [IO.File]::SetLastWriteTimeUtc($latest,[DateTime]::UtcNow.AddHours(-2))
    Check-LogsWithoutSave $arguments
    [IO.File]::Delete($latest)
    Check-LogsWithoutSave $arguments
    $arguments[5] = $selectSave.Invoke($null,@($testRoot.psobject.BaseObject,[string[]]@($outside,$log,$latest)))
    Check-LogsWithoutSave $arguments
    $arguments[5] = $selectSave.Invoke($null,@([IO.Path]::Combine($testRoot,'Saves'),[string[]]@($later)))
    Check-LogsWithoutSave $arguments
    $arguments[5] = $null
    Check ([ICSharpCode.SharpZipLib.Zip.ZipConstants]::DefaultCodePage -eq 65534) 'MCI changed the ZIP encoding shared with other mods'
    Write-Output 'PASS: diagnostics with and without a save when the game ZIP library cannot resolve its legacy code page'
    Write-Output 'PASS: save opt-in, preview metadata, pinned binary attachment, locked/modified/deleted/missing save fallback with intact diagnostic logs'
    $arguments[4] = [IO.Path]::Combine($testRoot,'absent.log')
    $zip = [IO.Compression.ZipFile]::OpenRead($write.Invoke($null,$arguments))
    try { Check ((Read-Entry $zip 'game-log-tail.txt').Contains('无法读取游戏日志')) 'Missing log should yield readable diagnostic' }
    finally { $zip.Dispose() }
    $arguments[0] = $log.psobject.BaseObject
    $failed = $false
    try { [void]$write.Invoke($null,$arguments) } catch { $failed = $true }
    Check $failed 'Invalid output directory accepted'
    Check (@(Get-ChildItem -LiteralPath $testRoot -Filter '*.partial').Count -eq 0) 'Left incomplete diagnostic archive'
    Write-Output 'PASS: ZIP independently unpacked, four entries verified, log bound, missing log, back-to-back exports and output failure'
} finally {
    [ICSharpCode.SharpZipLib.Zip.ZipConstants]::DefaultCodePage = $originalCodePage
    # Fixture directory is unique and contains only files produced by this run.
    foreach ($fixture in [IO.Directory]::GetFiles($testRoot)) { [IO.File]::Delete($fixture) }
    [IO.Directory]::Delete($testRoot)
}


