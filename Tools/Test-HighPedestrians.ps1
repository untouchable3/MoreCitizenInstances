param(
    [Parameter(Mandatory=$true)][string]$ModPath,
    [Parameter(Mandatory=$true)][string]$ManagedDirectory,
    [Parameter(Mandatory=$true)][string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
$exe = Join-Path $OutputDirectory 'MCI.HighPedestrianTests.exe'
$references = @($ModPath)
foreach ($file in 'Assembly-CSharp.dll','ColossalManaged.dll','UnityEngine.dll','ICities.dll') {
    $references += Join-Path $ManagedDirectory $file
}
$options = @('/nologo','/langversion:3','/codepage:65001','/target:exe',"/out:$exe")
$options += $references | ForEach-Object { "/reference:$_" }
& $compiler @options (Join-Path $PSScriptRoot 'HighPedestrianTests.cs')
if ($LASTEXITCODE -ne 0) { throw "High pedestrian tests did not compile ($LASTEXITCODE)." }
& $exe $ModPath $ManagedDirectory
if ($LASTEXITCODE -ne 0) { throw "High pedestrian offline tests failed ($LASTEXITCODE)." }
