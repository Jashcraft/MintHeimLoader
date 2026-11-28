# MintHeim Loader

**A mod manager for Valheim on Linux.** Browse Thunderstore, install mods, keep separate mod setups in profiles, and
swap between them in a click, without touching your game folder by hand.

Built for the native Linux build of Valheim on Steam (Linux Mint, Ubuntu, Debian and friends). The Windows build
running under Proton is supported too.

[![Download .deb](https://img.shields.io/badge/Download-.deb%20for%20Linux%20Mint%20%2F%20Ubuntu%20%2F%20Debian-3DDC97?style=for-the-badge&logo=linux&logoColor=white)](https://github.com/Jashcraft/MintHeimLoader/releases/latest/download/mintheimloader_1.0.0_amd64.deb)

[All releases](https://github.com/Jashcraft/MintHeimLoader/releases) · [Report a problem](https://github.com/Jashcraft/MintHeimLoader/issues)

![Installed mods in the Boss run profile, with the active profile starred](docs/screenshots/installed.png)

---

## What it is

Valheim mods run on [BepInEx](https://github.com/BepInEx/BepInEx), and most of them live on
[Thunderstore](https://thunderstore.io/c/valheim/). Installing them by hand means unzipping files into the right
folders, juggling dependencies, and starting over whenever something breaks. MintHeim Loader does that for you,
and shows you what went wrong when a launch doesn't work.

### Features

- **Profiles.** Each profile is its own set of mods and settings. Make one for vanilla-plus, one for a friend's
  server, one for experiments. Copy a profile before you try something risky.
- **Hot-swap.** Activating a profile links it into Valheim's folder; switching to another one takes a moment and
  never overwrites real game files. A ★ marks the profile that is loaded right now.
- **Browse and install.** Search [Thunderstore](https://thunderstore.io/c/valheim/) and
  [Hexium](https://valheim.hexium.gg/) together in one list, read a mod's details, and install it with its
  dependencies resolved automatically, even when a mod on one site depends on a library from the other.
- **Updates.** See which installed mods have a newer version and update them.
- **Load order.** Reorder mods and switch individual ones on or off without uninstalling them.
- **Share a profile.** Export a profile to a small `.mhprofile` file; whoever imports it gets the same mods
  (downloaded fresh from Thunderstore or Hexium) and the same settings. Logs are never included in an export.
- **"Is it working?" tab.** A checklist that tells you whether Valheim was found, BepInEx is installed, the profile
  is active, the Steam launch option is right, and the game reached the main menu. It reads BepInEx's log, lists
  the mods that loaded, highlights errors, keeps a history of past launches, and can take a report when the game
  looks stuck.
- **Your folders, your call.** Open the downloads, profiles or log folders from the app, point it at a Valheim
  install it couldn't find, and clear old logs and history when you want a fresh start.

### Screenshots

| | |
| --- | --- |
| ![Browse Thunderstore](docs/screenshots/browse.png)<br>**Browse** Thunderstore and Hexium together and read a mod's details before installing | ![The Is it working checklist](docs/screenshots/setup.png)<br>**Setup** checks that everything is wired up and the game reached the menu |
| ![Importing a shared profile](docs/screenshots/import.png)<br>**Import** a shared profile and watch each mod install | |

## Install

### Linux Mint, Ubuntu, Debian (recommended)

1. Download the `.deb` from the button above, or from the [Releases](https://github.com/Jashcraft/MintHeimLoader/releases) page.
2. Install it:

   ```bash
   sudo apt install ./mintheimloader_1.0.0_amd64.deb
   ```

   If apt prints a harmless notice about `_apt` not being able to access the file, copy the `.deb` to `/tmp` and
   install from there.

3. Open **MintHeimLoader** from your application menu, or run `mintheimloader` in a terminal.

The package bundles the .NET runtime, so there is nothing else to install. To remove it:
`sudo apt remove mintheimloader`. Your profiles are kept in `~/.local/share/MintHeimLoader` and stay put when you
uninstall.

### Build from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
git clone https://github.com/Jashcraft/MintHeimLoader.git
cd MintHeimLoader
dotnet run --project src/MintHeimLoader.App
```

Other ways to get a build:

| Command | Result |
| --- | --- |
| `packaging/build-deb.sh` | A `.deb` in `artifacts/` |
| `packaging/install.sh` | Installs for your user only, with a menu entry and icons |
| `packaging/publish-portable.sh` | A self-contained folder that keeps its data beside the app |

## How to use it

1. **Open the app.** On first run it downloads the Thunderstore catalog (about 185 MB, once) and Hexium's (a couple of MB) and finds your Valheim
   install through Steam. If it can't, open the **Setup** tab and choose the folder that contains `valheim.x86_64`.
2. **Make a profile.** Type a name in the sidebar and click **New**.
3. **Add mods.** Open **Browse**, find a mod, and install it. Its dependencies come along. BepInEx itself is
   installed into the profile for you.
4. **Activate the profile.** Select it and click **Activate selected profile**. The ★ and the "Active in game"
   box show what is loaded.
5. **Set Steam's launch option (once).** In Steam, open Valheim's properties and paste the line the **Setup** tab
   shows under *Steam launch option*. For the native Linux build it is:

   ```
   ./start_game_bepinex.sh %command%
   ```

   (Valheim forced to run under Proton uses `WINEDLLOVERRIDES="winhttp=n,b" %command%` instead. The Setup tab tells
   you which one applies.)
6. **Launch.** Click **Launch**, or start Valheim from Steam. Check the **Setup** tab afterwards: it confirms the
   game reached the menu and lists the mods BepInEx loaded.

### Sharing a profile

- **Export…** picks a profile and a place to save it. Settings are written exactly as they are, so remove private
  values (server passwords, webhook links) before sharing the file.
- **Import…** reads a `.mhprofile`, then either creates a new profile or replaces one you choose. It shows each
  mod's progress as it downloads and tells you when the profile is ready. If any mod can't be installed while
  replacing a profile, nothing is changed.

### If something goes wrong

Open the **Setup** tab. Every check that fails says what is wrong and how to fix it. If the game started but
stalled, MintHeim Loader can switch off the mods it suspects so you can confirm. Old launch history, BepInEx logs and
hang reports can be cleared from *Files and folders → Logs and history*.

## How it works

- **Profiles are folders.** Each lives at `~/.local/share/MintHeimLoader/profiles/<name>/` with a `profile.json`
  and an `overlay/` folder that looks like what BepInEx expects: `BepInEx/plugins`, `BepInEx/config`, the loader
  files, and so on.
- **Activation uses symlinks.** Activating a profile creates a symlink in the Valheim folder for each top-level
  item of the overlay. The links are recorded so they can be removed exactly; real files in the game folder are
  never touched or overwritten, and a conflict is detected before anything is changed. Deactivating removes the
  links and leaves vanilla Valheim.
- **Mods come from Thunderstore and Hexium.** Hexium publishes the same package format, so the app reads both
  catalogs and merges them into one list. When a mod is on both sites, the site that is still updating it wins
  (Thunderstore on a tie), and older releases from either stay installable. Hexium mods are labelled in the list.
  If Hexium can't be reached, Thunderstore keeps working. Dependencies are resolved across both catalogs, and each
  mod zip is unpacked using the same layout rules other Thunderstore managers use. Download links must be HTTPS. Downloaded zips are cached in
  `~/.local/share/MintHeimLoader/cache/downloads` and are safe to delete; they are fetched again when needed.
- **Launching.** The native build is started through BepInEx's `start_game_bepinex.sh`; the Proton build through
  the `winhttp.dll` override. The app detects which one you use from your Steam configuration.
- **Diagnostics.** After each launch the app reads `BepInEx/LogOutput.log`, works out whether the game reached the
  menu, which plugins loaded and what errored, and remembers the result.
- **Profile files are untrusted.** An imported `.mhprofile` is a recipe (a list of mods plus settings files), not
  code. It is validated before use, mods are downloaded from Thunderstore rather than unpacked from the file, and
  an import is built in a staging folder and only swapped in when it fully succeeds.

## Tech stack

| | |
| --- | --- |
| Language / runtime | C# on .NET 10 |
| UI | [Avalonia](https://avaloniaui.net/) 12 with the Fluent 2 theme, Inter font |
| MVVM | [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) |
| Markdown (mod readmes) | [Markdig](https://github.com/xoofx/markdig) |
| Mod sources | [Thunderstore](https://thunderstore.io/) and [Hexium](https://hexium.gg/) (same package API) |
| Mod loader | [BepInEx](https://github.com/BepInEx/BepInEx) (via `denikson-BepInExPack_Valheim`) |
| Tests | xUnit, plus Avalonia.Headless for rendering the UI |
| Packaging | Self-contained `dotnet publish`, `.deb` built with `dpkg-deb` |

### Project layout

```
src/MintHeimLoader.Core   Everything that isn't UI: Thunderstore client, profiles, installer, activator,
                          export/import, diagnostics
src/MintHeimLoader.App    The Avalonia app: views, view models, dialogs
tests/                    Unit, flow and UI-rendering tests
packaging/                Icons, desktop entry, and the .deb / install / portable scripts
```

Run the tests with:

```bash
dotnet test
```

## Roadmap

- Windows support (profile linking and Steam lookup need a Windows implementation) and a portable Windows build
- Packages for other Linux distributions (AppImage or Flatpak)

## Contributing

Issues and pull requests are welcome. Please run `dotnet test` before opening a pull request, and include a test
with any change in behaviour.

## Disclaimer

MintHeim Loader is an unofficial fan project. It is not affiliated with Iron Gate Studio, Coffee Stain Publishing,
Valve, Thunderstore or the BepInEx project. Valheim is a trademark of its owners. Mods are made by their
authors; install them at your own risk and keep backups of worlds you care about.

## License

[GNU General Public License v3.0](LICENSE)
