# 7-Zip Password Helper

A small Windows tray app that remembers the passwords you use for your 7-Zip
archives. When 7-Zip asks **"Enter password"**, a little window appears beside
the prompt with your saved passwords. Click one and it is filled in for you.

Works with both:

- **7-Zip** — `C:\Program Files\7-Zip\7zFM.exe`
- **7-Zip-Zstandard** — `C:\Program Files\7-Zip-Zstandard\7zFM.exe`

It also covers 7-Zip's extract window (`7zG.exe`) from the Explorer
right-click menu, and installs in `Program Files (x86)` or on other drives.

## Install

Open **Windows Terminal** (or PowerShell) and paste this line:

```powershell
irm https://raw.githubusercontent.com/nkd3v/7zip-password-helper/main/install.ps1 | iex
```

- Installs for your Windows account only, in
  `%LOCALAPPDATA%\Programs\SevenZipPasswordHelper`. No administrator rights
  are needed.
- Starts automatically when you sign in, and shows a padlock icon in the
  system tray.
- Adds a Start menu shortcut and an entry in **Settings > Apps > Installed apps**.
- Needs nothing else: it uses .NET Framework 4.8, which is part of Windows 10
  (version 1903 and later) and Windows 11.

### Update

Run the same line again. It checks GitHub for a newer version and updates if
there is one; if you are up to date it just opens the app. The app can also
check for updates by itself (on by default), or when you click
**Check for updates**.

### Uninstall

Any of these:

- **Settings > Apps > Installed apps > 7-Zip Password Helper > Uninstall**
- the **Uninstall…** button in the app window
- this line in Windows Terminal:

  ```powershell
  & ([scriptblock]::Create((irm https://raw.githubusercontent.com/nkd3v/7zip-password-helper/main/install.ps1))) -Uninstall
  ```

You are asked whether to also delete your saved passwords.

## Using it

When 7-Zip asks for a password, the helper's window appears next to the prompt:

- **Click a saved password** to fill it in. With *Press OK after filling* on
  (the default), the archive opens straight away.
- **New password…** lets you type a password that is not saved yet. It is
  filled in and, if you leave *Save this password for next time* ticked,
  remembered.
- You can still type into 7-Zip's own box as usual; the helper window closes
  when the prompt does.

The most recently used password is always offered first.

### Auto try

Tick the box in front of a saved password (in the main window's
**Saved passwords** list) to try it automatically. When 7-Zip asks for a
password, the helper:

1. finds the archive that 7-Zip has open,
2. checks each ticked password against it in the background with 7-Zip's own
   `7z.exe` (from the same folder as the 7-Zip that asked, so
   7-Zip-Zstandard archives work too), most recently used first,
3. fills in the one that fits (and presses OK if that option is on).

7-Zip itself only gets the right password, so you never see a
"Wrong password?" error from a wrong guess. The check lists the archive and
tests its smallest encrypted file, so it is quick even for large archives.
The password is passed to `7z.exe` on its standard input, never on the
command line. Ticked passwords are marked *auto* in the window beside the
prompt.

If none of the ticked passwords fit, the window says so and you can pick
another one as usual. If the archive cannot be checked (for example 7-Zip
runs as administrator and the helper does not), a single ticked password is
simply filled in; with several, you choose.

### Windows Hello

Before a saved password is filled in or shown, the helper asks for
**Windows Hello** (face, fingerprint or PIN), the same prompt Windows uses
elsewhere. This is on by default.

After Windows Hello confirms it is you, it is not asked again for a while.
Choose how long under **Don't ask again for**: every time, 1, 5 (the default),
15 or 30 minutes, 1 or 4 hours, or until you lock or sign out of Windows.
Locking or signing out always ends this period, whatever you chose.

Turning Windows Hello off, or choosing a longer period, asks for Windows Hello
first, so someone else at your PC cannot simply switch it off. If Windows
Hello is not set up for your account (Settings > Accounts > Sign-in options),
saved passwords are used without it, as in earlier versions.

Click the tray icon (or the Start menu shortcut) to open the main window:

| Option | What it does |
| --- | --- |
| Saved passwords | Add, rename, show or remove saved passwords. Tick a password to try it automatically (see *Auto try*). |
| Start automatically when I sign in | On by default. |
| Run as administrator | See below. Off by default. |
| Check for updates automatically | Checks GitHub about once a day. On by default. |
| Press 7-Zip's OK button after filling | On by default. |
| Ask for Windows Hello before using or showing a saved password | On by default. See above. |
| Don't ask again for | How long after a Windows Hello check it is not asked again. 5 minutes by default. |
| Check for updates | Checks now and offers to update. |
| Exit helper | Stops the helper until you start it again. |

### When to use "Run as administrator"

The helper runs **without** administrator rights by default, and that is all
you need when you start 7-Zip normally.

If you run **7-Zip as administrator**, Windows does not allow a normal program
to type into it (this protection is called *User Interface Privilege
Isolation*). The helper will tell you when this happens. Turning on **Run as
administrator** fixes it: Windows asks for permission once, and from then on
the helper starts as administrator when you sign in, without asking again.
(This uses a Windows Task Scheduler task, because Windows does not start
programs as administrator from the normal start-up list.) Turning the option
off removes the task again.

Your Windows account needs to be an administrator account for this option.

## Privacy and security

- Passwords are stored only on your PC, in
  `%LOCALAPPDATA%\SevenZipPasswordHelper\passwords.dat`, encrypted with
  Windows DPAPI for your user account. Other Windows users, and copies of the
  file on other PCs, cannot decrypt it.
- The window beside the prompt shows only your labels, never the passwords.
- The helper never reads what you type into 7-Zip. Windows blocks programs
  from reading another program's password box, and this app does not try to
  get around that. Passwords are saved only when you add them in the helper.
- It only acts on password prompts from 7-Zip's own programs (`7zFM.exe` and
  `7zG.exe` in a `7-Zip` or `7-Zip-Zstandard` folder), checked by the full
  path of the program that owns the prompt.
- The only network access is the update check to `api.github.com` and the
  download of a new release from GitHub. Downloads are checked against the
  SHA-256 checksum that GitHub publishes for each release file.

## Building from source

Needs the .NET SDK (any recent version; it builds the .NET Framework 4.8 app).

```powershell
dotnet build src -c Release
.\src\bin\Release\net48\SevenZipPasswordHelper.exe
```

`tools/make-icon.ps1` regenerates `assets/app.ico`.

### Publishing a release (maintainers)

Run the **Build and release** workflow from the Actions tab with a version
number such as `1.0.1`. It builds the exe, creates the `v1.0.1` tag and a
GitHub release with `SevenZipPasswordHelper.exe` attached. The installer and
the in-app updater always use the latest release.

## License

Copyright (C) 2026 nkd3v.

This program is free software: you can redistribute it and/or modify it under
the terms of the **GNU General Public License version 3**, or (at your option)
any later version. See [LICENSE](LICENSE).

This project is not affiliated with or endorsed by 7-Zip or 7-Zip-Zstandard
or their authors.
