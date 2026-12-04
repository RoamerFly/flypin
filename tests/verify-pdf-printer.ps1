param([Diagnostics.Process]$TestProcess,[string]$RunDirectory)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$element=[Windows.Automation.AutomationElement]
$scope=[Windows.Automation.TreeScope]
$byProcess=[Windows.Automation.PropertyCondition]::new($element::ProcessIdProperty,$TestProcess.Id)
$watch=[Diagnostics.Stopwatch]::StartNew()
$marker=Join-Path $RunDirectory 'print-intent.txt'
$modern=[Windows.Automation.PropertyCondition]::new($element::ClassNameProperty,'ApplicationFrameWindow')
$before=@($element::RootElement.FindAll($scope::Children,$modern)|ForEach-Object {$_.Current.NativeWindowHandle})
try {
    while(!$TestProcess.HasExited -and $watch.Elapsed.TotalSeconds -lt 55){
        $windows=@($element::RootElement.FindAll($scope::Children,$byProcess))
        if((Test-Path -LiteralPath $marker) -and (Get-Content -Raw $marker) -eq $TestProcess.Id){
            $frames=@($element::RootElement.FindAll($scope::Children,$modern)|Where-Object {$_.Current.NativeWindowHandle -notin $before -and $_.Current.Name -match 'Win32.*(打印|Print)|Print.*Win32'})
            if($frames.Count -eq 1){
                $controls=$frames[0].FindAll($scope::Descendants,[Windows.Automation.Condition]::TrueCondition)
                $printer=$controls|Where-Object {$_.Current.AutomationId -eq 'printerSelector'}|Select-Object -First 1
                $send=$controls|Where-Object {$_.Current.AutomationId -eq 'PrintButton'}|Select-Object -First 1
                if($printer -and $send -and $send.Current.IsEnabled){
                    $chosen=$printer.FindAll($scope::Descendants,[Windows.Automation.Condition]::TrueCondition)|Where-Object {$_.Current.ControlType.ProgrammaticName -eq 'ControlType.ListItem'}
                    if(@($chosen).Count -ne 1 -or $chosen.Current.Name -ne 'Microsoft Print to PDF'){throw 'Test requires Microsoft Print to PDF selected in the modern print dialog'}
                    try {$send.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()}
                    catch [System.Management.Automation.MethodInvocationException] {Start-Sleep -Milliseconds 200;continue}
                    return
                }
            }
        }
        foreach($window in $windows){
            if($window.Current.ClassName -ne '#32770'){continue}
            $controls=$window.FindAll($scope::Descendants,[Windows.Automation.Condition]::TrueCondition)
            $device=$controls|Where-Object {$_.Current.Name -eq 'Microsoft Print to PDF' -and $_.Current.ControlType.ProgrammaticName -eq 'ControlType.ListItem'}|Select-Object -First 1
            $submit=$controls|Where-Object {$_.Current.AutomationId -eq '1' -and $_.Current.ControlType.ProgrammaticName -eq 'ControlType.Button'}|Select-Object -First 1
            if(!$device -or !$submit){continue}
            $select=$device.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)
            $select.Select()
            if(!$select.Current.IsSelected){throw 'PDF printer selection failed'}
            $submit.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            return
        }
        Start-Sleep -Milliseconds 100
    }
    if(!$TestProcess.HasExited){throw 'Could not finish the native Microsoft PDF print dialogs'}
}catch{
    if(!$TestProcess.HasExited){$TestProcess.Kill();$TestProcess.WaitForExit()}
    throw
}
