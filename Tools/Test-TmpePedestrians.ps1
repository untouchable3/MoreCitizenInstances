param(
    [Parameter(Mandatory=$true)][string]$ModPath,
    [Parameter(Mandatory=$true)][string]$GameDirectory,
    [Parameter(Mandatory=$true)][string]$HarmonyDirectory
)
$ErrorActionPreference = 'Stop'
$workshop = Split-Path $HarmonyDirectory -Parent
$traffic = Join-Path $workshop '1637663252/TrafficManager.dll'
if (-not (Test-Path -LiteralPath $traffic)) {
    Write-Output 'SKIP: reviewed TM:PE is not installed at the local workshop path.'
    return
}
$managed = Join-Path $GameDirectory 'Cities_Data/Managed'
$runner = Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts/build/TestTmpePedestrians.exe'
$options = @('/nologo','/target:exe','/langversion:3',"/out:$runner")
foreach ($lib in 'Assembly-CSharp','ColossalManaged','UnityEngine') {
    $options += '/r:' + (Join-Path $managed "$lib.dll")
}
& "$env:WINDIR/Microsoft.NET/Framework/v4.0.30319/csc.exe" @options (Join-Path $PSScriptRoot 'Test-TmpePedestrians.cs') (Join-Path $PSScriptRoot 'Test-TmpeTraffic.cs')
if ($LASTEXITCODE) { throw 'TM:PE pedestrian integration runner failed to compile.' }
$fixture = Join-Path (Split-Path $runner) ('tmpe-world-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($fixture)
try {
    # Supply the fixture singleton directly in the offline process, avoiding Unity's native scene lookup.
    Add-Type -Path (Join-Path $GameDirectory 'Mono/lib/mono/2.0/Mono.Cecil.dll')
    $colossal = [Mono.Cecil.AssemblyFactory]::GetAssembly((Join-Path $managed 'ColossalManaged.dll'))
    $singleton = $colossal.MainModule.Types | Where-Object FullName -eq 'ColossalFramework.Singleton`1'
    $getter = $singleton.Methods | Where-Object Name -eq 'get_instance'
    $field = @($getter.Body.Instructions | Where-Object { $_.OpCode.Name -eq 'ldsfld' -and $_.Operand.Name -eq 'sInstance' })[0].Operand
    $getter.Body.Instructions.Clear()
    $getter.Body.ExceptionHandlers.Clear()
    $getter.Body.Variables.Clear()
    [void]$getter.Body.CilWorker.Emit([Mono.Cecil.Cil.OpCodes]::Ldsfld,$field)
    [void]$getter.Body.CilWorker.Emit([Mono.Cecil.Cil.OpCodes]::Ret)
    [Mono.Cecil.AssemblyFactory]::SaveAssembly($colossal,(Join-Path $fixture 'ColossalManaged.dll'))
    & $runner (Resolve-Path $ModPath).Path $managed $HarmonyDirectory $traffic $fixture
    if ($LASTEXITCODE) { throw "TM:PE pedestrian integration runner failed ($LASTEXITCODE)." }
} finally {
    foreach ($file in [IO.Directory]::GetFiles($fixture)) { [IO.File]::Delete($file) }
    [IO.Directory]::Delete($fixture)
}
