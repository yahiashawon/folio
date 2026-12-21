# Helper functions for exercising Folio during manual verification (PowerShell 5+).
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

if (-not ('FolioNative' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class FolioNative {
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT r, int size);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);
    [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    public static RECT Bounds(IntPtr h) { RECT r; DwmGetWindowAttribute(h, 9, out r, Marshal.SizeOf(typeof(RECT))); return r; }
}
'@
}

if (-not ('FolioFocus' -as [type])) {
    Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class FolioFocus {
 [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
 [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
 [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
 [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint a, uint b, bool attach);
 [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
 [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr h);
 [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
 [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
 [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
 public static bool Activate(IntPtr h) {
   if (IsIconic(h)) ShowWindow(h, 9);
   IntPtr fg = GetForegroundWindow(); uint pid; uint fgThread = GetWindowThreadProcessId(fg, out pid); uint me = GetCurrentThreadId();
   keybd_event(0x12, 0, 0, UIntPtr.Zero); keybd_event(0x12, 0, 2, UIntPtr.Zero);
   AttachThreadInput(me, fgThread, true);
   ShowWindow(h, 5); BringWindowToTop(h); SetForegroundWindow(h);
   AttachThreadInput(me, fgThread, false);
   return GetForegroundWindow() == h;
 }
}
'@
}

function Scroll-Folio {
    param($Process, [int]$Notches, [int]$X = 960, [int]$Y = 540, [switch]$Ctrl)
    Focus-Folio $Process
    $r = [FolioNative]::Bounds($Process.MainWindowHandle)
    [FolioNative]::SetCursorPos($r.L + $X, $r.T + $Y) | Out-Null
    Start-Sleep -Milliseconds 60
    for ($i = 0; $i -lt [Math]::Abs($Notches); $i++) {
        if ($Ctrl) { [FolioNative]::keybd_event(0x11, 0, 0, [UIntPtr]::Zero) }
        $delta = if ($Notches -gt 0) { 120 } else { -120 }
        $dw = [BitConverter]::ToUInt32([BitConverter]::GetBytes([int]$delta), 0)
        [FolioNative]::mouse_event(0x0800, 0, 0, $dw, [UIntPtr]::Zero)
        if ($Ctrl) { [FolioNative]::keybd_event(0x11, 0, 2, [UIntPtr]::Zero) }
        Start-Sleep -Milliseconds 110
    }
    Start-Sleep -Milliseconds 350
}

function Start-Folio {
    param([string[]]$Files = @())
    $env:DOTNET_ROOT = "$env:USERPROFILE\.dotnet"
    $env:Path = "$env:USERPROFILE\.dotnet;$env:Path"
    $exe = Join-Path $PSScriptRoot '..\src\PdfReader.App\bin\Debug\net10.0-windows\Folio.exe'
    $quoted = $Files | ForEach-Object { '"' + $_ + '"' }
    $argLine = ($quoted -join ' ')
    if ($argLine) { $p = Start-Process -FilePath $exe -ArgumentList $argLine -PassThru }
    else { $p = Start-Process -FilePath $exe -PassThru }
    for ($i = 0; $i -lt 60; $i++) {
        Start-Sleep -Milliseconds 250
        $p.Refresh()
        if ($p.HasExited) { throw "Folio exited with $($p.ExitCode)" }
        if ($p.MainWindowHandle -ne [IntPtr]::Zero) { break }
    }
    return $p
}

function Focus-Folio {
    param($Process)
    $Process.Refresh()
    [FolioFocus]::Activate($Process.MainWindowHandle) | Out-Null
    Start-Sleep -Milliseconds 300
}

function Move-FolioWindow {
    param($Process, [int]$X = 60, [int]$Y = 40, [int]$W = 1500, [int]$H = 920)
    [FolioNative]::SetWindowPos($Process.MainWindowHandle, [IntPtr]::Zero, $X, $Y, $W, $H, 0x0040) | Out-Null
    Start-Sleep -Milliseconds 350
}

function Save-FolioShot {
    param($Process, [string]$Path, [switch]$FullScreen)
    Focus-Folio $Process
    Start-Sleep -Milliseconds 200
    if ($FullScreen) {
        $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
        $r = New-Object FolioNative+RECT
        $r.L = 0; $r.T = 0; $r.R = $b.Width; $r.B = $b.Height
    } else {
        $r = [FolioNative]::Bounds($Process.MainWindowHandle)
    }
    $w = $r.R - $r.L; $h = $r.B - $r.T
    $bmp = New-Object System.Drawing.Bitmap $w, $h
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($r.L, $r.T, 0, 0, (New-Object System.Drawing.Size $w, $h))
    $bmp.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    return $Path
}

function Click-Folio {
    param($Process, [int]$X, [int]$Y, [ValidateSet('Left','Right','Double')] [string]$Button = 'Left')
    Focus-Folio $Process
    $r = [FolioNative]::Bounds($Process.MainWindowHandle)
    [FolioNative]::SetCursorPos($r.L + $X, $r.T + $Y) | Out-Null
    Start-Sleep -Milliseconds 80
    if ($Button -eq 'Right') {
        [FolioNative]::mouse_event(8, 0, 0, 0, [UIntPtr]::Zero)
        Start-Sleep -Milliseconds 40
        [FolioNative]::mouse_event(16, 0, 0, 0, [UIntPtr]::Zero)
    } elseif ($Button -eq 'Double') {
        [FolioNative]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero); [FolioNative]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
        Start-Sleep -Milliseconds 70
        [FolioNative]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero); [FolioNative]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
    } else {
        [FolioNative]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
        Start-Sleep -Milliseconds 40
        [FolioNative]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
    }
    Start-Sleep -Milliseconds 200
}

function MoveMouse-Folio {
    param($Process, [int]$X, [int]$Y)
    $r = [FolioNative]::Bounds($Process.MainWindowHandle)
    [FolioNative]::SetCursorPos($r.L + $X, $r.T + $Y) | Out-Null
}

function Drag-Folio {
    param($Process, [int]$X1, [int]$Y1, [int]$X2, [int]$Y2, [int]$Steps = 12)
    Focus-Folio $Process
    $r = [FolioNative]::Bounds($Process.MainWindowHandle)
    [FolioNative]::SetCursorPos($r.L + $X1, $r.T + $Y1) | Out-Null
    Start-Sleep -Milliseconds 80
    [FolioNative]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
    for ($i = 1; $i -le $Steps; $i++) {
        Start-Sleep -Milliseconds 18
        [FolioNative]::SetCursorPos($r.L + [int]($X1 + ($X2 - $X1) * $i / $Steps), $r.T + [int]($Y1 + ($Y2 - $Y1) * $i / $Steps)) | Out-Null
    }
    Start-Sleep -Milliseconds 60
    [FolioNative]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 250
}

function Send-FolioKeys {
    param($Process, [string]$Keys, [int]$DelayMs = 250)
    Focus-Folio $Process
    [System.Windows.Forms.SendKeys]::SendWait($Keys)
    Start-Sleep -Milliseconds $DelayMs
}

function Click-FolioRaw {
    # Like Click-Folio, but without activating the window first (activation sends Alt, which closes popups).
    param($Process, [int]$X, [int]$Y, [ValidateSet('Left','Right','Double')] [string]$Button = 'Left')
    $r = [FolioNative]::Bounds($Process.MainWindowHandle)
    [FolioNative]::SetCursorPos($r.L + $X, $r.T + $Y) | Out-Null
    Start-Sleep -Milliseconds 80
    if ($Button -eq 'Right') {
        [FolioNative]::mouse_event(8, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 40; [FolioNative]::mouse_event(16, 0, 0, 0, [UIntPtr]::Zero)
    } elseif ($Button -eq 'Double') {
        [FolioNative]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero); [FolioNative]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 70
        [FolioNative]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero); [FolioNative]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
    } else {
        [FolioNative]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 40; [FolioNative]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
    }
    Start-Sleep -Milliseconds 200
}

function Save-FolioShotRaw {
    # Captures the window area as-is on screen, including popups, without activating the window.
    param($Process, [string]$Path)
    $r = [FolioNative]::Bounds($Process.MainWindowHandle)
    $w = $r.R - $r.L; $h = $r.B - $r.T
    $bmp = New-Object System.Drawing.Bitmap $w, $h
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($r.L, $r.T, 0, 0, (New-Object System.Drawing.Size $w, $h))
    $bmp.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    return $Path
}

function Send-FolioText {
    param($Process, [string]$Text, [int]$DelayMs = 250)
    Focus-Folio $Process
    Set-Clipboard -Value $Text
    Start-Sleep -Milliseconds 100
    [System.Windows.Forms.SendKeys]::SendWait('^v')
    Start-Sleep -Milliseconds $DelayMs
}
