param(
    [string]$GameDirectory,
    [string]$HarmonyDirectory,
    [string]$HarmonyApiPath,
    [switch]$RunSelfTest
)

$ErrorActionPreference = 'Stop'

if (-not $GameDirectory) {
    $candidates = @(
        (Join-Path $env:ProgramFiles 'Steam\steamapps\common\Cities_Skylines')
    )
    $GameDirectory = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (-not $GameDirectory) {
        throw 'Cities: Skylines was not found. Supply -GameDirectory with the game folder.'
    }
}

$GameDirectory = (Resolve-Path -LiteralPath $GameDirectory).Path
$managed = Join-Path $GameDirectory 'Cities_Data\Managed'
$workshop = Join-Path (Split-Path (Split-Path $GameDirectory)) 'workshop\content\255710'
if (-not $HarmonyDirectory) { $HarmonyDirectory = Join-Path $workshop '2040656402' }
if (-not $HarmonyApiPath) {
    $HarmonyApiPath = @(Join-Path $HarmonyDirectory 'CitiesHarmony.API.dll'
        Join-Path $workshop '2101551127\CitiesHarmony.API.dll') | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (-not $HarmonyApiPath) { throw 'Supply -HarmonyApiPath with the path to CitiesHarmony.API.dll.' }
}
$mono = Join-Path $GameDirectory 'Mono\lib\mono\2.0'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
$references = @(
    (Join-Path $mono 'mscorlib.dll'),
    (Join-Path $mono 'System.dll'),
    (Join-Path $mono 'System.Core.dll'),
    (Join-Path $managed 'Assembly-CSharp.dll'),
    (Join-Path $managed 'ColossalManaged.dll'),
    (Join-Path $managed 'ICities.dll'),
    (Join-Path $managed 'UnityEngine.dll'),
    (Join-Path $managed 'ICSharpCode.SharpZipLib.dll'),
    (Join-Path $HarmonyDirectory 'CitiesHarmony.Harmony.dll'),
    $HarmonyApiPath
)
foreach ($path in @($compiler) + $references) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "Missing build dependency: $path"
    }
}

$output = Join-Path $PSScriptRoot 'dist\MoreCitizenInstances'
New-Item -ItemType Directory -Path $output -Force | Out-Null
$mod = Join-Path $output 'MoreCitizenInstances.dll'
$sources = Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'Source') -Filter '*.cs' -File |
    Sort-Object Name | ForEach-Object FullName
$options = @('/nologo', '/noconfig', '/nostdlib+', '/langversion:3', '/codepage:65001', '/target:library',
    '/optimize+', '/warn:4', "/out:$mod")
$options += $references | ForEach-Object { "/reference:$_" }
& $compiler @options @sources
if ($LASTEXITCODE -ne 0) {
    throw "Mod compilation failed with exit code $LASTEXITCODE"
}
Copy-Item -LiteralPath $HarmonyApiPath -Destination (Join-Path $output 'CitiesHarmony.API.dll') -Force

if ($RunSelfTest) {
    $testOutput = Join-Path $PSScriptRoot 'artifacts\build'
    New-Item -ItemType Directory -Path $testOutput -Force | Out-Null
    $runner = Join-Path $testOutput 'RunDualPoolSelfTest.exe'
    $runnerSource = Join-Path $PSScriptRoot 'Tools\RunDualPoolSelfTest.cs'
    $hookTests = Join-Path $PSScriptRoot 'Tools\RuntimeHookCases.cs'
    $runnerReferences = $references | Where-Object { (Split-Path -Leaf $_) -notin 'mscorlib.dll','System.dll','System.Core.dll' } |
        ForEach-Object { "/reference:$_" }
    & $compiler /nologo /langversion:3 /target:exe /warn:4 "/out:$runner" @runnerReferences $runnerSource $hookTests
    if ($LASTEXITCODE -ne 0) {
        throw "Self-test runner compilation failed with exit code $LASTEXITCODE"
    }

    $testTools = Join-Path $PSScriptRoot 'Tools'
    & $runner $mod $managed $HarmonyDirectory
    if ($LASTEXITCODE -ne 0) {
        throw "Dual-pool self-test failed with exit code $LASTEXITCODE"
    }
    & (Join-Path $testTools 'Test-HighPedestrians.ps1') -ModPath $mod -ManagedDirectory $managed -OutputDirectory $testOutput
    & (Join-Path $testTools 'Test-NativePedestrians.ps1') -ModPath $mod -GameDirectory $GameDirectory -HarmonyDirectory $HarmonyDirectory
    & (Join-Path $testTools 'Test-PedestrianView.ps1') -Mod $mod -GameDirectory $GameDirectory
    & (Join-Path $testTools 'Test-SettingsDiagnostics.ps1') -ModPath $mod -GameDirectory $GameDirectory -HarmonyDirectory $HarmonyDirectory
    & (Join-Path $testTools 'Test-InstalledCompatibility.ps1') -ModPath $mod -GameDirectory $GameDirectory -HarmonyDirectory $HarmonyDirectory
    & (Join-Path $testTools 'Test-TmpePedestrians.ps1') -ModPath $mod -GameDirectory $GameDirectory -HarmonyDirectory $HarmonyDirectory
    & (Join-Path $testTools 'Test-PopulationCompatibility.ps1') -ModPath $mod -GameDirectory $GameDirectory -HarmonyDirectory $HarmonyDirectory
    & (Join-Path $testTools 'Test-CameraCompatibility.ps1') -ModPath $mod -GameDirectory $GameDirectory -HarmonyDirectory $HarmonyDirectory
}

$packageVersion = [Reflection.AssemblyName]::GetAssemblyName($mod).Version.ToString(3)
$package = Join-Path (Split-Path $output) "MoreCitizenInstances-$packageVersion-experimental.zip"
$pendingPackage = "$package.$([guid]::NewGuid().ToString('N')).partial"
Add-Type -AssemblyName System.IO.Compression.FileSystem
try {
    $archive = [IO.Compression.ZipFile]::Open($pendingPackage, 'Create')
    try {
        foreach ($file in @($mod, (Join-Path $output 'CitiesHarmony.API.dll'), (Join-Path $PSScriptRoot 'README.md'),
            (Join-Path $PSScriptRoot 'MCI_COMPATIBILITY_GUIDE.md'))) {
            $entry = 'MoreCitizenInstances/' + (Split-Path -Leaf $file)
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file, $entry)
        }
    } finally { $archive.Dispose() }
    Move-Item -LiteralPath $pendingPackage -Destination $package -Force
} finally {
    if (Test-Path -LiteralPath $pendingPackage) { Remove-Item -LiteralPath $pendingPackage }
}
Write-Host "Built: $mod"
Write-Host "Package: $package"
