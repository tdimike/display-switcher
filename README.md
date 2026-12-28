# Display Switcher

I got tired of digging through Windows Settings to change my zoom and resolution, so this puts both in the tray. Click the icon, click what you want, done.

- Works per monitor
- "Choose options" lets you hide the buttons you never use (I hid all the refresh rates)
- Undo puts the old resolution back while the panel is open
- Can start with Windows if you want it to

It's a PowerShell script and a few C# files. There's no exe. Windows compiles it when it starts, so you can read everything it runs. It doesn't connect to the internet.

## Install

1. Download `display-switcher.zip` from Releases.
2. Right-click the zip > Properties > tick Unblock > OK. Windows won't run the script otherwise, since it came from the internet.
3. Right-click the zip > Extract All, and extract to `C:\Users\<your username>`. You should end up with `C:\Users\<your username>\display-switcher` with the files right inside it.
4. Open Windows PowerShell (not PowerShell 7), paste this and press Enter. It makes a desktop shortcut.

```powershell
$d="$HOME\display-switcher"; $s=(New-Object -ComObject WScript.Shell).CreateShortcut("$([Environment]::GetFolderPath('Desktop'))\Display Switcher.lnk"); $s.TargetPath="$PSHOME\powershell.exe"; $s.Arguments="-NoProfile -ExecutionPolicy RemoteSigned -WindowStyle Hidden -File `"$d\Display Switcher.ps1`""; $s.IconLocation="$d\app.ico"; $s.WindowStyle=7; $s.Save()
```

5. Double-click the shortcut. If you don't see the icon, check under the ^ arrow by the clock.

If nothing happens, the zip probably didn't get unblocked. Delete the folder and redo steps 2 and 3.

## Heads up

- Resolution changes stick right away. There's no 15 second countdown that switches it back.
- Windows has no official way for an app to change zoom, so this uses an undocumented one. An update could break it.
- I've only used it on Windows 11.
- If you're putting it on a work PC, check with IT first.

## What it touches

Your display settings, a `settings.txt` in the app folder with your button choices and monitor names, and one startup entry in the registry if you tick "Start with Windows" (`DisplaySwitcher` under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`).

To remove it, untick "Start with Windows", click Quit, and delete the folder and shortcut.

## License

MIT