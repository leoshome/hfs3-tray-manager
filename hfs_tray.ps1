Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

# Single-instance check to avoid duplicate tray icons
$createdNew = $false
$mutex = New-Object System.Threading.Mutex($true, "Local\HFS_Tray_Manager_Mutex", [ref]$createdNew)
if (-not $createdNew) {
    exit 0
}

$scriptDir = $PSScriptRoot
$hfsExe = Join-Path $scriptDir "hfs.exe"
$configPath = Join-Path $scriptDir "config.yaml"
$startupFolder = [Environment]::GetFolderPath("Startup")
$shortcutPath = Join-Path $startupFolder "HFS Tray.lnk"
$ps1Path = Join-Path $scriptDir "hfs_tray.ps1"

function Get-HfsConfig {
    $cfg = @{
        Port       = $null
        HttpsPort  = $null
        ForceHttps = $false
    }
    if (Test-Path $configPath) {
        foreach ($line in Get-Content -Path $configPath -ErrorAction SilentlyContinue) {
            if ($line -match '^\s*port\s*:\s*(-?\d+)') {
                $cfg.Port = [int]$Matches[1]
            } elseif ($line -match '^\s*https_port\s*:\s*(-?\d+)') {
                $cfg.HttpsPort = [int]$Matches[1]
            } elseif ($line -match '^\s*force_https\s*:\s*(true|false)') {
                $cfg.ForceHttps = ($Matches[1].ToLower() -eq "true")
            }
        }
    }
    return $cfg
}

function Test-HfsRunning {
    return $null -ne (Get-Process -Name "hfs" -ErrorAction SilentlyContinue)
}

function Get-HfsListeningPorts {
    $procs = Get-Process -Name "hfs" -ErrorAction SilentlyContinue
    if (-not $procs) {
        return @()
    }
    $hfsPids = @($procs | ForEach-Object { $_.Id })
    $ports = Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue |
        Where-Object { ($hfsPids -contains $_.OwningProcess) -and ($_.LocalPort -gt 0) } |
        Select-Object -ExpandProperty LocalPort -Unique |
        Sort-Object
    return @($ports)
}

function Wait-HfsListeningPorts {
    param([int]$MaxWaitMs = 1500)
    $elapsed = 0
    while ($elapsed -lt $MaxWaitMs) {
        if (-not (Test-HfsRunning)) {
            return
        }
        if ((Get-HfsListeningPorts).Count -gt 0) {
            return
        }
        Start-Sleep -Milliseconds 150
        $elapsed += 150
    }
}

function Get-ActiveEndpoints {
    $running = Test-HfsRunning
    $cfg = Get-HfsConfig
    $endpoints = @()

    if ($running) {
        $listeningPorts = Get-HfsListeningPorts
        foreach ($p in $listeningPorts) {
            if ($null -ne $cfg.HttpsPort) {
                $isHttps = ($p -eq $cfg.HttpsPort)
            } else {
                $isHttps = ($p -eq 443 -and ($null -eq $cfg.Port -or $cfg.Port -ne 443))
            }
            $scheme = if ($isHttps) { "https" } else { "http" }
            $label = if ($isHttps) { "HTTPS $p" } else { "HTTP $p" }
            $endpoints += [PSCustomObject]@{
                IsHttps     = $isHttps
                Port        = $p
                Label       = $label
                AdminUrl    = "${scheme}://localhost:${p}/~/admin/"
                FrontendUrl = "${scheme}://localhost:${p}"
            }
        }
    }

    if ($endpoints.Count -eq 0) {
        if ($null -eq $cfg.Port -or $cfg.Port -gt 0) {
            $p = if ($null -ne $cfg.Port) { $cfg.Port } else { 80 }
            $endpoints += [PSCustomObject]@{
                IsHttps     = $false
                Port        = $p
                Label       = "HTTP $p"
                AdminUrl    = "http://localhost:${p}/~/admin/"
                FrontendUrl = "http://localhost:${p}"
            }
        }
        if ($null -ne $cfg.HttpsPort -and $cfg.HttpsPort -gt 0) {
            $p = $cfg.HttpsPort
            $endpoints += [PSCustomObject]@{
                IsHttps     = $true
                Port        = $p
                Label       = "HTTPS $p"
                AdminUrl    = "https://localhost:${p}/~/admin/"
                FrontendUrl = "https://localhost:${p}"
            }
        }
        if ($endpoints.Count -eq 0) {
            $endpoints += [PSCustomObject]@{
                IsHttps     = $false
                Port        = 80
                Label       = "HTTP 80"
                AdminUrl    = "http://localhost:80/~/admin/"
                FrontendUrl = "http://localhost:80"
            }
        }
    }

    $sorted = $endpoints | Sort-Object @{ Expression = {
        if ($cfg.ForceHttps) { if ($_.IsHttps) { 0 } else { 1 } }
        else { if ($_.IsHttps) { 1 } else { 0 } }
    }}, Port

    return @($sorted)
}

