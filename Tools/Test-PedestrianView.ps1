param(
    [Parameter(Mandatory=$true)][string]$Mod,
    [Parameter(Mandatory=$true)][string]$GameDirectory
)

$ErrorActionPreference = 'Stop'
$managed = Join-Path $GameDirectory 'Cities_Data\Managed'
Add-Type -Path (Join-Path $GameDirectory 'Mono\lib\mono\2.0\Mono.Cecil.dll')
$assembly = [Mono.Cecil.AssemblyFactory]::GetAssembly($Mod).MainModule
$game = [Mono.Cecil.AssemblyFactory]::GetAssembly((Join-Path $managed 'Assembly-CSharp.dll')).MainModule
$ui = [Mono.Cecil.AssemblyFactory]::GetAssembly((Join-Path $managed 'ColossalManaged.dll')).MainModule

function Get-Method($module, [string]$type, [string]$method) {
    $owner = $module.Types | Where-Object Name -eq $type
    $found = @($owner.Methods | Where-Object Name -eq $method)
    if ($found.Count -ne 1) { throw "Expected a unique method for $type.$method" }
    return $found[0]
}

function Has-Call($method, [string]$name) {
    return [bool]($method.Body.Instructions | Where-Object {
        $_.OpCode.Name -in 'call', 'callvirt' -and $_.Operand.Name -eq $name
    } | Select-Object -First 1)
}

$factory = Get-Method $assembly InstanceIdField Add
$click = Get-Method $ui UIComponent OnMouseDown
$typeKey = Get-Method $ui UITextField OnKeyPress
if (-not (Has-Call $click 'get_canFocus') -or -not (Has-Call $typeKey 'get_builtinKeyNavigation')) {
    throw 'The installed game changed its focus or keyboard routing contract.'
}
foreach ($property in @('canFocus','isInteractive','builtinKeyNavigation','numericalOnly','submitOnFocusLost','readOnly','allowFloats','allowNegative')) {
    $calls = $factory.Body.Instructions | Where-Object { $_.Operand.Name -eq "set_$property" }
    $value = if ($property -in 'readOnly','allowFloats','allowNegative') { 'ldc.i4.0' } else { 'ldc.i4.1' }
    if (@($calls).Count -ne 1 -or $calls.Previous.OpCode.Name -ne $value) {
        throw "The input field sets $property incorrectly, expected $value."
    }
}
$panel = Get-Method $assembly PedestrianTool BuildPanel
if (-not (Has-Call $panel 'Add') -or -not ($panel.Body.Instructions | Where-Object {
        $_.Operand -and $_.Operand.DeclaringType.Name -eq 'InstanceIdField'
    })) { throw 'The actual map panel does not construct its field with the tested settings.' }

$draw = Get-Method $assembly HighPedestrianRenderer Draw
$flush = Get-Method $assembly HighPedestrianRenderer FlushLod
if (-not (Has-Call $draw 'set_Citizen') -or (Has-Call $draw 'set_CitizenInstance') -or
    -not (Has-Call $draw 'SetRenderParameters') -or -not (Has-Call $flush 'RenderLod')) {
    throw 'The high-pool renderer no longer uses separate citizen keys and native resident models.'
}
$render = Get-Method $game CitizenManager EndRenderingImpl
if ($render.Parameters.Count -ne 1 -or $render.Parameters[0].ParameterType.Name -ne 'CameraInfo') {
    throw 'The shipped citizen render callback changed signature.'
}
$hover = Get-Method $game DefaultTool GetHoverInstance
$panelEntry = Get-Method $game DefaultTool OpenWorldInfoPanel
$selection = Get-Method $assembly ResidentSelection Install
if (($hover.Parameters.ParameterType.FullName -join ',') -ne 'InstanceID&,System.Int32&' -or
    ($panelEntry.Parameters.ParameterType.FullName -join ',') -ne 'InstanceID,UnityEngine.Vector3' -or
    -not ($selection.Body.Instructions | Where-Object Operand -eq 'ReadHighHover') -or
    -not ($selection.Body.Instructions | Where-Object Operand -eq 'OpenHighPanel') -or
    -not (Has-Call (Get-Method $assembly ResidentSelection TryHighHover) 'set_Citizen')) {
    throw 'The default hover and panel bindings must pass the full citizen identity.'
}
Write-Host 'PASS: default tool hover and panel entry signatures and full-width citizen dispatch.'

