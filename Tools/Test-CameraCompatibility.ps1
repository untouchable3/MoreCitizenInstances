param(
    [Parameter(Mandatory=$true)][string]$ModPath,
    [Parameter(Mandatory=$true)][string]$GameDirectory,
    [string]$HarmonyDirectory
)
$ErrorActionPreference = 'Stop'
$workshop = Join-Path (Split-Path (Split-Path $GameDirectory)) 'workshop\content\255710'
$fps = Join-Path $workshop '3198388677\FPSCamera.dll'
$bnd = Join-Path $workshop '1777173984\BrokenNodeDetector.dll'
if (!(Test-Path $fps) -or !(Test-Path $bnd)) { Write-Output 'SKIP: FPS Camera / Broken Nodes Detector integration fixtures unavailable'; return }
if (!$HarmonyDirectory) { $HarmonyDirectory = Join-Path $workshop '2040656402' }
$managed = Join-Path $GameDirectory 'Cities_Data\Managed'
$runner = Join-Path (Split-Path $PSScriptRoot) 'artifacts\build\MCI.CameraTests.exe'
$options = @('/nologo','/langversion:3','/target:exe',"/out:$runner")
foreach ($lib in 'UnityEngine','ColossalManaged','Assembly-CSharp') { $options += "/r:$managed\$lib.dll" }
$options += "/r:$HarmonyDirectory\CitiesHarmony.Harmony.dll"
& "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe" @options (Join-Path $PSScriptRoot 'Test-CameraCompatibility.cs') (Join-Path $PSScriptRoot 'RuntimeHookCases.cs')
if ($LASTEXITCODE) { throw 'Camera test compilation failed' }
$fixture = Join-Path (Split-Path $runner) ('camera-world-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($fixture)
try {
    # The desktop CLR cannot perform Unity's native scene lookup for game singletons.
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
    & $runner (Resolve-Path $ModPath).Path $managed $HarmonyDirectory $fps $bnd $fixture
    if ($LASTEXITCODE) { throw "Installed camera adapter test failed ($LASTEXITCODE)" }
} finally {
    foreach ($file in [IO.Directory]::GetFiles($fixture)) { [IO.File]::Delete($file) }
    [IO.Directory]::Delete($fixture)
}
