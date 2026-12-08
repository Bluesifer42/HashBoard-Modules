# Contributing modules

HashBoard's modules are free and open source under the MIT licence: use them, read them, decompile them, rebuild
them, change them, and write your own.

Pull requests are welcome: improvements to the modules here, and new modules. Every pull request is checked before it
goes in, and only the owner (or the owner's agent) merges it; nothing lands unchecked, because a module runs with
HashBoard's own rights on the owner's PC.

- A module builds against **HashBoard.Kit only** (never HashBoard itself), says its id, version and kit in
  `module.json`, and brings its own page, settings, `hb` commands and setup guide. Discs, Archivist and Recorder show
  the shape.
- It comes with logic tests in `tests\HashBoard.Modules.Tests` and its own part of the screen check
  (`IModuleScreenCheck`), on pretend data: the real drives, programs and screens are never touched by a check.
- `check.ps1` must pass. `publish.ps1` signs and lists a module in `source\` with the owner's key, so only the owner
  publishes to the official source.
- Never put keys, passwords, addresses or anything personal in the code, the tests or the pictures.
