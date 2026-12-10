<#
  Make-ReflowwRescueUSB.ps1 — builds the Refloww Rescue boot USB (Windows PE + the Refloww PC Agent in console mode).
  rf-pcdiag-v2 (v4: generic, dism.exe) · run on a Windows 10/11 PC as Administrator.

  Needs once:  Windows ADK  +  "Windows PE add-on for the ADK"  (both free from Microsoft; install with defaults)
               https://learn.microsoft.com/windows-hardware/get-started/adk-install
  Needs:       ReflowwPcAgent.exe (the same portable exe the shop uses)
  Optional:    smartctl.exe in a tools\ folder next to this script  → the "smartctl" command works offline too
               a Windows install.wim/esd copied to the USB's \sources\ → the offline DISM repair has a source

  Usage (GENERIC — one ISO for every shop; Refloww builds it, shops just write it to a stick):
    .\Make-ReflowwRescueUSB.ps1 -Agent C:\path\ReflowwPcAgent.exe
    (adds -Usb E: to also write a stick; -Shop host only to pin the stick to one shop)

  What the USB does: boots to Windows PE (UEFI + legacy), brings up networking (Ethernet, or Wi-Fi where PE has a driver),
  then starts the Refloww PC Agent in console mode. The tech types the 6-digit code from the ticket; the agent asks
  refloww.app which shop the code belongs to (rf-pcdiag-v4 /api/pcdiag/resolve) and pairs there. No per-shop build.
#>
param(
    [Parameter(Mandatory = $true)][string]$Agent,
    [string]$Shop = '',
    [string]$Resolver = 'refloww.app',
    [string]$Usb = '',
    [ValidateSet('amd64', 'arm64')][string]$Arch = 'amd64',
    [string]$Out = (Join-Path $PSScriptRoot 'out')
)
$ErrorActionPreference = 'Stop'
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Run this from an elevated (Administrator) PowerShell.' }
if (-not (Test-Path $Agent)) { throw "Agent not found: $Agent" }

$adk = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\Assessment and Deployment Kit'
$peRoot = Join-Path $adk "Windows Preinstallation Environment\$Arch"
$ocs = Join-Path $peRoot 'WinPE_OCs'
$dandi = Join-Path $adk 'Deployment Tools\DandISetEnv.bat'
if (-not (Test-Path $ocs)) { throw "Windows PE add-on not found at $peRoot - install the ADK and the WinPE add-on first." }

# absolute paths everywhere: DISM refuses relative ones ("The parameter is incorrect")
New-Item $Out -ItemType Directory -Force | Out-Null
$Out = (Resolve-Path $Out).Path
$Agent = (Resolve-Path $Agent).Path
$work = Join-Path $Out 'pe'
if (Test-Path $work) { Remove-Item $work -Recurse -Force }

