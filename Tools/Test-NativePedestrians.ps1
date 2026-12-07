param(
    [Parameter(Mandatory=$true)][string]$GameDirectory,
    [string]$HarmonyDirectory,
    [string]$ModPath
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $ModPath) { $ModPath = Join-Path $root 'dist\MoreCitizenInstances\MoreCitizenInstances.dll' }
if (-not $HarmonyDirectory) {
    $steamapps = Split-Path -Parent (Split-Path -Parent $GameDirectory)
    $HarmonyDirectory = Join-Path $steamapps 'workshop\content\255710\2040656402'
}
$managed = Join-Path $GameDirectory 'Cities_Data\Managed'
$steamapps = Split-Path -Parent (Split-Path -Parent $GameDirectory)
$adaptivePath = Join-Path $steamapps 'workshop\content\255710\3683231517\AdaptiveRoads.dll'
$runner = Join-Path $root 'artifacts\build\Test-NativePedestrians.exe'
$refs = foreach ($dll in 'Assembly-CSharp','UnityEngine','ColossalManaged','ICities') { '/r:' + (Join-Path $managed "$dll.dll") }
$refs = @($refs) + ('/r:' + (Resolve-Path $ModPath).Path)
& "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe" /nologo /target:exe /langversion:3 /codepage:65001 "/out:$runner" @refs (Join-Path $PSScriptRoot 'Test-NativePedestrians.cs')
if ($LASTEXITCODE -ne 0) { throw 'Native pedestrian integration tests failed to compile.' }
$fixtures = Join-Path (Split-Path -Parent $runner) ('native-world-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($fixtures)
try {
    # Stub only scene services in disposable managed assembly copies, leaving MCI and the native allocators,
    # citizen flags, reciprocal references, grid insertion/removal, and release logic intact.
    Add-Type -Path (Join-Path $GameDirectory 'Mono\lib\mono\2.0\Mono.Cecil.dll')
    $test = [Mono.Cecil.AssemblyFactory]::GetAssembly($runner)
    $world = @($test.MainModule.Types | Where-Object Name -eq 'TestNativePedestrians')[0]
    function Substitute($assembly,$class,$name,$count,$worldEndpoint) {
        $type = @($assembly.MainModule.Types | Where-Object FullName -eq $class)[0]
        $candidates = @($type.Methods | Where-Object { $_.Name -eq $name -and $_.Parameters.Count -eq $count })
        if ($candidates.Length -ne 1) {throw "Unexpected target count for $class.$name/$count"}
        $method = $candidates[0]
        $body = $method.Body
        $body.Instructions.Clear()
        $body.ExceptionHandlers.Clear()
        $body.Variables.Clear()
        $il = $body.CilWorker
        if ($worldEndpoint -eq 'building-position') {
            [void]$il.Emit([Mono.Cecil.Cil.OpCodes]::Ldarg_0)
            $position = @($type.Fields | Where-Object Name -eq 'm_position')[0]
            [void]$il.Emit([Mono.Cecil.Cil.OpCodes]::Ldfld,$position)
        } elseif ($worldEndpoint -eq 'reference-equality') {
            [void]$il.Emit([Mono.Cecil.Cil.OpCodes]::Ldarg_0)
            [void]$il.Emit([Mono.Cecil.Cil.OpCodes]::Ldarg_1)
            [void]$il.Emit([Mono.Cecil.Cil.OpCodes]::Ceq)
        } elseif ($worldEndpoint) {
            $endpoint = @($world.Methods | Where-Object Name -eq $worldEndpoint)[0]
            foreach ($argument in $endpoint.Parameters) {
                $parameter = @($method.Parameters | Where-Object Name -eq $argument.Name)[0]
                if ($null -eq $parameter -or $parameter.ParameterType.FullName -ne $argument.ParameterType.FullName) {
                    throw "Mismatched fixture signature for $class.$name parameter $($argument.Name)"
                }
                [void]$il.Emit([Mono.Cecil.Cil.OpCodes]::Ldarg,$parameter)
            }
            [void]$il.Emit([Mono.Cecil.Cil.OpCodes]::Call,$assembly.MainModule.Import($endpoint))
        }
        [void]$il.Emit([Mono.Cecil.Cil.OpCodes]::Ret)
    }
    $game = [Mono.Cecil.AssemblyFactory]::GetAssembly((Join-Path $managed 'Assembly-CSharp.dll'))
    $cm = @($game.MainModule.Types | Where-Object FullName -eq 'CitizenManager')[0]
    $create = @($cm.Methods | Where-Object Name -eq 'CreateCitizenInstance')[0]
    $first = $create.Body.Instructions[0]
    $randomizer = @($create.Parameters | Where-Object Name -eq 'randomizer')[0]
    $worldInput = @($world.Methods | Where-Object Name -eq 'NativeAllocatorInput')[0]
    $worker = $create.Body.CilWorker
    $worker.InsertBefore($first,$worker.Create([Mono.Cecil.Cil.OpCodes]::Ldarg,$randomizer))
    $worker.InsertBefore($first,$worker.Create([Mono.Cecil.Cil.OpCodes]::Call,$game.MainModule.Import($worldInput)))
    Substitute $game PathManager FindPathPosition 11 FindLane
    Substitute $game PathManager CalculatePosition 1 ProjectLane
    Substitute $game PathManager CreatePath 9 EnqueueRoute
    Substitute $game PathManager ReleasePath 1 ReleaseRoute
    Substitute $game NetSegment get_Info 0 SidewalkPrefab
    Substitute $game NetNode get_Info 0 SidewalkPrefab
    Substitute $game RoadBaseAI GetNodeState 6 RoadNodeState
    Substitute $game TerrainManager SampleRawHeightSmoothWithWater 3 RoadWaterHeight
    Substitute $game TerrainManager SampleDetailHeight 1 RoadGroundHeight
    Substitute $game Building get_Info 0 NodeBuildingPrefab
    Substitute $game Building CalculateSidewalkPosition 0 building-position
    Substitute $game Citizen GetCitizenInfo 1 ResidentPrefab
    Substitute $game ResidentAI SetSource 3 SetCommuteSource
    Substitute $game CitizenAI SetTarget 3 $null
    Substitute $game CitizenInstance get_Info 0 InstancePrefab
    Substitute $game Vehicle get_Info 0 CrowdVehiclePrefab
    Substitute $game VehicleParked get_Info 0 CrowdVehiclePrefab
    Substitute $game PropInstance get_Info 0 PlacedPropPrefab
    Substitute $game PropInstance get_Position 0 PlacedPropPosition
    Substitute $game TreeInstance get_Info 0 PlacedTreePrefab
    Substitute $game TreeInstance get_Position 0 PlacedPropPosition
    Substitute $game InstanceManager ReleaseInstance 1 $null
    [Mono.Cecil.AssemblyFactory]::SaveAssembly($game,(Join-Path $fixtures 'Assembly-CSharp.dll'))
    $unity = [Mono.Cecil.AssemblyFactory]::GetAssembly((Join-Path $managed 'UnityEngine.dll'))
    Substitute $unity UnityEngine.Object CompareBaseObjects 2 reference-equality
    Substitute $unity UnityEngine.Debug Log 1 $null
    Substitute $unity UnityEngine.Debug LogError 1 $null
    [Mono.Cecil.AssemblyFactory]::SaveAssembly($unity,(Join-Path $fixtures 'UnityEngine.dll'))
    $colossal = [Mono.Cecil.AssemblyFactory]::GetAssembly((Join-Path $managed 'ColossalManaged.dll'))
    $singleton = @($colossal.MainModule.Types | Where-Object FullName -eq 'ColossalFramework.Singleton`1')[0]
    $getter = @($singleton.Methods | Where-Object Name -eq 'get_instance')[0]
    $field = @($getter.Body.Instructions | Where-Object { $_.OpCode.Name -eq 'ldsfld' -and $_.Operand.Name -eq 'sInstance' })[0].Operand
    $getter.Body.Instructions.Clear()
    $getter.Body.ExceptionHandlers.Clear()
    $getter.Body.Variables.Clear()
    [void]$getter.Body.CilWorker.Emit([Mono.Cecil.Cil.OpCodes]::Ldsfld,$field)
    [void]$getter.Body.CilWorker.Emit([Mono.Cecil.Cil.OpCodes]::Ret)
    [Mono.Cecil.AssemblyFactory]::SaveAssembly($colossal,(Join-Path $fixtures 'ColossalManaged.dll'))
    $cecil = Join-Path $steamapps 'workshop\content\255710\2041457644\PatchLoader\Mono.Cecil.dll'
    if ((Test-Path -LiteralPath $adaptivePath) -and (Test-Path -LiteralPath $cecil)) {
        # Keep the workshop assembly intact and use its actual per-prop conditions on supplied scene data.
        & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'New-AdaptiveRoadFixture.ps1') `
            -CecilPath $cecil -AdaptivePath $adaptivePath -RunnerPath $runner -OutputPath (Join-Path $fixtures 'AdaptiveRoads.dll') `
            -ManagedDirectory $managed -HarmonyDirectory $HarmonyDirectory
        if ($LASTEXITCODE -ne 0) { throw 'Adaptive Roads fixture could not be prepared.' }
    }
    & $runner (Resolve-Path $ModPath).Path $managed $HarmonyDirectory $fixtures
    if ($LASTEXITCODE -ne 0) { throw "Native pedestrian integration tests failed ($LASTEXITCODE)." }
} finally {
    foreach ($fixture in [IO.Directory]::GetFiles($fixtures)) { [IO.File]::Delete($fixture) }
    [IO.Directory]::Delete($fixtures)
}



