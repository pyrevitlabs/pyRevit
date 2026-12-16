param([string]$Out, [int]$X = 0, [int]$Y = 0, [int]$W = 1920, [int]$H = 1080, [int]$ProcessId = 0, [string]$Title = "")
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type -Namespace N -Name U -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
[DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
[DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
[DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
[DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
[StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
'@
[N.U]::SetProcessDPIAware() | Out-Null
$matched = $false
if ($Title -ne "") {
    Add-Type -AssemblyName UIAutomationClient
    $root = [Windows.Automation.AutomationElement]::RootElement
    foreach ($window in $root.FindAll('Children', [Windows.Automation.Condition]::TrueCondition)) {
        if ($window.Current.ProcessId -eq $ProcessId -and $window.Current.Name -like $Title) {
            $handle = [IntPtr]$window.Current.NativeWindowHandle
            [N.U]::ShowWindow($handle, 9) | Out-Null
            [N.U]::SetForegroundWindow($handle) | Out-Null
            Start-Sleep -Milliseconds 500
            $foreground = 0
            [N.U]::GetWindowThreadProcessId([N.U]::GetForegroundWindow(), [ref]$foreground) | Out-Null
            if ($foreground -ne $ProcessId) { throw "window '$Title' could not be brought to the front; the capture would show another application" }
            $r = New-Object N.U+RECT
            [N.U]::GetWindowRect($handle, [ref]$r) | Out-Null
            $X = $r.L; $Y = $r.T; $W = $r.R - $r.L; $H = $r.B - $r.T
            $matched = $true
            break
        }
    }
    if (-not $matched) { throw "no window matching '$Title' in process $ProcessId" }
}
$bmp = New-Object System.Drawing.Bitmap $W, $H
$g = [System.Drawing.Graphics]::FromImage($bmp)
try {
    $g.CopyFromScreen($X, $Y, 0, 0, $bmp.Size)
    $bmp.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
} finally {
    $g.Dispose(); $bmp.Dispose()
}
Write-Output "$X,$Y,$W,$H -> $Out"
