$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, WindowsBase
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class UgcTestWindow {
    [DllImport("user32.dll")] public static extern bool ShowWindowAsync(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint x, uint y, uint data, UIntPtr extra);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hwnd, uint msg, UIntPtr wParam, IntPtr lParam);
}
'@

$directory = Join-Path $env:RUNNER_TEMP ('ugc-continuity-' + [guid]::NewGuid().ToString('N'))
$profile = Join-Path $directory 'profile'
New-Item -Force -ItemType Directory $profile | Out-Null
$exe = Join-Path $directory 'RobloxPriceTracker.exe'
$metrics = Join-Path $profile 'logs\scan-metrics.jsonl'
$appLog = Join-Path $profile 'logs\app.log'
$expectedHash = 'c2ab5927b8cdfa7a9a99a05b60b16d191daa6174d170ecb6c1e7956485f4cac5'
Invoke-WebRequest -UseBasicParsing -Uri 'https://github.com/3AYZE/Roblox-Price-Tracker/releases/download/latest/RobloxPriceTracker.exe' -OutFile $exe -TimeoutSec 40
if ((Get-FileHash $exe -Algorithm SHA256).Hash.ToLowerInvariant() -ne $expectedHash) {
    throw 'The stable download did not match the exact v0.16.2 release hash.'
}
Write-Host "Verified exact published v0.16.2: $expectedHash"
$dist = Join-Path (Split-Path $PSScriptRoot -Parent) "dist"
New-Item -ItemType Directory -Path $dist -Force | Out-Null
Copy-Item $exe (Join-Path $dist "RobloxPriceTracker.exe")

@{
    AutoUpdateEnabled = $false
    StartMonitoringOnLaunch = $false
    StartWithWindows = $false
    StartMinimizedToTray = $false
    MinimizeToTrayOnClose = $true
} | ConvertTo-Json | Set-Content (Join-Path $profile 'app-settings.json') -Encoding UTF8

function Wait-For([string]$Label, [int]$Seconds, [scriptblock]$Check) {
    $deadline = [DateTimeOffset]::UtcNow.AddSeconds($Seconds)
    do {
        $proc.Refresh()
        if ($proc.HasExited) { throw "Released EXE exited ($($proc.ExitCode)) during $Label" }
        $found = & $Check
        if ($found) { return $found }
        Start-Sleep -Milliseconds 350
    } while ([DateTimeOffset]::UtcNow -lt $deadline)
    throw "Timed out waiting for $Label"
}

function Find-Control([string]$Id) {
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
    $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $Id))
}

function Select-Tab([string]$Id, [string]$Label) {
    $button = Wait-For "$Label radio button" 20 { Find-Control $Id }
    $selection = $button.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
    $selection.Select()
    Start-Sleep -Milliseconds 500
    $active = $selection.Current.IsSelected
    $grid = Find-Control 'WatchlistGrid'
    Write-Host "Navigation UIA $Label selected=$active watchlist grid visible=$($null -ne $grid -and -not $grid.Current.IsOffscreen)"
    if (-not $active -or ($Id -eq 'WatchlistNav' -and ($null -eq $grid -or $grid.Current.IsOffscreen))) {
        $rectangle = $button.Current.BoundingRectangle
        if ($rectangle.IsEmpty) { throw "Cannot click ${Label}: no screen bounds" }
        $null = [UgcTestWindow]::SetForegroundWindow($handle)
        $null = [UgcTestWindow]::SetCursorPos([int]($rectangle.Left + $rectangle.Width / 2), [int]($rectangle.Top + $rectangle.Height / 2))
        [UgcTestWindow]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
        [UgcTestWindow]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
    }
    $null = Wait-For "$Label selected" 15 { $selection.Current.IsSelected }
}

