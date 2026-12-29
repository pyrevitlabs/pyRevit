Add-Type -AssemblyName System.Windows.Forms
if (-not ('Stage.Native' -as [type])) {
    Add-Type -Namespace Stage -Name Native -MemberDefinition @'
public delegate bool EnumProc(IntPtr h, IntPtr l);
[StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
[DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
[DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
[DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
[DllImport("user32.dll")] public static extern void mouse_event(uint f, uint dx, uint dy, int d, UIntPtr e);
[DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
[DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
[DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
[DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
[DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
[DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
[DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, System.Text.StringBuilder s, int n);
'@
}
[Stage.Native]::SetProcessDPIAware() | Out-Null
Add-Type -AssemblyName UIAutomationClient

$script:RevitPid = 0
$script:StartedAt = Get-Date
$script:StepLog = $null
$script:Ffmpeg = $null

function Start-Rec([int]$RevitProcessId, [string]$LogPath = "") {
    $script:RevitPid = $RevitProcessId
    $script:StartedAt = Get-Date
    $script:StepLog = $LogPath
    if ($LogPath) { Set-Content -Path $LogPath -Value "" }
}

function Write-Step([string]$Text) {
    $seconds = [math]::Round(((Get-Date) - $script:StartedAt).TotalSeconds, 1)
    if ($script:StepLog) {
        Add-Content -Path $script:StepLog -Value ([string]::Format([cultureinfo]::InvariantCulture, "{0}`t{1}", $seconds, $Text))
    }
}

function Test-Foreground {
    $processId = 0
    [Stage.Native]::GetWindowThreadProcessId([Stage.Native]::GetForegroundWindow(), [ref]$processId) | Out-Null
    return ($processId -eq $script:RevitPid)
}

function Assert-Foreground {
    if (-not (Test-Foreground)) { throw "foreground window does not belong to pid $script:RevitPid" }
}

function Focus-Revit([string]$TitleLike = "Autodesk Revit*") {
    $handle = [IntPtr]::Zero
    $root = [Windows.Automation.AutomationElement]::RootElement
    foreach ($window in $root.FindAll('Children', [Windows.Automation.Condition]::TrueCondition)) {
        if ($window.Current.ProcessId -eq $script:RevitPid -and $window.Current.Name -like $TitleLike) {
            $handle = [IntPtr]$window.Current.NativeWindowHandle
            break
        }
    }
    if ($handle -eq [IntPtr]::Zero) { throw "window '$TitleLike' of pid $script:RevitPid not found" }
    [Stage.Native]::keybd_event(0x12, 0, 0, [UIntPtr]::Zero)
    [Stage.Native]::keybd_event(0x12, 0, 2, [UIntPtr]::Zero)
    [Stage.Native]::ShowWindow($handle, 9) | Out-Null
    [Stage.Native]::SetForegroundWindow($handle) | Out-Null
    Start-Sleep -Milliseconds 600
    Assert-Foreground
    [Stage.Native]::keybd_event(0x1B, 0, 0, [UIntPtr]::Zero)
    [Stage.Native]::keybd_event(0x1B, 0, 2, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 400
}

function Set-Stage([int]$Width = 1920, [int]$Height = 1080) {
    $win = Join-Path $PSScriptRoot "win.ps1"
    & $win -ProcessId $script:RevitPid -Op move -TitleLike "Autodesk Revit*" -X 0 -Y 0 -W $Width -H $Height | Out-Null
    [Stage.Native]::SetCursorPos(1000, $Height + 20) | Out-Null
}

function Move-Smooth([int]$X, [int]$Y, [int]$Ms = 700) {
    $start = New-Object Stage.Native+POINT
    [Stage.Native]::GetCursorPos([ref]$start) | Out-Null
    $steps = [math]::Max(8, [int]($Ms / 15))
    for ($i = 1; $i -le $steps; $i++) {
        $t = $i / $steps
        $eased = $t * $t * (3 - 2 * $t)
        [Stage.Native]::SetCursorPos([int]($start.X + ($X - $start.X) * $eased), [int]($start.Y + ($Y - $start.Y) * $eased)) | Out-Null
        Start-Sleep -Milliseconds 15
    }
}

function Click-Here([switch]$Right) {
    Assert-Foreground
    if ($Right) { $down = 8; $up = 16 } else { $down = 2; $up = 4 }
    [Stage.Native]::mouse_event($down, 0, 0, 0, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 70
    [Stage.Native]::mouse_event($up, 0, 0, 0, [UIntPtr]::Zero)
}

function Click-At([int]$X, [int]$Y, [int]$Ms = 700, [switch]$Right) {
    Move-Smooth $X $Y $Ms
    Start-Sleep -Milliseconds 250
    if ($Right) { Click-Here -Right } else { Click-Here }
}

function Drag-Select([int]$X1, [int]$Y1, [int]$X2, [int]$Y2, [int]$Ms = 900) {
    Move-Smooth $X1 $Y1 600
    Start-Sleep -Milliseconds 250
    Assert-Foreground
    [Stage.Native]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 150
    Move-Smooth $X2 $Y2 $Ms
    Start-Sleep -Milliseconds 200
    [Stage.Native]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
}

function Scroll-Wheel([int]$Notches) {
    for ($i = 0; $i -lt [math]::Abs($Notches); $i++) {
        [Stage.Native]::mouse_event(0x800, 0, 0, (120 * [math]::Sign($Notches)), [UIntPtr]::Zero)
        Start-Sleep -Milliseconds 90
    }
}

function Send-Keys([string]$Keys) {
    Assert-Foreground
    [System.Windows.Forms.SendKeys]::SendWait($Keys)
}

function Type-Slow([string]$Text, [int]$DelayMs = 60) {
    foreach ($char in $Text.ToCharArray()) {
        $key = [string]$char
        if ('+^%~(){}[]'.Contains($key)) { $key = "{" + $key + "}" }
        Send-Keys $key
        Start-Sleep -Milliseconds $DelayMs
    }
}

function Find-Ui([string]$Name, [string]$Type = "", [string]$AutomationId = "") {
    $conditions = New-Object System.Collections.Generic.List[Windows.Automation.Condition]
    if ($Name) { $conditions.Add((New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $Name))) }
    if ($AutomationId) { $conditions.Add((New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::AutomationIdProperty, $AutomationId))) }
    if ($Type) { $conditions.Add((New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::($Type)))) }
    if ($conditions.Count -eq 0) { throw "Find-Ui needs a name, a type or an automation id" }
    $match = if ($conditions.Count -eq 1) { $conditions[0] } else { New-Object Windows.Automation.AndCondition($conditions.ToArray()) }
    $ownedByRevit = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ProcessIdProperty, $script:RevitPid)
    $windows = [Windows.Automation.AutomationElement]::RootElement.FindAll('Children', $ownedByRevit)
    foreach ($window in $windows) {
        $first = $window.FindFirst('Descendants', $match)
        if ($first -and -not $first.Current.BoundingRectangle.IsEmpty) { return $first }
        if ($first) {
            foreach ($hit in $window.FindAll('Descendants', $match)) {
                $rect = $hit.Current.BoundingRectangle
                if (-not $rect.IsEmpty -and $rect.Width -gt 0) { return $hit }
            }
        }
    }
    return $null
}

function Get-Center($Element) {
    $rect = $Element.Current.BoundingRectangle
    return @([int]($rect.X + $rect.Width / 2), [int]($rect.Y + $rect.Height / 2))
}

function Click-Ui([string]$Name, [string]$Type = "", [int]$Ms = 700, [string]$AutomationId = "") {
    $element = Find-Ui $Name $Type $AutomationId
    if (-not $element) { throw "UI element not found: $Name ($Type)" }
    $center = Get-Center $element
    Click-At $center[0] $center[1] $Ms
}

function Wait-Title([string]$Prefix, [int]$TimeoutSec = 200) {
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    while ((Get-Date) -lt $deadline) {
        $found = New-Object System.Collections.ArrayList
        $callback = [Stage.Native+EnumProc] {
            param($handle, $lparam)
            if ([Stage.Native]::IsWindowVisible($handle)) {
                $owner = 0
                [Stage.Native]::GetWindowThreadProcessId($handle, [ref]$owner) | Out-Null
                if ($owner -eq $script:RevitPid) {
                    $text = New-Object System.Text.StringBuilder 256
                    [Stage.Native]::GetWindowText($handle, $text, 256) | Out-Null
                    if ($text.ToString().StartsWith($Prefix)) { [void]$found.Add($text.ToString()) }
                }
            }
            return $true
        }
        [Stage.Native]::EnumWindows($callback, [IntPtr]::Zero) | Out-Null
        if ($found.Count -gt 0) { return $found[0] }
        Start-Sleep -Milliseconds 500
    }
    return $null
}

function Start-Capture([string]$Out, [int]$Seconds, [int]$Width = 1920, [int]$Height = 1080, [int]$Fps = 15, [int]$Crf = 27) {
    if (Test-Path $Out) { Remove-Item $Out -ErrorAction Stop }
    $script:CaptureErrors = [IO.Path]::GetTempFileName()
    $arguments = "-loglevel error -y -f gdigrab -framerate $Fps -offset_x 0 -offset_y 0 -video_size ${Width}x${Height} -i desktop -t $Seconds -c:v libx264 -preset veryfast -crf $Crf -pix_fmt yuv420p -an `"$Out`""
    $script:Ffmpeg = Start-Process -FilePath "ffmpeg" -ArgumentList $arguments -PassThru -WindowStyle Hidden -RedirectStandardError $script:CaptureErrors
    $null = $script:Ffmpeg.Handle
    $deadline = (Get-Date).AddSeconds(10)
    while (-not (Test-Path $Out)) {
        if ($script:Ffmpeg.HasExited -or (Get-Date) -gt $deadline) {
            throw "ffmpeg did not start recording: $(Get-Content $script:CaptureErrors -Raw)"
        }
        Start-Sleep -Milliseconds 20
    }
    $script:StartedAt = Get-Date
}

function Wait-Capture {
    if (-not $script:Ffmpeg) { return }
    $script:Ffmpeg.WaitForExit()
    if ($script:Ffmpeg.ExitCode -ne 0) {
        throw "ffmpeg exited with code $($script:Ffmpeg.ExitCode): $(Get-Content $script:CaptureErrors -Raw)"
    }
}