$mapInput = Get-Method $game DefaultTool OnToolGUI
$beginPick = Get-Method $assembly PedestrianTool BeginPicking
$locate = Get-Method $assembly PedestrianTool LocateLatestNatural
if (($mapInput.Parameters.ParameterType.FullName -join ',') -ne 'UnityEngine.Event' -or
    -not ($selection.Body.Instructions | Where-Object Operand -eq 'BeforeMapInput') -or
    -not ($selection.Body.Instructions | Where-Object Operand -eq 'AfterMapOverlay') -or
    -not (Has-Call $beginPick 'GetTool') -or (Has-Call $beginPick 'AddComponent') -or
    -not (Has-Call $locate 'TryGetLatestNatural') -or -not (Has-Call $locate 'set_Citizen') -or
    -not (Has-Call $locate 'TryOpenResidentPanel') -or -not (Has-Call $locate 'SetTarget')) {
    throw 'The map picker or the natural high pedestrian locator is disconnected from the game tools.'
}
Write-Host 'PASS: map picking retains the registered game tool, and the locator routes a natural citizen to the native panel and camera.'

# Run the installed game geometry and the compiled picking helper outside Unity.
foreach ($name in @('UnityEngine','ColossalManaged','ICities','Assembly-CSharp')) {
    [void][Reflection.Assembly]::LoadFrom((Join-Path $managed ($name + '.dll')))
}
$runtime = [Reflection.Assembly]::LoadFrom($Mod)
$hit = $runtime.GetType('MoreCitizenInstances.HighPedestrianRenderer').GetMethod(
    'HitBody', [Reflection.BindingFlags]'NonPublic,Static')
function Assert-Hit([float]$x, [float]$y, [float]$z, [bool]$expected, [float]$fraction) {
    $line = [ColossalFramework.Math.Segment3]::new(
        [UnityEngine.Vector3]::new(0, 1, 0), [UnityEngine.Vector3]::new(0, 1, 10))
    $arguments = @($line, [UnityEngine.Vector3]::new($x,$y,$z), [float]0)
    $result = $hit.Invoke($null, $arguments)
    if ($result -ne $expected -or ($result -and [Math]::Abs($arguments[2] - $fraction) -gt 0.0001)) {
        throw "Unexpected pick at ($x, $y, $z), result $result at $($arguments[2])"
    }
}
Assert-Hit 0 0 3 $true 0.3
Assert-Hit 0.49 0 7 $true 0.7
Assert-Hit 0.51 0 5 $false 0
Assert-Hit 0 2 5 $false 0
Assert-Hit 0 0 -2 $false 0
Assert-Hit 0 0 12 $false 0
$view = [Activator]::CreateInstance($runtime.GetType('MoreCitizenInstances.HighPedestrianView'))
$fields = [Reflection.BindingFlags]'Instance,NonPublic'
$view.GetType().GetField('LastStepFrame', $fields).SetValue($view, [uint32]4294967294)
$view.GetType().GetField('Position', $fields).SetValue($view, [UnityEngine.Vector3]::new(1,2,3))
$view.GetType().GetField('Velocity', $fields).SetValue($view, [UnityEngine.Vector3]::new(0.125,0,0))
$display = $runtime.GetType('MoreCitizenInstances.HighPedestrianRenderer').GetMethod(
    'DisplayPosition', [Reflection.BindingFlags]'NonPublic,Static')
foreach ($case in @(@(4294967292,0), @(4294967294,0), @(2,0.5), @(6,1), @(9,1))) {
    $result = $display.Invoke($null, @($view, [uint32]$case[0], [float]0))
    if ($result.x -ne $case[1] -or $result.y -ne 2 -or $result.z -ne 3) {
        throw "Unexpected display interpolation at frame $($case[0]): $result"
    }
}
$citizenKey = [InstanceID]::Empty
$citizenKey.Citizen = 65537
$legacyKey = [InstanceID]::Empty
$legacyKey.CitizenInstance = 1
if ($citizenKey.Citizen -ne 65537 -or $citizenKey.RawData -eq $legacyKey.RawData) {
    throw 'A render key aliases a native citizen instance.'
}
Write-Host 'PASS: compiled map input routing, resident render entry points, typed prefab keys, six picking and five interpolation cases including frame wrap.'
$pick = $runtime.GetType('MoreCitizenInstances.CitizenInstanceApi').GetMethod('TryPickHighPedestrian')
$argsPick = @([UnityEngine.Ray]::new([UnityEngine.Vector3]::zero,[UnityEngine.Vector3]::forward),[float]20,[uint32]65537,[uint32]12,[float]0)
if ($pick.Invoke($null,$argsPick) -or $argsPick[2] -ne 0 -or $argsPick[3] -ne 0 -or $argsPick[4] -ne 20) {
    throw 'Public high pedestrian picking must return empty output when a city is unavailable.'
}
Write-Host 'PASS: public 32-bit ray query clears hit identities when the city is unavailable.'
# The version of Cecil shipped with the game writes its in-memory fixture on .NET Framework.
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'Test-InstanceIdInput.ps1') -Mod $Mod -GameDirectory $GameDirectory
if ($LASTEXITCODE -ne 0) { throw 'Numeric keypress/blur regression failed.' }