function Start-HfsServer {
    if (-not (Test-HfsRunning)) {
        if (Test-Path $hfsExe) {
            Start-Process -FilePath $hfsExe -ArgumentList "--open_browser_at_start false" -WorkingDirectory $scriptDir -WindowStyle Hidden
        } else {
            [System.Windows.Forms.MessageBox]::Show("hfs.exe not found: $hfsExe", "HFS Tray Manager", "OK", "Error") | Out-Null
        }
    }
}

function Stop-HfsServer {
    Get-Process -Name "hfs" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
}

$script:dynamicEndpointItems = New-Object System.Collections.Generic.List[System.Windows.Forms.ToolStripItem]
$script:lastEndpointSignature = ""

function Rebuild-EndpointMenuItems {
    param([array]$Endpoints)

    $sigParts = @($Endpoints | ForEach-Object { "$(if ($_.IsHttps) { 'S' } else { 'H' }):$($_.Port)" })
    $signature = $sigParts -join "|"
    if ($signature -eq $script:lastEndpointSignature) {
        return
    }
    $script:lastEndpointSignature = $signature

    foreach ($item in $script:dynamicEndpointItems) {
        $menu.Items.Remove($item)
        $item.Dispose()
    }
    $script:dynamicEndpointItems.Clear()

    $insertIndex = $menu.Items.IndexOf($endpointsStartSep) + 1

    foreach ($ep in $Endpoints) {
        $adminItem = New-Object System.Windows.Forms.ToolStripMenuItem("Open Admin ($($ep.Label))")
        $adminItem.Tag = $ep.AdminUrl
        $adminItem.Add_Click({ param($s, $e) Start-Process $s.Tag })
        $menu.Items.Insert($insertIndex++, $adminItem)
        $script:dynamicEndpointItems.Add($adminItem)
    }

    $midSep = New-Object System.Windows.Forms.ToolStripSeparator
    $menu.Items.Insert($insertIndex++, $midSep)
    $script:dynamicEndpointItems.Add($midSep)

    foreach ($ep in $Endpoints) {
        $frontendItem = New-Object System.Windows.Forms.ToolStripMenuItem("Open Frontend ($($ep.Label))")
        $frontendItem.Tag = $ep.FrontendUrl
        $frontendItem.Add_Click({ param($s, $e) Start-Process $s.Tag })
        $menu.Items.Insert($insertIndex++, $frontendItem)
        $script:dynamicEndpointItems.Add($frontendItem)
    }
}

function Update-TrayState {
    param([bool]$ForceMenuRebuild = $false)

    $running = Test-HfsRunning
    $endpoints = Get-ActiveEndpoints

    if ($running) {
        $summary = ($endpoints | ForEach-Object { $_.Label }) -join ", "
        $trayText = "HFS Tray ($summary)"
        if ($trayText.Length -gt 63) {
            $trayText = $trayText.Substring(0, 60) + "..."
        }
        $notifyIcon.Text = $trayText
        $statusItem.Text = "Status: Running ($summary)"
        $startItem.Enabled = $false
        $stopItem.Enabled = $true
    } else {
        $notifyIcon.Text = "HFS Tray Manager (Stopped)"
        $statusItem.Text = "Status: Stopped"
        $startItem.Enabled = $true
        $stopItem.Enabled = $false
    }

    if ($ForceMenuRebuild -or (-not $menu.Visible)) {
        Rebuild-EndpointMenuItems -Endpoints $endpoints
    }

    $startupItem.Checked = (Test-Path $shortcutPath)
}

# Create system tray icon
$notifyIcon = New-Object System.Windows.Forms.NotifyIcon
if (Test-Path $hfsExe) {
    $notifyIcon.Icon = [System.Drawing.Icon]::ExtractAssociatedIcon($hfsExe)
} else {
    $notifyIcon.Icon = [System.Drawing.SystemIcons]::Application
}
$notifyIcon.Visible = $true

