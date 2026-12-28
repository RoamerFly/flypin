param([long]$Handle, [int]$OwnerId, [ValidateSet('favorite','save','recent','relink')][string]$Action)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'Only for disposable CI desktops' }
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,WindowsBase
Add-Type -TypeDefinition 'using System.Runtime.InteropServices; public class DisplayMode { [DllImport("user32.dll")] public static extern bool SetProcessDPIAware(); }'
[void][DisplayMode]::SetProcessDPIAware()
$root = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$Handle)
if ($root.Current.ProcessId -ne $OwnerId) { throw 'Not the test application' }
$control = if ($Action -eq 'recent') { [System.Windows.Automation.ControlType]::ComboBox } else { [System.Windows.Automation.ControlType]::Button }
$condition = [System.Windows.Automation.PropertyCondition]::new(
    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
    $control)
$labels = if ($Action -eq 'recent') { @('Recent','收藏和最近目录') } elseif ($Action -eq 'relink') { @('Relink','重新定位目录…') } elseif ($Action -eq 'save') { @('Save', '保存') } else { @('Favorite', '收藏', '取消收藏') }
for ($i=0; $i -lt 50; $i++) {
    $buttons = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition)
    $seen = @()
    foreach ($button in $buttons) {
        $state = $button.Current
        $seen += "$($state.AutomationId)/$($state.Name)"
        if (!$state.IsEnabled -or ($state.AutomationId -notin $labels -and $state.Name -notin $labels)) { continue }
        $rect = $state.BoundingRectangle
        if ($rect.IsEmpty -or $rect.Width -lt 8 -or $rect.Height -lt 8) { continue }
        $x = [int]($rect.X+$rect.Width/2)
        $y = [int]($rect.Y+$rect.Height/2)
        Write-Output "$x $y"
        exit 0
    }
    Start-Sleep -Milliseconds 180
}
throw "Missing editor action $Action. Found $seen"
