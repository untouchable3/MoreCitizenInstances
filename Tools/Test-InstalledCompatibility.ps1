param(
    [Parameter(Mandatory=$true)][string]$GameDirectory,
    [string]$HarmonyDirectory,
    [string]$ModPath,
    [string[]]$SearchRoot
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$steamapps = Split-Path -Parent (Split-Path -Parent $GameDirectory)
$workshop = Join-Path $steamapps 'workshop\content\255710'
if (-not $HarmonyDirectory) { $HarmonyDirectory = Join-Path $workshop '2040656402' }
if (-not $ModPath) { $ModPath = Join-Path $root 'dist\MoreCitizenInstances\MoreCitizenInstances.dll' }
if (-not $SearchRoot) { $SearchRoot = @($workshop, (Join-Path $env:LOCALAPPDATA 'Colossal Order\Cities_Skylines\Addons\Mods')) }
$mod = [Reflection.Assembly]::LoadFrom((Resolve-Path $ModPath).Path)
$flags = [Reflection.BindingFlags]'Public,NonPublic,Instance,Static'
$catalogType = $mod.GetType('MoreCitizenInstances.CompatibilitySnapshot',$true)
$catalog = $catalogType.GetField('Catalog',$flags).GetValue($null)
Add-Type -Path (Join-Path $GameDirectory 'Mono\lib\mono\2.0\Mono.Cecil.dll')
# Harmony targets declared in class and method attributes can be split across both levels.
# Runtime-created patch targets are outside this static inventory.
function Read-Targets($definition) {
    $declaring = @()
    $methods = @()
    foreach ($attribute in $definition.CustomAttributes) {
        if ($attribute.Constructor.DeclaringType.Name -ne 'HarmonyPatch') { continue }
        for ($i=0; $i -lt $attribute.Constructor.Parameters.Count; $i++) {
            $parameter = $attribute.Constructor.Parameters[$i].ParameterType.FullName
            $value = [string]$attribute.ConstructorParameters[$i]
            if ($parameter -eq 'System.Type') { $declaring += $value.Split(',')[0].Replace('/','+') }
            if ($parameter -eq 'System.String') { $methods += $value }
        }
    }
    return @{ Types = $declaring; Methods = $methods }
}
$overlaps = [Collections.Generic.List[string]]::new()
$targets = 'ResidentAI::UpdateLocation','ResidentAI::SimulationStep','CitizenManager::ReleaseCitizenImplementation',
    'CitizenManager::CreateCitizenInstance','CitizenManager::EndRenderingImpl','HumanAI::StartMoving',
    'PathManager+Data::Serialize','InstanceManager::GetPosition','WatchIt.Panels.LimitItem::GetAmountAndCapacity',
    'LoadingScreenMod.Safenets::RemoveCitizenInstances'
function Visit-Type($type, $assemblyName) {
    $parent = Read-Targets $type
    $hasTypeTarget = ($parent.Types.Count + $parent.Methods.Count) -gt 0
    foreach ($method in $type.Methods) {
        if (-not $hasTypeTarget -and $method.CustomAttributes.Count -eq 0) { continue }
        $local = Read-Targets $method
        $types = $local.Types
        if ($types.Count -eq 0) { $types = $parent.Types }
        $names = $local.Methods
        if ($names.Count -eq 0) { $names = $parent.Methods }
        foreach ($t in $types) { foreach ($n in $names) {
            $target = "${t}::$n"
            if ($target -in $targets) { $overlaps.Add("$assemblyName $($type.FullName) -> $target") }
        }}
    }
    foreach ($child in $type.NestedTypes) { Visit-Type $child $assemblyName }
}
$all = @($SearchRoot | Where-Object { Test-Path -LiteralPath $_ } | ForEach-Object {
    Get-ChildItem -LiteralPath $_ -Recurse -Filter '*.dll' -File
})
$reviewed = 0
$unknown = 0
$seen = @{}
$watch = $null
foreach ($entry in $catalog) {
    $name = $entry.GetType().GetField('Name',$flags).GetValue($entry)
    $known = $entry.GetType().GetField('ReviewedBuild',$flags).GetValue($entry)
    foreach ($path in @($all | Where-Object BaseName -eq $name)) {
        $assembly = [Mono.Cecil.AssemblyFactory]::GetAssembly($path.FullName)
        if ($seen.ContainsKey([string]$assembly.MainModule.Mvid)) { continue }
        $seen[[string]$assembly.MainModule.Mvid]=$true
        if ($assembly.Name.Name -ne $name) { continue }
        if ($assembly.MainModule.Mvid -eq $known) { $reviewed++ } else { $unknown++ }
        if ($name -eq 'TrafficManager') {
            $rules = $assembly.MainModule.Types | Where-Object FullName -eq 'TrafficManager.Patch._CitizenAI._HumanAI.CheckTrafficLightsPatch'
            $prefix = $rules.Methods | Where-Object Name -eq Prefix
            if (($prefix.Parameters.ParameterType.FullName -join ',') -ne 'System.Boolean&,System.UInt16,System.UInt16') {
                throw 'TM:PE pedestrian signal interception changed.'
            }
            foreach ($targetName in 'CreatePathPatch','ReleasePathPatch') {
                $typeName = "TrafficManager.Patch._PathManager.$targetName"
                if (-not ($assembly.MainModule.Types | Where-Object FullName -eq $typeName)) { throw "Missing $typeName" }
            }
            Write-Output 'PASS: installed TM:PE exposes the pedestrian signal and path create/release integration points'
        }
        if ($name -eq 'MovableBridge') {
            $rules = $assembly.MainModule.Types | Where-Object FullName -eq 'MovableBridge.CitizenGetPathTargetPositionPatch'
            $method = $rules.Methods | Where-Object Name -eq MustStopAtMovableBridge
            if (-not $method.IsStatic -or ($method.Parameters.ParameterType.FullName -join ',') -ne 'System.UInt16,System.UInt16,System.Byte,System.Byte' -or
                $method.ReturnType.ReturnType.FullName -ne 'System.Boolean') { throw 'Movable Bridge walking rule changed signature.' }
            Write-Output 'PASS: installed Movable Bridge crossing rule signature'
        }
        if ($name -eq 'NodeControllerRenewal') {
            $rules = $assembly.MainModule.Types | Where-Object FullName -eq 'NodeController.Patches.CitizenAIPatches'
            $method = $rules.Methods | Where-Object Name -eq GetGap
            if (-not $method.IsStatic -or ($method.Parameters.ParameterType.FullName -join ',') -ne 'PathUnit/Position' -or
                $method.ReturnType.ReturnType.FullName -ne 'System.Single') { throw 'Node Controller walking gap changed signature.' }
            $iterator = $rules.NestedTypes | Where-Object Name -like '<GetPathTargetPositionTranspilar>*'
            $instructions = ($iterator.Methods | Where-Object Name -eq 'MoveNext').Body.Instructions
            if (-not ($instructions | Where-Object { $_.OpCode.Name -eq 'ldc.r4' -and $_.Operand -eq 128 }) -or
                -not ($instructions | Where-Object { $_.OpCode.Name -eq 'ldstr' -and $_.Operand -eq 'GetGap' })) {
                throw 'Node Controller no longer replaces the native gap with GetGap.'
            }
            Write-Output 'PASS: installed Node Controller Renewal gap rule signature and the native 128-unit transpiler replacement.'
        }
        if ($name -eq 'LoadingScreenModRevisited') {
            $rules = $assembly.MainModule.Types | Where-Object FullName -eq 'LoadingScreenMod.Safenets'
            $method = $rules.Methods | Where-Object Name -eq RemoveCitizenInstances
            if (-not $method.IsStatic -or $method.Parameters.Count -ne 0 -or $method.ReturnType.ReturnType.FullName -ne 'System.Void') {
                throw 'LSM recovery hook changed signature.'
            }
            Write-Output 'PASS: installed LSM Revisited removal hook signature'
        }
        if ($name -eq 'WatchIt') {
            $watch = $path
            $type = @($assembly.MainModule.Types | Where-Object FullName -eq 'WatchIt.Panels.LimitItem')[0]
            $method = @($type.Methods | Where-Object Name -eq 'GetAmountAndCapacity')[0]
            $signature = @($method.Parameters | ForEach-Object { "$($_.Name) $($_.ParameterType.FullName)" }) -join ','
            if ($signature -ne 'name System.String,amount System.Int32&,capacity System.Int32&,modded System.Boolean&') {
                throw "Watch It argument binding changed in $($assembly.Name.Version) · $signature"
            }
            $il = @($method.Body.Instructions | ForEach-Object { [string]$_.Operand }) -join "`n"
            foreach ($member in @('Citizen Instances','CitizenManager::m_instanceCount','CitizenManager::m_instances','Array16`1<CitizenInstance>::m_size')) {
                if (-not $il.Contains($member)) { throw "Watch It no longer reads $member" }
            }
        }
        foreach ($top in $assembly.MainModule.Types) { Visit-Type $top $name }
    }
}
$distinct = @($overlaps | Sort-Object -Unique)
Write-Output "Compatibility inventory: $reviewed locally reviewed builds, $unknown other builds, $($distinct.Count) declared Harmony target overlaps"
$distinct | Write-Output
if ($null -eq $watch) { Write-Output 'SKIP: Watch It not installed'; return }
Write-Output 'PASS: installed Watch It method parameter binding and native count/capacity reads'
$api = Join-Path $watch.DirectoryName 'EManagersLib.API.dll'
if (-not (Test-Path -LiteralPath $api)) { $api = @($all | Where-Object Name -eq 'EManagersLib.API.dll' | Select-Object -First 1).FullName }
if (-not $api) { throw 'Installed Watch It requires EManagersLib.API.dll.' }
$runner = Join-Path $root 'artifacts\build\RunWatchItIntegration.exe'
$source = Join-Path $PSScriptRoot 'RunWatchItIntegration.cs'
$harmony = Join-Path $HarmonyDirectory 'CitiesHarmony.Harmony.dll'
& "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe" /nologo /target:exe /langversion:3 "/r:$harmony" "/out:$runner" $source
if ($LASTEXITCODE -ne 0) { throw 'Watch It integration runner failed to compile.' }
& $runner (Resolve-Path $ModPath).Path (Join-Path $GameDirectory 'Cities_Data\Managed') $HarmonyDirectory $watch.FullName $api
if ($LASTEXITCODE -ne 0) { throw 'Watch It integration runner failed.' }
