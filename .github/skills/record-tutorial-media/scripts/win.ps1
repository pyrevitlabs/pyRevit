param([int]$ProcessId, [string]$Op = "list", [string]$TitleLike = "*", [int]$X = 0, [int]$Y = 0, [int]$W = 0, [int]$H = 0)
Add-Type -Namespace Z -Name U -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
[DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int hh, bool r);
[DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
[DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
[DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
[StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
'@
[Z.U]::SetProcessDPIAware() | Out-Null
Add-Type -AssemblyName UIAutomationClient
$root = [Windows.Automation.AutomationElement]::RootElement
foreach ($win in $root.FindAll('Children', [Windows.Automation.Condition]::TrueCondition)) {
  if ($win.Current.ProcessId -ne $ProcessId) { continue }
  $n = $win.Current.Name
  if ($n -notlike $TitleLike -or $n -eq "") { continue }
  $handle = [IntPtr]$win.Current.NativeWindowHandle
  $r = New-Object Z.U+RECT; [Z.U]::GetWindowRect($handle, [ref]$r) | Out-Null
  switch ($Op) {
    "list"  { "{0} | {1} | {2},{3} {4}x{5}" -f $handle, $n, $r.L, $r.T, ($r.R-$r.L), ($r.B-$r.T) }
    "close" { [Z.U]::PostMessage($handle, 0x10, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null; "closed $n" }
    "move"  { [Z.U]::ShowWindow($handle, 9) | Out-Null; [Z.U]::MoveWindow($handle, $X, $Y, $W, $H, $true) | Out-Null; [Z.U]::SetForegroundWindow($handle) | Out-Null; "moved $n" }
    "min"   { [Z.U]::ShowWindow($handle, 6) | Out-Null; "minimized $n" }
    "front" { [Z.U]::ShowWindow($handle, 9) | Out-Null; [Z.U]::SetForegroundWindow($handle) | Out-Null; "front $n" }
  }
}
