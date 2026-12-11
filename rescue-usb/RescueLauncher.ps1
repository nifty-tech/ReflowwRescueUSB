# Refloww Rescue - simple window (fallback). startnet.cmd runs this only when the full Refloww window cannot start
# in Windows PE. Same idea: type the 6-digit code from the ticket, the agent finds the shop and connects.
# Needs the WinPE-NetFx + WinPE-PowerShell components (the build script adds them). Exit code 1 = could not show a window.
param([string]$Agent = 'X:\Refloww\ReflowwPcAgent.exe')
try {
    Add-Type -AssemblyName System.Windows.Forms -ErrorAction Stop
    Add-Type -AssemblyName System.Drawing -ErrorAction Stop
} catch { exit 1 }

[System.Windows.Forms.Application]::EnableVisualStyles()
$blue = [System.Drawing.Color]::FromArgb(37, 99, 235)
$form = New-Object System.Windows.Forms.Form
$form.Text = 'Refloww Rescue'; $form.WindowState = 'Maximized'; $form.FormBorderStyle = 'None'
$form.BackColor = [System.Drawing.Color]::FromArgb(244, 245, 247); $form.Font = New-Object System.Drawing.Font('Segoe UI', 11)

$head = New-Object System.Windows.Forms.Label
$head.Text = '  Refloww Rescue'; $head.Dock = 'Top'; $head.Height = 56; $head.TextAlign = 'MiddleLeft'
$head.BackColor = [System.Drawing.Color]::FromArgb(15, 23, 42); $head.ForeColor = [System.Drawing.Color]::White
$head.Font = New-Object System.Drawing.Font('Segoe UI', 15, [System.Drawing.FontStyle]::Bold)

$card = New-Object System.Windows.Forms.Panel
$card.Size = New-Object System.Drawing.Size(520, 560); $card.BackColor = [System.Drawing.Color]::White

$t1 = New-Object System.Windows.Forms.Label
$t1.Text = 'Connect this computer'; $t1.Location = '24,20'; $t1.AutoSize = $true; $t1.Font = New-Object System.Drawing.Font('Segoe UI', 16, [System.Drawing.FontStyle]::Bold)
$t2 = New-Object System.Windows.Forms.Label
$t2.Text = 'Enter the 6-digit code shown on the repair ticket.'; $t2.Location = '26,58'; $t2.AutoSize = $true; $t2.ForeColor = [System.Drawing.Color]::Gray

$code = New-Object System.Windows.Forms.TextBox
$code.Location = '26,96'; $code.Size = New-Object System.Drawing.Size(468, 60); $code.MaxLength = 6; $code.TextAlign = 'Center'
$code.Font = New-Object System.Drawing.Font('Consolas', 30, [System.Drawing.FontStyle]::Bold)

$go = New-Object System.Windows.Forms.Button
$go.Text = 'Connect'; $go.Location = '26,170'; $go.Size = New-Object System.Drawing.Size(468, 46); $go.FlatStyle = 'Flat'
$go.BackColor = $blue; $go.ForeColor = [System.Drawing.Color]::White; $go.Font = New-Object System.Drawing.Font('Segoe UI', 12, [System.Drawing.FontStyle]::Bold)

$status = New-Object System.Windows.Forms.Label
$status.Location = '26,226'; $status.Size = New-Object System.Drawing.Size(468, 24); $status.ForeColor = [System.Drawing.Color]::Gray; $status.Text = 'Not connected.'

$log = New-Object System.Windows.Forms.TextBox
$log.Location = '26,256'; $log.Size = New-Object System.Drawing.Size(468, 280); $log.Multiline = $true; $log.ReadOnly = $true; $log.ScrollBars = 'Vertical'
$log.BackColor = [System.Drawing.Color]::FromArgb(13, 17, 23); $log.ForeColor = [System.Drawing.Color]::Gainsboro; $log.Font = New-Object System.Drawing.Font('Consolas', 9)

$card.Controls.AddRange(@($t1, $t2, $code, $go, $status, $log))

