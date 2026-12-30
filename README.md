# PopIn

See and control your own PCs from your phone or from another PC.

## Download

Click a file to download it, then double-click it on that PC.

| For | Install | Uninstall |
|---|---|---|
| **Admin PC:** your main PC | [**PopIn Admin Setup**](Admin/PopIn%20Admin%20Setup.exe?raw=true) | [PopIn Admin Uninstall](Admin/PopIn%20Admin%20Uninstall.exe?raw=true) |
| **User PC:** each PC you want to reach | [**PopIn User Setup**](User/PopIn%20User%20Setup.exe?raw=true) | [PopIn User Uninstall](User/PopIn%20User%20Uninstall.exe?raw=true) |

Both installers let you choose the folder. New here? Start with the [picture guide](guide/PopIn%20Guide.pdf).

## Phones

- **iPhone or iPad:** there is no app yet. PopIn works in Safari. See the [iPhone picture guide](ios/PopIn%20iPhone%20Guide.pdf) or the [iPhone read-me](ios/README.md).
- **Android:** the PopIn app is in the `android` folder. `powershell -ExecutionPolicy Bypass -File android\build.ps1` builds `installers\PopIn.apk`. It needs a JDK and Google's Android build tools, unpacked in the folder the script names. Without the app, open your address in Chrome and add it to the Home screen.

## Install

1. **Admin PC:** run `Admin\PopIn Admin Setup.exe`. Your browser opens; create your admin login with an authenticator app. Leave the online address box ticked if you want your phone and other houses too. Afterwards, open **PopIn** from the desktop or the icon by the clock: it shows whether the server is on.
2. **Create a user:** on the admin page open Users, then set the username, login password and access level. The server address for step 3 is shown there too.
3. **User PC:** copy over `User\PopIn User Setup.exe`, run it, and enter the server address and that user's login. Choose an access password for the PC.
4. **Connect:** on the admin page open PCs, press Connect and type that PC's access password.

Windows warns that the publisher is unknown, because the installers are not signed with a paid certificate.

**Where it goes:** each installer asks for a folder. It can be Program Files or the start of any internal NTFS drive, and the program always makes its own folder there, such as `D:\My PCs Admin`. Folders that other people on the PC could rename, such as `D:\Games`, are refused: someone could put another program in its place. Logins and settings always stay in `C:\ProgramData`.

Disks plugged in by USB are refused too.

## Update

Run the newer installer over the old one, on the admin PC first. Do not uninstall first: that deletes your logins.

- The tick boxes start as they are set now.
- **User PC:** leave "Keep the current login and access password" ticked and you do not have to type anything. Untick it to change the server, the name or a password.
- To move the program, choose another folder. Logins stay, and the old program folder is removed.
- If an update fails, the version you had is put back and started again, and the installer says so.
- If the installer says a folder in `C:\ProgramData` was not made by PopIn, nothing was changed. If PopIn was never on that PC, delete the folder and run the installer again. If it was, do not delete it: your logins and settings may be inside.

## Uninstall

Run `Admin\PopIn Admin Uninstall.exe` on the admin PC, or `User\PopIn User Uninstall.exe` on a user PC. You can also remove either one from Windows Settings, Apps. It removes the program from whichever folder you chose. Each uninstaller checks that everything below is gone. If something could not be removed, it says what, and stays in the list so you can run it again.

- **PopIn Admin:** the service, program folder, all logins and logs, firewall rule, shortcuts, tray icon and its entry, starting with Windows, the online address, and its registry entries.
- **PopIn User:** the service, program folder, settings, tray icon entry, and its registry entries. The Ctrl+Alt+Del setting goes back to what it was. So do the network card's wake settings and Windows Fast Startup, which count after the next restart.
- **Both:** the sleep setting goes back to what it was. With both on one PC, that happens when the second one is removed. Settings you changed yourself since then are left alone.

Not removed, because they are not part of PopIn:

- Tailscale. The Admin uninstaller offers to open the apps list so you can remove it too, and tells you if one of its settings may have come from an early version of PopIn.
- Files you sent to a PC, in its Downloads folder, and the installer files themselves.
- Windows' own history, such as the event log.
- The page's saved sign-in in your browsers. Clear the site data for its address, and delete the home screen icon on your phone.
- A removed PC stays on the admin page as offline until you remove it there.