function Run-Tool([string]$cmdline) {
    # run a Deployment Tools command inside the ADK environment and fail loudly if it fails
    cmd /c "`"$dandi`" >nul && $cmdline"
    if ($LASTEXITCODE -ne 0) { throw "Command failed ($LASTEXITCODE): $cmdline" }
}

Write-Host "== copype $Arch -> $work" -ForegroundColor Cyan
Run-Tool "copype $Arch `"$work`""
$mount = Join-Path $work 'mount'
$wim = Join-Path $work 'media\sources\boot.wim'
if (-not (Test-Path $wim)) { throw "copype did not produce $wim" }
New-Item $mount -ItemType Directory -Force | Out-Null

Write-Host "== mounting boot.wim at $mount" -ForegroundColor Cyan
Run-Tool "dism /Mount-Image /ImageFile:`"$wim`" /Index:1 /MountDir:`"$mount`""
$mounted = $true
try {
    # .NET apps and PowerShell inside PE need these optional components, in this order (each with its language pack)
    $comps = 'WinPE-WMI', 'WinPE-NetFx', 'WinPE-Scripting', 'WinPE-PowerShell', 'WinPE-StorageWMI', 'WinPE-DismCmdlets', 'WinPE-SecureStartup', 'WinPE-EnhancedStorage', 'WinPE-WDS-Tools', 'WinPE-Dot3Svc', 'WinPE-PlatformId'
    foreach ($c in $comps) {
        $cab = Join-Path $ocs "$c.cab"; $lang = Join-Path $ocs "en-us\${c}_en-us.cab"
        if (Test-Path $cab) {
            Write-Host "   + $c"
            Run-Tool "dism /Image:`"$mount`" /Add-Package /PackagePath:`"$cab`" >nul"
            if (Test-Path $lang) { Run-Tool "dism /Image:`"$mount`" /Add-Package /PackagePath:`"$lang`" >nul" }
        }
    }
    # bigger scratch space: the agent + PowerShell + DISM want room
    Run-Tool "dism /Image:`"$mount`" /Set-ScratchSpace:512 >nul"

    Write-Host '== adding the Refloww PC Agent' -ForegroundColor Cyan
    $dst = Join-Path $mount 'Refloww'
    New-Item $dst -ItemType Directory -Force | Out-Null
    Copy-Item $Agent (Join-Path $dst 'ReflowwPcAgent.exe')
    $tools = Join-Path $PSScriptRoot 'tools'
    if (Test-Path $tools) { Copy-Item $tools (Join-Path $dst 'tools') -Recurse -Force }
    # the agent reads agent.json next to the exe: shop host preset so the tech only types the code
    $cfg = @{ cli = $true; env = 'winpe'; resolver = $Resolver }; if ($Shop) { $cfg.shop = $Shop }
    $cfg | ConvertTo-Json | Set-Content (Join-Path $dst 'agent.json') -Encoding ASCII

    # startnet.cmd: init PE (drivers, network), set the clock from the firmware, then run the agent in console mode
    $ping = if ($Shop) { $Shop } else { $Resolver }
    $startnet = @"
@echo off
wpeinit
title Refloww Rescue
echo.
echo   =====================================================
echo    Refloww Rescue
echo   =====================================================
echo.
echo   Waiting for the network (plug in Ethernet if nothing happens)...
:net
ping -n 2 $ping >nul 2>&1 && goto ok
timeout /t 3 >nul
goto net
:ok
echo   Online. Type the 6-digit code from the ticket when asked.
echo.
set RF_TOOLS=X:\Refloww\tools
:agent
X:\Refloww\ReflowwPcAgent.exe --cli$(if ($Shop) { " --shop $Shop" })
echo.
echo   Agent closed. Press any key to start it again, or close this window to reboot.
pause >nul
goto agent
"@
    Set-Content (Join-Path $mount 'Windows\System32\startnet.cmd') $startnet -Encoding ASCII
    Write-Host '== saving boot.wim' -ForegroundColor Cyan
    Run-Tool "dism /Unmount-Image /MountDir:`"$mount`" /Commit >nul"
    $mounted = $false
} finally {
    if ($mounted) { Write-Host '!! build failed - discarding the mounted image' -ForegroundColor Yellow; cmd /c "`"$dandi`" >nul && dism /Unmount-Image /MountDir:`"$mount`" /Discard >nul" }
}

$iso = Join-Path $Out 'ReflowwRescue.iso'
Write-Host "== ISO -> $iso" -ForegroundColor Cyan
Run-Tool "MakeWinPEMedia /ISO /f `"$work`" `"$iso`""
if (-not (Test-Path $iso)) { throw "MakeWinPEMedia did not produce $iso" }

if ($Usb) {
    Write-Host "== writing the USB at $Usb (it will be ERASED)" -ForegroundColor Yellow
    Run-Tool "MakeWinPEMedia /UFD /f `"$work`" $Usb"
    Write-Host "Done. Boot the customer PC from $Usb (UEFI or legacy)." -ForegroundColor Green
} else {
    Write-Host "Done. Write $iso to a USB with Rufus (GPT/UEFI, or MBR for old BIOS PCs), or drop it on a Ventoy stick." -ForegroundColor Green
}
