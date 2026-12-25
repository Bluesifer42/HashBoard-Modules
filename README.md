# HashBoard modules

HashBoard ships small. Each tool beyond the core is a **module**: it brings its own page, settings, `hb` commands and
setup, and is added or removed on HashBoard's **Modules** page. This repository holds HashBoard's own modules and
the official **module source** (`source/`): the signed list HashBoard's store reads, and the packages it installs.

| Module | What it does |
|---|---|
| **Discs** | Rip your own DVDs and Blu-rays into Jellyfin with MakeMKV: the main film, named `Title (Year)`, one disc after another. |
| **Archivist** | HashBoard's side of Archivist, the downloader: its downloads, whether they go through HashBoard's VPN (and what's held for it), its search sources and categories, and its setup. |
| **Recorder** (`record`) | Screen recording with ffmpeg: all screens, one screen, a dragged region or a window, into an MP4. Hotkeys, marks and clips; `hb record start/stop` so an agent can record while it runs a test. Silent video, encoded on the graphics card. |
| **Lights** (`lights`) | Keyboard lights without the maker's app: colour, brightness, effects (breathing that needn't go dark, heartbeat, candle, two colours, drift) and scenes, and dark while the jiggler's night mode is on. [OpenRGB](https://openrgb.org) (GPL-2.0-or-later, a separate program fetched from its own site and run out of sight) talks to the lights. For now: the built-in keyboard of ASUS TUF laptops. |

## How a module is built

- It references **HashBoard.Kit** only (never HashBoard itself), so a HashBoard update doesn't mean a rebuild.
- `module.json` beside the .dll says its id, version and the kit it needs (`"kit": "1.0"`); HashBoard won't load a
  module whose kit it doesn't have.
- A module runs with HashBoard's rights. That's why the store only installs from sources the owner chose to trust,
  and only packages that match the source's signed list (size and SHA-256).

## Scripts

- `check.ps1`: the logic tests, then HashBoard's whole screen check with these modules loaded (pretend drive,
  pretend MakeMKV, pretend Archivist, pretend keyboard).
- `publish.ps1`: tests, builds, puts each module into `source/` (signed by HashBoard with this PC's key) and installs
  it into this PC's HashBoard (`-Only discs` for one, `-NoRestart` to leave HashBoard running).