## Turning a PC on remotely

When a PC is off, the admin page shows Turn on next to it. Whether it works depends on that PC, so set it up and test it once **while someone is home**.

It needs:

- A **network cable** from that PC to the router, and mains power. Wi-Fi is not dependable for this.
- Something in the same house to send the signal: the admin PC, or another PC with PopIn User that is on. If it is the only PC in its house, nothing there can turn it on. Then leave "Keep this PC awake" ticked on it, or put PopIn User on a second PC that stays on.
- The turn on remotely box ticked in User Setup, and one restart after that.

Then, once, at that PC. PopIn cannot see or change these settings:

1. Restart it and press the BIOS key as it starts, usually **Del** or **F2**.
2. Look under Advanced, Power or APM. Names differ. Turn **on** "Wake on LAN", "Power On By PCI-E", "Resume by LAN" or "Wake on PME". Turn **off** "ErP", "EuP" or "Deep Sleep".
3. Useful extra: set "Restore on AC Power Loss" to Power On, so it starts by itself after a power cut.
4. Save and leave, usually **F10**. If none of these are there, that PC may only wake from sleep.
5. Start Windows and wait until the PC shows as online. Put it to sleep and press Turn on. Then shut it down and try again.

If it wakes from sleep but not after a shutdown, use Sleep instead of Shut down on that PC. A BIOS update or an empty mainboard battery can undo these settings.

## Lost admin password or phone

In a terminal opened as administrator on the admin PC:

    $env:DATA_DIR = "$env:ProgramData\My PCs Admin"
    $dir = (Get-ItemProperty HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\MyPCsAdmin).InstallLocation
    & "$dir\node.exe" "$dir\src\main.js" recover YOUR-USERNAME

## Other houses and phones, free

The server stays on your admin PC, which must be on. Tailscale Funnel, free for personal use, gives it an https address. Only the admin PC needs Tailscale.

1. On the admin PC, open **PopIn** from the desktop or the icon by the clock, and press the online access button. **PopIn Online Access** in the Start menu opens the same tool, and Admin Setup opens it for you.
2. Press Turn on. If Tailscale is missing, its download page opens: install it, sign in with a free account, and press Turn on again.
3. Your PC's name becomes part of a public address, and the tool asks before going ahead. To hide the name, rename the PC in Tailscale first.
4. If a Tailscale page opens, allow HTTPS and Funnel there.
5. On your phone, open the address it shows and add the page to the home screen. Always open it from that icon: an iPhone treats the icon and Safari as two devices, and Safari can forget its approval after a week without use. Sign in, then approve the phone under Devices on the admin PC.
6. At other houses, run User Setup with that address. PCs already installed with the home address keep working.

To close it again, press Turn off in the same tool.

Limits: Funnel is in beta and has a speed limit that Tailscale does not publish.

## Other houses and phones, paid (Render)

This does not depend on your admin PC being on. `render.yaml` holds the settings for Render: about $7.25 a month, plus $0.15 per GB after the first 5 GB of outgoing data each month (checked 29 December 2026). Screen video counts towards that data, so Data saver starts on when you connect online, and the session bar shows how much you have used.

1. Put this folder in a **private** GitHub repository.
2. In Render choose New, Blueprint, and pick that repository. Review the price before you apply it.
3. Open the service's Logs and copy the first-time setup code. Open its https address, choose "I have a setup code", and create your admin login.
4. Create your users there, then run User Setup on every PC with the https address.
5. On your phone, open the same address and add the page to the home screen. Open it from that icon and sign in, then approve the phone under Devices from the PC you set up with.

The online server replaces PopIn Admin: logins and PCs made on the home server do not carry over, so remove PopIn Admin once the online one works.

Lost admin login online: open the service's Shell in Render and run `node src/main.js recover YOUR-USERNAME`.

## Build

`powershell -ExecutionPolicy Bypass -File windows\build.ps1` builds both installers and both uninstallers into the `Admin` and `User` folders; add `-Out FOLDER` to make those folders somewhere else. `npm test` in `server` tests the server and, on Windows, the real programs. `powershell -ExecutionPolicy Bypass -File windows\test\run.ps1` tests installing and removing, in a made-up PC that cannot reach the real program.