function Wait-NewScan([string]$Phase, [datetimeoffset]$Since, [scriptblock]$StillInState) {
    $row = Wait-For "$Phase / next full UGC scan" 360 {
        if (-not (& $StillInState)) { throw "Window unexpectedly left the $Phase state." }
        if (Test-Path $metrics) {
            foreach ($line in (Get-Content $metrics -ErrorAction SilentlyContinue)) {
                if ([string]::IsNullOrWhiteSpace($line)) { continue }
                try { $data = $line | ConvertFrom-Json -ErrorAction Stop } catch { continue }
                if ($data.Stage -ne 'ugc-full') { continue }
                $end = [datetimeoffset]::Parse($data.TimestampUtc)
                $start = $end.AddMilliseconds(-[double]$data.DurationMs)
                if ($start -ge $Since) { $data; break }
            }
        }
    }
    Write-Host "OBSERVED $Phase | scan finished=$($row.TimestampUtc) | outcome=$($row.Outcome) | duration=$($row.DurationMs) ms"
    $row
}

$priorDirectory = $env:RPT_DATA_DIR
$proc = $null
try {
    $env:RPT_DATA_DIR = $profile
    $launch = [DateTimeOffset]::UtcNow
    $proc = Start-Process -FilePath $exe -WorkingDirectory $directory -PassThru
    $handle = Wait-For 'visible main window' 30 {
        if ($proc.MainWindowHandle -ne [IntPtr]::Zero -and $proc.MainWindowTitle -like '*Roblox Price Tracker*') {
            $proc.MainWindowHandle
        }
    }
    $initialTab = Wait-For 'UGC Limiteds selected at startup' 20 {
        $button = Find-Control 'DashboardNav'
        if ($button -and $button.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected) { $button }
    }
    $a = Wait-NewScan 'UGC page visible' $launch { [UgcTestWindow]::IsWindowVisible($handle) -and -not [UgcTestWindow]::IsIconic($handle) }

    Select-Tab 'WatchlistNav' 'My Items'
    $null = Wait-For 'My Items grid visible' 15 {
        $grid = Find-Control 'WatchlistGrid'
        $null -ne $grid -and -not $grid.Current.IsOffscreen
    }
    $b = Wait-NewScan 'My Items selected' ([DateTimeOffset]::UtcNow) {
        $grid = Find-Control 'WatchlistGrid'
        $null -ne $grid -and -not $grid.Current.IsOffscreen
    }

    $null = [UgcTestWindow]::ShowWindowAsync($handle, 6)
    $null = Wait-For 'window minimized' 10 { [UgcTestWindow]::IsIconic($handle) }
    $c = Wait-NewScan 'Window minimized' ([DateTimeOffset]::UtcNow) { [UgcTestWindow]::IsIconic($handle) }

    $null = [UgcTestWindow]::ShowWindowAsync($handle, 9)
    $null = Wait-For 'window restored' 10 { [UgcTestWindow]::IsWindowVisible($handle) -and -not [UgcTestWindow]::IsIconic($handle) }
    Select-Tab 'DashboardNav' 'UGC Limiteds'
    Write-Host 'PASS Returned to the UGC page after minimizing.'

    $null = [UgcTestWindow]::PostMessage($handle, 0x10, [UIntPtr]::Zero, [IntPtr]::Zero)
    $null = Wait-For 'window hidden in tray' 10 { -not [UgcTestWindow]::IsWindowVisible($handle) }
    $d = Wait-NewScan 'Window hidden in tray' ([DateTimeOffset]::UtcNow) { -not [UgcTestWindow]::IsWindowVisible($handle) }

    $bad = @(@($a,$b,$c,$d) | Where-Object { $_.Outcome -ne 'success' })
    Write-Host 'PASS Published v0.16.2 made a distinct scan attempt in all four window states.'
    Write-Host ("PROVIDER full scans completed without throwing: {0}/4" -f (4 - $bad.Count))
}
finally {
    $env:RPT_DATA_DIR = $priorDirectory
    if (Test-Path $appLog) {
        Write-Host 'Roblox discovery evidence:'
        Get-Content $appLog | Select-String 'resilient momentum discovery|UGC Hunter refresh failed|HTTP 429|retained recovery snapshot' | Select-Object -Last 25 | ForEach-Object { Write-Host "$_" }
    }
    if ($null -ne $proc) {
        if (-not $proc.HasExited) { Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue }
        $proc.Dispose()
    }
}
