# Refloww Rescue USB (rf-pcdiag-v4 — generic, one ISO for every shop)

Shops **do not build anything**. Refloww builds `ReflowwRescue.iso` once (per agent version) and publishes it; a shop downloads it from PC Diagnostics → Downloads & setup and writes it to a USB stick with Rufus (or drops it on a Ventoy stick). At boot the stick asks for the 6-digit code from the ticket; the agent asks `refloww.app/api/pcdiag/resolve` which shop owns that code and pairs there. Nothing shop-specific is on the stick.

## Building the ISO (Refloww, not shops)
Either on a Windows PC with the ADK + WinPE add-on:
```
.\Make-ReflowwRescueUSB.ps1 -Agent C:\dl\ReflowwPcAgent.exe        # → out\ReflowwRescue.iso
```
or with the included GitHub Actions workflow (`.github/workflows/rescue-iso.yml`): installs the ADK via chocolatey on a Windows runner, builds, attaches the ISO + SHA-256 to a release. Then put the ISO at `public/downloads/ReflowwRescue.iso` on the platform or host it at refloww.io/bench and set the link in Settings (the tools page checks both).

Optional per-shop pin: `-Shop yourshop.refloww.app` bakes the host in and skips the resolver (for a shop on a custom domain the resolver still works — it returns whatever host the session was started on).

## Agent requirements (source, ReflowwPcAgent)
- read `agent.json` next to the exe: `cli`, `env`, `resolver` (default `refloww.app`), optional `shop`
- `--cli` with no `--shop` and no `shop` in agent.json: prompt for the code first, `GET https://{resolver}/api/pcdiag/resolve?code=123456` → `{ok:true, host:"shop.refloww.app"}`; on `ok:false` (`unknown` / `ambiguous` / `throttled`) prompt for the shop address as before
- send `env` in the pair payload
- Windows PE has no `Get-Volume`-less quirks for PowerShell 5.1 once WinPE-PowerShell + StorageWMI are in the image (the script adds them)

## Limits
- Wi-Fi in PE: unreliable; Ethernet or a USB-Ethernet adapter. BitLocker drives: unlock from free typing (manager PIN). Very new laptops may need a storage/NIC driver injected (`Add-WindowsDriver` before the dismount). Apple Silicon can't boot PE.
