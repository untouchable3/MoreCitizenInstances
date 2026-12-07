param(
    [Parameter(Mandatory=$true)][string]$CecilPath,
    [Parameter(Mandatory=$true)][string]$AdaptivePath,
    [Parameter(Mandatory=$true)][string]$RunnerPath,
    [Parameter(Mandatory=$true)][string]$OutputPath,
    [Parameter(Mandatory=$true)][string]$ManagedDirectory,
    [Parameter(Mandatory=$true)][string]$HarmonyDirectory
)
$ErrorActionPreference = 'Stop'
Add-Type -Path $CecilPath
$resolver = New-Object Mono.Cecil.DefaultAssemblyResolver
foreach ($directory in @((Split-Path -Parent $OutputPath),$ManagedDirectory,$HarmonyDirectory,(Split-Path -Parent $AdaptivePath))) {
    $resolver.AddSearchDirectory($directory)
}
$options = New-Object Mono.Cecil.ReaderParameters
$options.AssemblyResolver = $resolver
$module = [Mono.Cecil.ModuleDefinition]::ReadModule($AdaptivePath,$options)
try {
    if ($module.Mvid -ne [guid]'d5142901-a400-4b06-b39b-f1828a94cfd5') { return }
    $runner = [Mono.Cecil.ModuleDefinition]::ReadModule($RunnerPath)
    try {
        $world = $runner.GetType('TestNativePedestrians')
        $transition = $module.GetType('AdaptiveRoads.Data.NetworkExtensions.LaneTransition')
        $metadata = $module.GetType('AdaptiveRoads.Manager.Extensions').Methods | Where-Object {
            $_.Name -eq 'GetMetaData' -and $_.Parameters.Count -eq 1 -and $_.Parameters[0].ParameterType.FullName -eq 'NetLaneProps/Prop'
        }
        foreach ($pair in @(
            @(($transition.Methods | Where-Object Name -eq 'get_InfoExtA'),'AdaptiveMetadata'),
            @(($transition.Methods | Where-Object Name -eq 'Check'),'AdaptiveTrackVisible'),
            @($metadata,'AdaptiveLaneMetadata')
        )) {
            $method = $pair[0]
            $endpoint = $world.Methods | Where-Object Name -eq $pair[1]
            $body = $method.Body
            $body.Instructions.Clear()
            $body.ExceptionHandlers.Clear()
            $body.Variables.Clear()
            $worker = $body.GetILProcessor()
            if ($endpoint.Parameters.Count -eq 1) { $worker.Emit([Mono.Cecil.Cil.OpCodes]::Ldarg_0) }
            $worker.Emit([Mono.Cecil.Cil.OpCodes]::Call,$module.ImportReference($endpoint))
            if ($endpoint.ReturnType.FullName -eq 'System.Object') {
                $worker.Emit([Mono.Cecil.Cil.OpCodes]::Castclass,$method.ReturnType)
            }
            $worker.Emit([Mono.Cecil.Cil.OpCodes]::Ret)
        }
        $module.Write($OutputPath)
    } finally { $runner.Dispose() }
} finally { $module.Dispose(); $resolver.Dispose() }
