param(
    [Parameter(Mandatory=$true)][string]$ModPath,
    [Parameter(Mandatory=$true)][string]$GameDirectory,
    [Parameter(Mandatory=$true)][string]$HarmonyDirectory
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$managed = Join-Path $GameDirectory 'Cities_Data\Managed'
$workshop = Join-Path (Split-Path (Split-Path $GameDirectory)) 'workshop\content\255710'
$assemblies = @(Join-Path $workshop '2804719780\TransferManagerCE.dll'
                Join-Path $workshop '2654364627\MoreCitizenUnits.dll')
$installed = @($assemblies | Where-Object { Test-Path -LiteralPath $_ })
if ($installed.Count -eq 0) { Write-Output 'SKIP: optional TMCE/More Citizen Units assemblies absent'; return }
$output = Join-Path $root 'artifacts\build\TestPopulationCompatibility.exe'
$options = @('/nologo','/langversion:3','/codepage:65001','/target:exe',"/out:$output")
foreach ($lib in 'Assembly-CSharp','UnityEngine','ColossalManaged') { $options += "/r:$managed\$lib.dll" }
$options += "/r:$HarmonyDirectory\CitiesHarmony.Harmony.dll"
& "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe" @options (Join-Path $PSScriptRoot 'Test-PopulationCompatibility.cs')
if ($LASTEXITCODE) { throw 'Population compatibility test compilation failed' }
& $output (Resolve-Path $ModPath).Path $managed $HarmonyDirectory @installed
if ($LASTEXITCODE) { throw 'Population compatibility test failed' }

if (Test-Path -LiteralPath $assemblies[1]) {
    Add-Type -Path (Join-Path $GameDirectory 'Mono\lib\mono\2.0\Mono.Cecil.dll')
    $game = [Mono.Cecil.AssemblyFactory]::GetAssembly((Join-Path $managed 'Assembly-CSharp.dll'))
    $loader = $game.MainModule.Types | Where-Object Name -eq LoadingManager
    function Check-ReadyBeforeComplete($routine, [string]$name) {
        $ready = @($routine.Body.Instructions | Where-Object { [string]$_.Operand -match 'SimulationDataReadyHandler::Invoke\(' })
        $end = @($routine.Body.Instructions | Where-Object { [string]$_.Operand -match '^LoadLevelComplete$|LoadingManager::LoadLevelComplete\(' })
        if ($ready.Count -ne 1 -or $end.Count -ne 1 -or $ready[0].Offset -ge $end[0].Offset) {
            throw "$name load event order changed."
        }
    }
    $coroutine = $loader.NestedTypes | Where-Object Name -like '<LoadLevelCoroutine>*'
    Check-ReadyBeforeComplete ($coroutine.Methods | Where-Object Name -eq MoveNext) 'Game'
    $end = $loader.NestedTypes | Where-Object Name -like '<LoadLevelComplete>*'
    $move = $end.Methods | Where-Object Name -eq MoveNext
    if (-not ($move.Body.Instructions.Operand -match 'LevelLoadedHandler::Invoke\(')) { throw 'Game level-loaded callback changed.' }
    $lsm = Join-Path $workshop '2858591409\LoadingScreenModRevisited.dll'
    if (Test-Path -LiteralPath $lsm) {
        $asm = [Mono.Cecil.AssemblyFactory]::GetAssembly($lsm)
        $type = $asm.MainModule.Types | Where-Object FullName -eq 'LoadingScreenModRevisited.LevelLoader'
        $coroutine = $type.NestedTypes | Where-Object Name -like '<LoadLevelCoroutine>*'
        Check-ReadyBeforeComplete ($coroutine.Methods | Where-Object Name -eq MoveNext) 'LSM Revisited'
    }
    Write-Output 'PASS: shipped game load callback order and optional LSM Revisited simulation-data-ready notification precede MCU rebuild'
}
