# Juxta for Windows

Compares two texts side by side, made for router configs and `show` output. This is the Windows version of
[Juxta for macOS](https://github.com/ckarwoski/Juxta), rewritten in C#: a WinUI 3 app with text drawn by DirectWrite.
The two share no code, but they compare the same way and use the same `.juxta` file format.

On Linux, there's [Juxta for Omarchy](https://github.com/ckarwoski/Juxta-Omarchy), which opens the same files too.

## Install

From the releases page, download one of these:

- **The installer** (`…-setup.exe`) adds Juxta to the Start menu, opens `.juxta` files with it, and puts `juxta` and
  `juxta-diff` on your PATH unless you turn that off. It installs to `%LOCALAPPDATA%\Programs\Juxta`, for you only, and
  needs no administrator rights. Run a newer one to update. Uninstall it in Windows Settings, under **Apps**; your
  settings stay in `%LOCALAPPDATA%\Juxta`.
- **The ZIP** needs no installing: extract it and run `Juxta.exe` in the folder.

### For IT departments

```powershell
$options = '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART'
(Start-Process .\Juxta-Windows-2026.12.30-x64-setup.exe ($options + '/ALLUSERS') -Wait -PassThru).ExitCode      # install
(Start-Process "$env:ProgramFiles\Juxta\unins000.exe" $options -Wait -PassThru).ExitCode                       # uninstall
```

Tools like Intune take the same options after the file name. PowerShell needs `Start-Process -Wait`, because it doesn't wait
for programs with windows by itself.

- `/ALLUSERS` installs to `C:\Program Files\Juxta` and needs administrator rights. Always use it when deploying as
  SYSTEM: without it, Juxta is installed for the SYSTEM account only.
- `/MERGETASKS=!path` leaves PATH alone.
- If Juxta or one of its commands is running, nothing is closed or changed: setup ends with exit code 7, and
  uninstalling with 1.
- Copies that users installed for themselves stay, and theirs open `.juxta` files for them until they uninstall them.
- In the registry, it writes the `.juxta` and `Juxta.Comparison` keys in `Software\Classes`, PATH, and its entry under
  **Apps**: in `HKEY_LOCAL_MACHINE` with `/ALLUSERS`, otherwise in `HKEY_CURRENT_USER`.

### Checking a download

Releases made by [the release workflow](.github/workflows/release.yml) are built on GitHub from the tagged source. With
the [GitHub CLI](https://cli.github.com), this proves that a file came from there:

```powershell
gh attestation verify <file> --repo ckarwoski/Juxta-Windows
```

Those releases also have `SHA256SUMS.txt`, and an SBOM for each kind of PC: a list of its files and packages, in SPDX
format.

## Build

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
powershell -ExecutionPolicy Bypass -File scripts\build.ps1              # build\Juxta
powershell -ExecutionPolicy Bypass -File scripts\build.ps1 -Zip         # and makes the ZIP
powershell -ExecutionPolicy Bypass -File scripts\build.ps1 -Installer   # and makes the installer
powershell -ExecutionPolicy Bypass -File scripts\build.ps1 -Install     # and installs it for you
```

The last two also need [Inno Setup 7](https://jrsoftware.org/isdl.php). `-Arch arm64` builds for Arm PCs.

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

To release, push a tag that's the same as `JuxtaVersion`. GitHub tests and builds it, and leaves a draft release to check
and publish. Running the workflow by hand does all of that except the release. It uses one exact .NET SDK, since
the lock files depend on it. The SDK also decides which .NET goes in the download, so update it for security fixes: change
`SDK` in the workflow, build with that SDK, and commit the changed `packages.lock.json` files.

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

MIT, see [LICENSE](LICENSE). Releases also have parts of .NET, the Windows App SDK, WebView2 and Win2D in them, under the
terms in `THIRD-PARTY-NOTICES.txt`.