# Create context menu
$menu = New-Object System.Windows.Forms.ContextMenuStrip

$titleItem = New-Object System.Windows.Forms.ToolStripMenuItem("HFS Tray Manager")
$titleItem.Enabled = $false
$titleItem.Font = New-Object System.Drawing.Font($menu.Font, [System.Drawing.FontStyle]::Bold)

$statusItem = New-Object System.Windows.Forms.ToolStripMenuItem
$statusItem.Enabled = $false

$startItem = New-Object System.Windows.Forms.ToolStripMenuItem("Start HFS")
$startItem.Add_Click({
    Start-HfsServer
    Wait-HfsListeningPorts -MaxWaitMs 1500
    Update-TrayState -ForceMenuRebuild $true
})

$stopItem = New-Object System.Windows.Forms.ToolStripMenuItem("Stop HFS")
$stopItem.Add_Click({
    Stop-HfsServer
    Start-Sleep -Milliseconds 300
    Update-TrayState -ForceMenuRebuild $true
})

$endpointsStartSep = New-Object System.Windows.Forms.ToolStripSeparator

$startupItem = New-Object System.Windows.Forms.ToolStripMenuItem("Run at Startup")
$startupItem.Add_Click({
    if (Test-Path $shortcutPath) {
        Remove-Item $shortcutPath -Force -ErrorAction SilentlyContinue
    } else {
        $ws = New-Object -ComObject WScript.Shell
        $sc = $ws.CreateShortcut($shortcutPath)
        $sc.TargetPath = "powershell.exe"
        $sc.Arguments = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$ps1Path`""
        $sc.WindowStyle = 7
        $sc.WorkingDirectory = $scriptDir
        if (Test-Path $hfsExe) {
            $sc.IconLocation = "$hfsExe,0"
        }
        $sc.Save()
    }
    Update-TrayState
})

$exitOnlyItem = New-Object System.Windows.Forms.ToolStripMenuItem("Exit Tray Only")
$exitOnlyItem.Add_Click({
    $timer.Stop()
    $notifyIcon.Visible = $false
    $notifyIcon.Dispose()
    [System.Windows.Forms.Application]::Exit()
})

$exitAllItem = New-Object System.Windows.Forms.ToolStripMenuItem("Stop HFS and Exit")
$exitAllItem.Add_Click({
    Stop-HfsServer
    $timer.Stop()
    $notifyIcon.Visible = $false
    $notifyIcon.Dispose()
    [System.Windows.Forms.Application]::Exit()
})

[void]$menu.Items.Add($titleItem)
[void]$menu.Items.Add($statusItem)
[void]$menu.Items.Add((New-Object System.Windows.Forms.ToolStripSeparator))
[void]$menu.Items.Add($startItem)
[void]$menu.Items.Add($stopItem)
[void]$menu.Items.Add($endpointsStartSep)
[void]$menu.Items.Add((New-Object System.Windows.Forms.ToolStripSeparator))
[void]$menu.Items.Add($startupItem)
[void]$menu.Items.Add((New-Object System.Windows.Forms.ToolStripSeparator))
[void]$menu.Items.Add($exitOnlyItem)
[void]$menu.Items.Add($exitAllItem)

$menu.Add_Opening({ Update-TrayState -ForceMenuRebuild $true })
$notifyIcon.ContextMenuStrip = $menu

# Open Admin on double-click
$notifyIcon.Add_DoubleClick({
    $endpoints = Get-ActiveEndpoints
    if ($endpoints.Count -gt 0) {
        Start-Process $endpoints[0].AdminUrl
    }
})

# Refresh status every 3 seconds
$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = 3000
$timer.Add_Tick({ Update-TrayState })
$timer.Start()

# Auto-start HFS on launch if not already running
Start-HfsServer
Wait-HfsListeningPorts -MaxWaitMs 1500
Update-TrayState -ForceMenuRebuild $true

if (Test-HfsRunning) {
    $summary = ((Get-ActiveEndpoints) | ForEach-Object { $_.Label }) -join ", "
    $notifyIcon.ShowBalloonTip(3000, "HFS Tray Manager", "HFS started in background ($summary)", [System.Windows.Forms.ToolTipIcon]::Info)
}

[System.Windows.Forms.Application]::Run()
$mutex.ReleaseMutex()
$mutex.Dispose()
