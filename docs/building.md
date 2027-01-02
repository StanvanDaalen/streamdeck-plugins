# Building

Requires the .NET 10 SDK. `install.ps1` in `VolumeLauncher`, `Scarlett`, `Monitor`, `Spotify`, `ConsoleAudioDial`, `Hue`, `DialStack` or `F1` builds a plugin and installs it on this PC. Every `install.ps1` then also puts the update on GitHub as a new release, through `publish.ps1` (for `ConsoleAudioDial` only with `-Publish`). `package.ps1` only creates the files of a release:

- `dist\Stream-Deck-Plugins.exe`: the app that installs and updates the plugins
- `dist\plugins`: one file for each plugin, and `plugins.json`, the list that the app reads
- `dist\extensions`: the Chrome extensions, for [chrome-extensions](https://github.com/StanvanDaalen/chrome-extensions)

## The list of plugins

[catalog.json](../catalog.json) has every plugin: its group, what it does, what you need and the name of its file. `catalog.ps1` makes the tables in README.md, the page with separate files and the list of the app from it. **A new plugin** needs a line there, a page in `docs\plugins` and a picture in `docs\icons\store`; without them the build stops.

## Where a release goes

- The **newest release** has only `Stream-Deck-Plugins.exe`, with what is new.
- The release [plugins](https://github.com/StanvanDaalen/streamdeck-plugins/releases/tag/plugins) has one file for each plugin, always the newest. `publish.ps1` only replaces plugins with a higher `Version` in their manifest, and warns when a plugin changed without one: the app compares versions, so nobody would get it.

## The app and the key Plugin Updates

Both are the same small program, in `Updates`. Opened by you it is the app; started by Stream Deck it is the key. It reads `plugins.json` from GitHub, compares it with the plugins on the PC, and checks every download against the SHA-256 in that list before it opens it. Stream Deck itself asks to confirm each plugin: no program can skip that. `Updates\tests\test.ps1` tests it in a made-up user folder.

## Chrome extensions

What is both a plugin and an extension has its extension here; `package.ps1` copies it into a checkout of `chrome-extensions`, and `publish.ps1` pushes that and makes a release there when a version changed (`publish-extensions.ps1 -DryRun` shows what it would do). Volume Booster has its source in `chrome-extensions`. The installers there are made from `Installer`, and `Installer\tests\test.ps1` tests them without touching your own Stream Deck or Chrome.

## Shared parts

`Scarlett` uses a few files from `VolumeLauncher\src` (icons, image loading, the log), so both plugins look the same.

`DialStack` carries a copy of the layouts and settings panels of the dials it can show, made by its build. After a change to one of those, also build and install `DialStack`. A plugin joins through `DialStack\shared\StackLink.cs`.

## Keeping track of what's new

What people read about a plugin is in `catalog.json`: what it does (`about`, `short`, `more`), what it is for (`use`), when to skip it (`skip`), what it needs (`needs`), the first step (`first`) and what it adds to another plugin (`adds`, written down at the plugin that adds it; the other one shows it too) and what goes well with it (`goes`). `sets` is **Where to start**. `catalog.ps1` puts it in the README, at the top of each page in `docs/plugins` and in the app; do not change those parts by hand.

For every change, add a line to [CHANGELOG.md](../CHANGELOG.md) under **Unreleased**, in the group **New**, **Improved** or **Fixed**, with the plugin name first. `publish.ps1` uses those lines as the release notes of the new release and moves them in CHANGELOG.md under the new version number.

A release only builds the plugins with a new version in their manifest, and always the app, Setup, VPN Control and Video Snap. `publish.ps1 -All` builds everything.