$bar = New-Object System.Windows.Forms.Panel
$bar.Dock = 'Bottom'; $bar.Height = 54; $bar.BackColor = [System.Drawing.Color]::White
$net = New-Object System.Windows.Forms.Label
$net.Location = '20,16'; $net.AutoSize = $true; $net.Text = 'Checking the network...'
function New-BarButton($text, $right) { $b = New-Object System.Windows.Forms.Button; $b.Text = $text; $b.Size = New-Object System.Drawing.Size(150, 34); $b.Anchor = 'Top,Right'; $b.Tag = $right; $b }
$bCmd = New-BarButton 'Command Prompt' 480; $bRe = New-BarButton 'Restart' 320; $bOff = New-BarButton 'Shut down' 160
$bCmd.Add_Click({ Start-Process cmd.exe }); $bRe.Add_Click({ Start-Process wpeutil.exe -ArgumentList 'reboot' }); $bOff.Add_Click({ Start-Process wpeutil.exe -ArgumentList 'shutdown' })
$bar.Controls.AddRange(@($net, $bCmd, $bRe, $bOff))

$form.Controls.Add($card); $form.Controls.Add($bar); $form.Controls.Add($head)
$place = {
    $card.Left = [Math]::Max(0, [int](($form.ClientSize.Width - $card.Width) / 2))
    $card.Top = [Math]::Max(66, [int](($form.ClientSize.Height - $card.Height) / 2))
    foreach ($b in @($bCmd, $bRe, $bOff)) { $b.Left = $bar.Width - [int]$b.Tag - 10; $b.Top = 10 }
}
$form.Add_Shown({ & $place; $code.Focus() }); $form.Add_Resize($place)

$script:proc = $null; $script:outFile = Join-Path $env:TEMP 'rf-agent-out.txt'; $script:pos = 0
function Start-Agent {
    $c = ($code.Text -replace '\D', '')
    if ($c.Length -ne 6) { $status.Text = 'The code is 6 digits.'; $status.ForeColor = [System.Drawing.Color]::Firebrick; return }
    Remove-Item $script:outFile -Force -ErrorAction SilentlyContinue; $script:pos = 0; $log.Clear()
    try { $script:proc = Start-Process -FilePath $Agent -ArgumentList '--cli', '--code', $c -RedirectStandardOutput $script:outFile -WindowStyle Hidden -PassThru }
    catch { $status.Text = 'Could not start the agent: ' + $_.Exception.Message; $status.ForeColor = [System.Drawing.Color]::Firebrick; return }
    $go.Enabled = $false; $code.Enabled = $false; $status.ForeColor = $blue; $status.Text = 'Connecting...'
}
$go.Add_Click({ Start-Agent })
$code.Add_KeyDown({ if ($_.KeyCode -eq 'Enter') { Start-Agent } })

$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = 700
$timer.Add_Tick({
    # network line
    $ip = ''
    try { $ip = ([System.Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces() | Where-Object { $_.OperationalStatus -eq 'Up' -and $_.NetworkInterfaceType -ne 'Loopback' } | ForEach-Object { $_.GetIPProperties().UnicastAddresses } | Where-Object { $_.Address.AddressFamily -eq 'InterNetwork' -and -not $_.Address.ToString().StartsWith('169.254.') } | Select-Object -First 1).Address.ToString() } catch {}
    if ($ip) { $net.Text = 'Network connected - ' + $ip; $net.ForeColor = [System.Drawing.Color]::ForestGreen } else { $net.Text = 'No network - plug in an Ethernet cable'; $net.ForeColor = [System.Drawing.Color]::Firebrick }
    # agent output
    if ($script:proc -and (Test-Path $script:outFile)) {
        try {
            $fs = [System.IO.File]::Open($script:outFile, 'Open', 'Read', 'ReadWrite'); $fs.Position = $script:pos
            $sr = New-Object System.IO.StreamReader($fs, [System.Text.Encoding]::UTF8); $txt = $sr.ReadToEnd(); $script:pos = $fs.Position; $sr.Close(); $fs.Close()
            if ($txt) { $log.AppendText(($txt -replace "(?<!`r)`n", "`r`n")); if ($txt -match 'Connected to') { $status.Text = 'Connected - the shop console is in control. Leave this open.'; $status.ForeColor = [System.Drawing.Color]::ForestGreen } }
        } catch {}
    }
    if ($script:proc -and $script:proc.HasExited) {
        $script:proc = $null; $go.Enabled = $true; $code.Enabled = $true; $code.SelectAll(); $code.Focus()
        if ($status.Text -notmatch '^Connected') { $status.Text = 'Could not connect - check the code and the network, then try again.'; $status.ForeColor = [System.Drawing.Color]::Firebrick } else { $status.Text = 'Session ended.'; $status.ForeColor = [System.Drawing.Color]::Gray }
    }
})
$timer.Start()
$form.Add_FormClosing({ if ($script:proc -and -not $script:proc.HasExited) { try { $script:proc.Kill() } catch {} } })
try { [void]$form.ShowDialog() } catch { exit 1 }
exit 0
