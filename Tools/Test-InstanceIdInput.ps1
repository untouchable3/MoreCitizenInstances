param(
    [Parameter(Mandatory=$true)][string]$Mod,
    [Parameter(Mandatory=$true)][string]$GameDirectory
)

$ErrorActionPreference = 'Stop'
$managed = Join-Path $GameDirectory 'Cities_Data\Managed'
Add-Type -Path (Join-Path $GameDirectory 'Mono\lib\mono\2.0\Mono.Cecil.dll')
foreach ($name in 'UnityEngine','ColossalManaged','ICities','Assembly-CSharp') {
    [void][Reflection.Assembly]::LoadFrom((Join-Path $managed ($name + '.dll')))
}

# Run the installed UITextField input logic against an in-memory copy. Focus ownership,
# IME screen placement and scene event broadcasting normally require a running Unity scene.
$copy = [Mono.Cecil.AssemblyFactory]::GetAssembly((Join-Path $managed 'ColossalManaged.dll'))
$copy.Name.Name = 'MCI.Offline.TextField'
$componentType = $copy.MainModule.Types | Where-Object Name -eq UIComponent
$inputType = $copy.MainModule.Types | Where-Object Name -eq UITextField
function Stub-WorldCall($type, $name, [int]$parameters, [bool]$returnsZero) {
    $methods = @($type.Methods | Where-Object { $_.Name -eq $name -and $_.Parameters.Count -eq $parameters })
    if ($methods.Count -ne 1) { throw "Unexpected external UI dependency $name" }
    $body = $methods[0].Body
    $body.Instructions.Clear()
    $body.ExceptionHandlers.Clear()
    if ($returnsZero) { $body.CilWorker.Append($body.CilWorker.Create([Mono.Cecil.Cil.OpCodes]::Ldc_I4_0)) }
    $body.CilWorker.Append($body.CilWorker.Create([Mono.Cecil.Cil.OpCodes]::Ret))
}
Stub-WorldCall $componentType 'Invoke' 2 $true
Stub-WorldCall $componentType 'InvokeUpward' 2 $true
Stub-WorldCall $componentType 'Unfocus' 0 $false
Stub-WorldCall $componentType 'Invalidate' 0 $false
Stub-WorldCall $inputType 'SetIMEPosition' 0 $false
# The platform dirty-word filter skips numericalOnly fields; its platform lookup is native.
$filter = $inputType.Methods | Where-Object Name -eq FilterText
if (-not ($filter.Body.Instructions | Where-Object { $_.Operand.Name -eq 'get_numericalOnly' -and $_.Next.OpCode.Name -like 'brtrue*' -and $_.Next.Operand.OpCode.Name -eq 'ret' })) {
    throw 'The platform text filter now applies to numeric fields.'
}
Stub-WorldCall $inputType 'FilterText' 0 $false
$blur = $inputType.Methods | Where-Object Name -eq OnLostFocus
$ime = @($blur.Body.Instructions | Where-Object { $_.Operand.Name -eq 'set_imeCompositionMode' })
if ($ime.Count -ne 1) { throw 'Unexpected IME integration on blur.' }
$ime[0].OpCode = [Mono.Cecil.Cil.OpCodes]::Pop
$ime[0].Operand = $null
$stream = [IO.MemoryStream]::new()
try {
    [Mono.Cecil.AssemblyFactory]::SaveAssembly($copy, $stream)
    $testUi = [Reflection.Assembly]::Load($stream.ToArray())
} finally { $stream.Dispose() }

$flags = [Reflection.BindingFlags]'NonPublic,Instance'
$input = $testUi.GetType('ColossalFramework.UI.UITextField', $true)
$ctors = [Reflection.BindingFlags]'Public,NonPublic,Instance'
$key = $testUi.GetType('ColossalFramework.UI.UIKeyEventParameter', $true).GetConstructors($ctors)[0]
$lost = $testUi.GetType('ColossalFramework.UI.UIFocusEventParameter', $true).GetConstructors($ctors)[0]
$keypress = $input.GetMethod('OnKeyPress', $flags)
$loseFocus = $input.GetMethod('OnLostFocus', $flags)
$culture = $testUi.GetType('ColossalFramework.Globalization.LocaleManager', $true)
$culture.GetField('m_CultureInfo',[Reflection.BindingFlags]'Static,NonPublic').SetValue($null,[Globalization.CultureInfo]'zh-CN')
$parser = [Reflection.Assembly]::LoadFrom($Mod).GetType('MoreCitizenInstances.PedestrianTool', $true).GetMethod(
    'TryParseInstanceId', [Reflection.BindingFlags]'NonPublic,Static')

foreach ($value in '', '1', '65535', '65536', '65537', '131071', '131072') {
    $field = [Runtime.Serialization.FormatterServices]::GetUninitializedObject($input)
    $input.GetField('m_Undoing', $flags).SetValue($field, $true)
    $input.BaseType.BaseType.GetField('m_Text', $flags).SetValue($field, '')
    [void]$input.GetMethod('set_canFocus').Invoke($field, @($true))
    $field.isInteractive = $true
    $field.builtinKeyNavigation = $true
    $field.numericalOnly = $true
    $field.submitOnFocusLost = $true
    $field.maxLength = 10
    $script:mciSubmittedText = $null
    $field.add_eventTextSubmitted({ param($sender, $text) $script:mciSubmittedText = $text })
    foreach ($ch in $value.ToCharArray()) {
        $event = $key.Invoke(@($field, [UnityEngine.KeyCode]::None, $ch, $false, $false, $false))
        [void]$keypress.Invoke($field, @($event))
        if (-not $event.used) { throw "A numeric key did not reach the field for $value." }
    }
    $focusEvent = $lost.Invoke(@($field, $null))
    [void]$loseFocus.Invoke($field, @($focusEvent))
    if ($null -eq $script:mciSubmittedText -or $script:mciSubmittedText -cne $value -or $field.text -cne $value) {
        throw "Input '$value' changed or did not submit on focus loss."
    }
    $arguments = @($field.text, [uint32]0)
    $valid = $parser.Invoke($null, $arguments)
    if ($valid -ne ($value -ne '131072') -or ($valid -and $arguments[1] -ne [uint32]$value)) {
        throw "Spawn misinterprets '$value' after the field loses focus."
    }
}
Write-Host 'PASS: shipped numeric keypress, submit-on-blur, and compiled Spawn ID parser across seven cases.'
