# Project import list (JSON)

**Tools > Send files from a list** reads this format and copies the listed files from your original archives into a
Unity project. You can write one by hand, or ask an AI assistant to make one from your asset catalogue.

```json
{
  "format": "asset-librarian-project-import",
  "formatVersion": 1,
  "project": { "name": "My Game", "alsoKnownAs": ["MyGame"], "engine": "Unity" },
  "archiveRoot": "D:\\Archives",
  "groups": [
    { "id": "props", "name": "Props", "enabled": true, "about": "Crates and barrels." }
  ],
  "sources": [
    {
      "name": "Example Pack", "kind": "unitypackage",
      "container": ["Maker/Example Pack.zip", "Example Pack/Example.unitypackage"],
      "files": [
        { "path": "Assets/Maker/Crate.prefab", "guid": "0123456789abcdef0123456789abcdef", "size": 2810, "groups": ["props"] }
      ]
    },
    {
      "name": "Example Sounds", "kind": "archive", "container": ["Sounds.zip"],
      "files": [ { "path": "wav/door.wav", "to": "Assets/Audio/door.wav", "size": null, "groups": ["props"] } ]
    },
    {
      "name": "My own models", "kind": "loose", "container": [],
      "files": [ { "path": "Mine/Table.fbx", "to": "Assets/Mine/Table.fbx" } ]
    }
  ]
}
```

- **project**: matched by name (or `alsoKnownAs`) to a Unity project set up on the Projects page. If none fits, you pick
  one. Use `projects` (a list) to send the same files to several.
- **archiveRoot**: the folder the archives are in. If it isn't there, the app asks for it.
- **groups**: a file is sent when at least one of its groups is on. `enabled` is only the starting choice.
- **container**: the chain of archives to open, starting from `archiveRoot`. `.zip`, `.rar` and `.7z` work.
- **kind**
  - `unitypackage`: the last container is a Unity package. Files are found by `guid` and written to `path` with their
    `.meta`. If the project already has that guid anywhere, its copy is kept.
  - `archive`: `path` is the file in the archive, `to` is where it goes in the project.
  - `loose`: the same, for a file under `archiveRoot`.
- **size** (optional): unpacked size in bytes. A different size is reported, and the file is still sent.

Files can go into `Assets/` or a folder of your own beside it (such as `ArtSource/`), never into Unity's own folders or
hidden ones. Nothing is overwritten and the archives are never changed. Fields the app doesn't know are ignored.
