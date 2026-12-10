# Refloww PC Agent

Small Windows app (GUI) that connects a customer PC to a Refloww ticket so staff can run
diagnostics, benchmarks and (manager-approved) commands from the **PC Diagnostics** page.

## Build (on your PC)

1. Install the .NET 8 SDK once: `winget install Microsoft.DotNet.SDK.8`
2. Double-click `build.bat` → `dist\ReflowwPcAgent.exe`
3. Copy `dist\` to the tech USB (add `tools\smartctl.exe` if you want full SMART data).
4. Optional: upload the exe to Refloww as `public/downloads/ReflowwPcAgent.exe` to show a
   "Download agent" link on the pairing screen.

## Use

1. Ticket → **💻 PC Diagnostics** → **Start session** → 6-digit code.
2. On the customer PC run `ReflowwPcAgent.exe` (click **Yes** on the admin prompt).
3. Enter the shop address once (saved to `agent.json` next to the exe), then type the code -
   it connects as soon as the 6th digit is entered.
4. The window lists every test or command the shop runs. Disconnect (or closing the window)
   ends the session and tells the shop.
5. Run tests from the library or **Run Full Diagnostic**. Free typing needs a manager PIN
   (unlocks for 30 min; every command is logged with who ran it and who approved it).

Command line (optional): `ReflowwPcAgent.exe --shop ace.refloww.app --code 123456` prefills and
auto-connects. `--cli` runs a console version (for scripting/testing; on Windows run it from a
terminal with `start /wait`).

## Notes

- Windows SmartScreen will warn because the exe isn't code-signed yet: **More info → Run anyway**.
  A code-signing certificate removes that.
- Nothing is installed. Close the window (or end the session in Refloww) and it's gone.
  Temp files go to `%TEMP%\refloww-agent` and are deleted after each command.
- The disk benchmark writes a 1 GB temp file to the Windows drive (less if space is tight)
  and deletes it, even if stopped.
- Everything that runs is printed in the agent window so the customer can see it.

## Protocol (for reference)

`POST {shop}/api/pcdiag/agent/{pair|poll|start|output|done|bye}`, JSON bodies,
`X-Agent-Token` header after pairing. `poll` is a 20 s long-poll.
