<div align="center">

<img src="src/AssetLibrarian.App/Assets/app-icon-256.png" alt="Asset Librarian icon" width="128" />

# Asset Librarian

**A free Windows app that keeps a big library of game assets in order.**
Import packs with their licences, find and preview anything, and send what you need to your Unity, Godot, Unreal, Blender or video projects.

[![Latest release](https://img.shields.io/github/v/release/SabreCodes/asset-librarian?label=download&color=4f3cc9)](https://github.com/SabreCodes/asset-librarian/releases/latest)
[![Build](https://github.com/SabreCodes/asset-librarian/actions/workflows/build.yml/badge.svg)](https://github.com/SabreCodes/asset-librarian/actions/workflows/build.yml)
[![MIT licence](https://img.shields.io/badge/licence-MIT-green)](LICENSE)
![Windows 10 and 11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4)

[**Download**](https://github.com/SabreCodes/asset-librarian/releases/latest) ·
[Setup guide](docs/SETUP.md) ·
[Report a bug](https://github.com/SabreCodes/asset-librarian/issues/new/choose)

<a href="https://ko-fi.com/sabreware"><img src="https://storage.ko-fi.com/cdn/brandasset/v2/support_me_on_kofi_dark.png" alt="Support me on Ko-fi" height="36" /></a>

<img src="docs/images/library.png" alt="The Library page: model thumbnails and a textured 3D preview" width="900" />

</div>

> [!NOTE]
> **Work in progress.** Asset Librarian is young and still changing fast, so expect rough edges.
> **It is AI-coded:** the code was written by [Claude](https://www.anthropic.com/claude), Anthropic's AI model.
> A human directs the work and tests the app, but did not write the code by hand. See [How it's made](#how-its-made).
> Feedback and contributions are very welcome.

## Why

Asset packs pile up fast: zips from stores and bundles, .unitypackages, .blend files, thousands of sound effects,
each with its own licence buried in a readme. Asset Librarian gives them one tidy home. It tells you what you already
own, shows it before you open anything, keeps every pack's licence attached, and copies just the files a project needs.

## Features

- **Import with a review screen.** Zip, rar, 7z, .blend, .unitypackage or loose files. See what's inside, preview it,
  untick what you don't want, and pick where it goes. Mac junk files (`__MACOSX`, `._*`, `.DS_Store`) are left out.
- **Every pack keeps its licence.** The app reads licence files and readmes, warns in red about non-commercial or
  no-changes terms, and won't finish an import until a licence is confirmed. Licence texts are stored once in a
  `_Licenses` folder.
- **Preview everything.** 3D models you can turn, move and zoom (FBX, OBJ, glTF/GLB, DAE and more) with texture
  swapping, images (PNG, JPG, TGA, DDS), sounds with a waveform, and text. See inside .unitypackages and zips without
  extracting them.
- **.blend files become packs.** With Blender installed, the app splits them into one model per thing, groups parts
  that belong together, drops duplicate copies and spots colour variants on one texture sheet.
- **Packs that fold away.** The Library lists files under their pack: click a pack to hide its files, and it stays
  hidden next time.
- **Variations.** Open/closed, damaged or recoloured versions of a model become one library entry.
- **Packs at a glance.** A card grid of every pack with its author, licence, counts and size.
- **Send to your projects.** Link assets, or right-click a whole pack, to send them to a Unity, Godot or Unreal
  project, or to a folder for Blender, Maya, Premiere Pro, DaVinci Resolve or any other app. The app copies in what
  that app can use (with textures and materials), keeps it in step, and takes the copies out again if you remove
  them. For Unity a small Editor add-on is installed for you.
- **Tools.** Tidy up into `Domain/Author/Pack/...` (previewed first, undoable), find duplicates, split multi-model
  FBX/OBJ files, and copy-and-paste download helpers for stores whose terms allow them.
- **Send files from a list.** Open a JSON list of files (for example one an AI made for your game) on the Tools page and
  the app takes them out of your original archives, even an archive inside an archive, and puts them in your Unity
  project. You see the groups and licences first, and nothing is overwritten. [The format](docs/IMPORT-LIST.md).
- **Licences from a web page.** Save a seller's licence page (by link, pasted text or a saved PDF/page) as a dated,
  word-for-word copy in `_Licenses`, tick any restrictions yourself, and pick it when importing. "Check for changes"
  keeps a new dated copy if the terms change; the app never summarises them.
- **Optional AI catalogue.** Upload *lists* of your assets (never the files) to your own GitHub repos, so an AI
  assistant can tell you what you already have, even with your PC off. Off until you set it up. Link libraries, vendors
  or packs to a project and its list also shows what that project *could* use (marked Sent or Available), with licence
  warnings, without copying anything into it.
- **Updates itself.** Installs for your Windows user with no admin rights, then updates quietly in the background.

<table>
  <tr>
    <td><img src="docs/images/import-review.png" alt="Import review: pack details, licence check, file list and model preview" /></td>
    <td><img src="docs/images/packs.png" alt="Packs page: one card per pack with author, licence and size" /></td>
  </tr>
  <tr>
    <td align="center"><sub>Import review: licence check, file list and preview</sub></td>
    <td align="center"><sub>Packs page</sub></td>
  </tr>
</table>

<sub>Screenshots use Kenney's free CC0 City Builder assets.</sub>

## Your files are safe

These rules are built into the code, not just the settings:

1. Nothing is ever overwritten.
2. Every move is logged before it happens, and **Undo** reverses a whole batch.
3. Deleting works like a recycle bin: files go to a hidden `_ToDelete` folder first, where **Put back** restores them.
   Only **Delete permanently** on the Delete list page removes files, after you confirm.
4. The app uploads nothing unless you set up the AI catalogue, and then only lists, to repos you choose.

## Install

1. Go to the [latest release](https://github.com/SabreCodes/asset-librarian/releases/latest).
2. Under **Assets**, download **AssetLibrarian-win-Setup.exe** and run it.
3. Windows may say "Windows protected your PC" because the installer isn't code-signed. Click **More info**, then
   **Run anyway**.

That's it: it installs for your Windows user (no admin needed), adds Start menu and Desktop shortcuts, and updates
itself. Prefer a classic install wizard? Use the **.msi**. Want no install at all? Use the portable **.zip** (it
doesn't update itself). The [setup guide](docs/SETUP.md) walks through the first run click by click.

**Needs:** Windows 10 or 11 (64-bit). [Blender](https://www.blender.org/) is optional, for .blend files.
Unity, Godot, Unreal Engine and the other apps you send to are optional.

## Build it yourself

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```
git clone https://github.com/SabreCodes/asset-librarian.git
cd asset-librarian
dotnet test tests/AssetLibrarian.Tests
dotnet run --project src/AssetLibrarian.App
```

| Path | What |
|---|---|
| `src/AssetLibrarian.Core` | Scanning, import, packs, relations, projects, organise/undo, catalogue sync, previews |
| `src/AssetLibrarian.App` | The Windows app ([Avalonia](https://avaloniaui.net/) + [FluentAvalonia](https://github.com/amwx/FluentAvalonia)) |
| `src/AssetLibrarian.Cli` | `assetlib` command line (same engine, for scripting) |
| `unity/AssetLibrarianInbox.cs` | Unity Editor add-on (the app installs it into your project) |
| `tests/` | Unit tests |
| `tools/Screenshot` | Renders the UI headlessly to PNGs, for checking layouts without Windows |

Every push to `main` is tested and built on GitHub Actions, and published as a release with the installer
([Velopack](https://velopack.io/)).

## How it's made

Asset Librarian is an AI-coded project. All of the code, tests, build setup and docs were written by
[Claude](https://www.anthropic.com/claude), an AI model made by Anthropic. The human side of the project is prompting:
deciding what the app should do, describing bugs and changes, testing it on Windows, and reviewing and merging the
changes. No code was written by hand.

That is why the project leans on automated tests and on safety rules built into the code (see above). It also means
there will be bugs that only show up on real machines with real libraries, so reports from people using it are
especially useful.

## Contributing

This is a work in progress and feedback of any kind is welcome, including "this confused me".

- **Found a bug?** [Report a bug](https://github.com/SabreCodes/asset-librarian/issues/new?template=bug_report.yml).
  Your app version, Windows version and a screenshot help a lot.
- **Have an idea?** [Suggest a feature](https://github.com/SabreCodes/asset-librarian/issues/new?template=feature_request.yml).
- **Want to send code?** Pull requests are welcome, whether you write the code yourself or with an AI tool. Please keep
  the safety rules above intact, add a test for anything that moves files, and make sure `dotnet test` passes.

## Support the project

Asset Librarian is free and always will be. If it saves you time, you can say thanks here:

<a href="https://ko-fi.com/sabreware"><img src="https://storage.ko-fi.com/cdn/brandasset/v2/support_me_on_kofi_dark.png" alt="Support me on Ko-fi" height="36" /></a>
&nbsp;
[![Sponsor on GitHub](https://img.shields.io/badge/Sponsor-GitHub-ea4aaa?logo=githubsponsors&logoColor=white)](https://github.com/sponsors/SabreCodes)

## Licence

Asset Librarian is open source under the [MIT licence](LICENSE). The asset packs you import keep their own
licences: the app records them, it never changes them.
