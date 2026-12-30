# Juxta for Windows

Compares two texts side by side, made for router configs and `show` output. This is the Windows version of
[Juxta for macOS](https://github.com/ckarwoski/Juxta), rewritten in C#: a WinUI 3 app with text drawn by DirectWrite.
The two share no code, but they compare the same way and use the same `.juxta` file format.

On Linux, there's [Juxta for Omarchy](https://github.com/ckarwoski/Juxta-Omarchy), which opens the same files too.

## Install

Download the ZIP from the releases page, extract it, and run `Juxta.exe` in the folder. Nothing else is needed. To also
add it to the Start menu, open `.juxta` files with it, and use `juxta` and `juxta-diff` in a terminal, run this in the
folder:

```powershell
powershell -ExecutionPolicy Bypass -File install.ps1              # again from a newer copy to update
powershell -ExecutionPolicy Bypass -File install.ps1 -Uninstall
```

It copies Juxta to `%LOCALAPPDATA%\Programs\Juxta` and changes nothing for other users of the PC.

## Build

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
powershell -ExecutionPolicy Bypass -File scripts\build.ps1            # build\Juxta
powershell -ExecutionPolicy Bypass -File scripts\build.ps1 -Install   # and installs it
powershell -ExecutionPolicy Bypass -File scripts\build.ps1 -Zip       # and makes the ZIP for a release
```

`-Arch arm64` builds for Arm PCs.

## "Windows protected your PC"

Juxta isn't code-signed yet, so Windows may show this warning the first time you run a downloaded copy. It means
Windows doesn't recognize the publisher or the file, not that it found something wrong. If you got Juxta from
this repository's releases page, choose **More info**, then **Run anyway**.

Some workplaces turn off **Run anyway**, and Smart App Control on Windows 11 can block unsigned apps completely. Don't
turn that protection off for Juxta: build it yourself, as above, or ask your IT department. Smart App Control may block
your own build too.

## Versions

Juxta for Windows uses [Date Versioning](https://date-ver.com): the version is the release date in UTC, such as
`2026.12.30`, with `.1`, `.2` and so on added for more releases on the same day. Set `JuxtaVersion` in
`Directory.Build.props` when releasing. It's under **Details** in the properties of `Juxta.exe`. The macOS app has its
own version numbers.

## Keys

| Keys | |
|---|---|
| Ctrl+N, Ctrl+Shift+N | New comparison, new from clipboard |
| Ctrl+O, Ctrl+1, Ctrl+2 | Open, open on the left, open on the right |
| Ctrl+V, Ctrl+Shift+1, Ctrl+Shift+2 | Paste, paste on the left, paste on the right |
| Ctrl+S, Ctrl+Shift+E | Save comparison, export as HTML |
| Alt+Down, Alt+Up (or F8, Shift+F8; n, p) | Next change, previous change |
| F5, Ctrl+Shift+X | Reload, swap sides |
| Ctrl+Plus, Ctrl+Minus, Ctrl+0 | Zoom |
| Ctrl+comma, F11, Ctrl+W | Settings, full screen, close |

## git difftool

```sh
git config --global difftool.juxta.cmd 'juxta -c "$LOCAL" "$REMOTE"'
git difftool -t juxta
```

`-c` copies both files first, because git deletes its own as soon as the command returns. The copies stay in
`juxta-…` folders in your temporary folder (`%TEMP%`), which only you can open, so that Juxta can reload and save them.
Running `juxta` deletes the ones older than 7 days. If the files hold secrets, you can delete the folders sooner, once
you've closed the comparison.

## Code

- `src/Juxta.Core`: the diff engine, ported from the macOS app's `JuxtaCore`.
- `src/Juxta`: the app. Each pane draws only the rows in view.
- `src/juxta-diff`, `src/juxta-launcher`: the `juxta-diff` and `juxta` commands. They go in `bin\`, because Windows
  can't keep `juxta.exe` and `Juxta.exe` in one folder.
- `dotnet test tests/Juxta.Core.Tests -c Release` checks the engine and both commands against `Fixtures/`,
  which is copied from the macOS repository, so both versions are held to the same results.
  `python scripts/make-fixtures.py` writes the large ones; tests that need them are skipped without it.
- `JUXTA_PROFILE=<folder>` keeps settings somewhere else and runs apart from the installed app. In debug builds,
  `JUXTA_DARK=1` and `JUXTA_HC=1` show dark mode and contrast colors, and `JUXTA_SLOW_COMPARE=<seconds>` slows comparing.

Not in the Windows version: a preview of `.juxta` files in File Explorer, like Quick Look on the Mac.

## License

MIT, see [LICENSE](LICENSE).
