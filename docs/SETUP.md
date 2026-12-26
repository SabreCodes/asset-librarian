# Asset Librarian: setup, click by click

## 1. Install

1. Open the [latest release](https://github.com/SabreCodes/asset-librarian/releases/latest).
2. Under **Assets**, click **AssetLibrarian-win-Setup.exe** to download it, then double-click it.
3. Windows may show "Windows protected your PC", because the installer isn't code-signed.
   Click **More info**, then **Run anyway**.
4. It installs for your Windows user (no admin needed) and adds Start menu and Desktop shortcuts.

**Prefer a classic installer?** Download the **.msi** from the same release instead. It shows the licence, then asks
whether to install for just you (no admin) or for everyone on the PC (needs admin). It adds the same two shortcuts.

**Shortcuts:** to remove or bring back the Desktop or Start menu shortcut, open **⚙ Settings**, find **Shortcuts** and
tick or untick it. The change happens straight away and stays after updates.

**Updates:** when a new version has downloaded in the background, **⬆ Restart to update** appears in the bottom-left
corner. Ignore it and the update installs the next time you open the app. **Check for updates** (same place) checks now.

Prefer no install? Download **AssetLibrarian-win-x64.zip** instead, extract it and run `AssetLibrarian.exe`.
That copy doesn't update itself.

## 2. First run

The setup page asks for:
- **Your main library folder**: where your assets live (or should live). The app keeps its own data in a hidden
  `.assetlibrarian` folder inside it: don't delete that, it holds the catalogue and the undo log.
- **Projects** (optional): your Unity project folders, the ones that contain `Assets` and `ProjectSettings`.
  Tick **It has a GitHub repo** for a project whose asset list should go to its repo (the app reads it from the
  project's git settings when it can). A step-by-step guide then shows how to make a GitHub token.
- **Other libraries** (optional): more asset folders, for example on another drive.
- **Archives to import** (optional): zips, .blend files and so on.

## 3. Everyday use

- **Import**: on the Import page click **📥 Import…** (the arrow next to it picks one file type: zips, .blend,
  .unitypackage, sounds and so on). Each pack gets a review: files are grouped by type (click a heading to fold it),
  **Only .fbx** keeps one model format, and you check the licence (required), name, who made it (tagged `Author/…`),
  where it came from (tagged `Vendor/…`), tags and where it goes, then import. Click a model to preview it; .blend
  files preview too when Blender is installed.
- **Single files** (a few sounds, an FBX): after picking them, choose one new pack for all of them, one pack per
  file, or add them to a pack you already have. They are copied in; the originals aren't changed.
- **Variations**: in the review, select a model and tick its other versions below the preview. In the Library,
  **🔗 Link other variations…** does the same for models already imported, and shows how many each has.
- **Tools** page: Tidy up, Duplicates, Split .blend files, Split FBX/OBJ files (one FBX per model, into a
  "(split)" folder), Synty downloads, and the Author and vendor tag fix for packs imported by older versions.
- **Smart tagging** (Tools page): tags every asset from its name, folders, pack name, the pack's readme and the
  files around it. **Preview smart tags** lists each tag with how many files get it and why; untick any you don't
  want, then **Add ticked tags**. It only adds tags, never changes yours. **↶ Revert all smart tags** takes them all
  back off. In the Library, the **✨ smart** button beside an asset's tags shows its smart tags; ✕ removes one and it
  won't be suggested for that file again.
- **Smart tagging with your own AI (optional)**: in **Settings > Smart tagging AI service**, pick the service type
  (OpenAI-compatible covers most, including Ollama or LM Studio on your own PC; or Anthropic), paste its address,
  model name and your API key, click **Test**, then **Save settings**. Then tick **Also ask my AI service** on the
  Tools page. Only file names, folders and pack names are sent, never the files. Your service may charge per
  request, so the app asks first when it would send more than 5 requests.
- **Library**: search, filter and preview. Models: drag to turn, right-drag to move, scroll to zoom,
  double-click to reset.
- **Send to a project**: select assets, then **🎮 Add to <project>**. Their textures and materials come along.
  The **Projects** page shows what's linked, **Sync** puts back anything missing, and **Remove** takes the copies out.
- **Send files from a list** (Tools page): **Open a JSON list…**, check the project, groups and licences, then **Send**.
  Files come straight from your original archives, which are only read. Sending the same list again adds only what's
  missing. The **Projects** page lists each source and can take its files out. Format: `docs/IMPORT-LIST.md`.
- **Delete**: **🗑 Delete** (or the Delete key) moves files to `_ToDelete`. The **Delete list** page has
  **Put back** and **Delete permanently**.
- **.blend files** need Blender (free, blender.org). The app finds it, or you can set the path in Settings.

## 4. Optional: let an AI agent read your catalogue

This uploads **lists** of your assets (names, sizes, packs, licences) to GitHub repos of yours, so an AI agent such as
Claude can check what you already have even when your PC is off. Asset files are never uploaded, and nothing is
uploaded until you set this up. The app never uploads anything to its own repo.

**Where the lists go** (use either or both)
- **Master catalogue repo** (optional): one private repo of yours. It holds every library (`libraries/<name>/`) and every
  project that doesn't have a repo of its own (`projects/<name>/`), each in its own folder.
- **A project's own repo** (optional): a project's list can go to that project's repo instead. On the **Projects**
  page, open **AI catalogue for this project**: **Use the project's repo** fills it in when the project folder is a
  GitHub clone, then click **Save**.
- Everything goes on a branch called `asset-catalogue`, kept apart from your code: it doesn't show up in your code's
  branches, pull requests or ZIP downloads.

**Setup**
1. Make a token: on GitHub, your profile picture > **Settings** > **Developer settings** > **Personal access tokens** >
   **Fine-grained tokens** > **Generate new token**.
   - **Repository access**: **Only select repositories** > pick the master repo and any project repos.
   - **Permissions** > **Contents**: **Read and write**.
   - Click **Generate token** and copy it (it starts with `github_pat_`; GitHub shows it only once).
2. In the app: **Settings** > **AI catalogue**: paste the token, fill in your **GitHub account** (your user name) and,
   if you want one, the **Master catalogue repo** name. Leave the master repo empty to use only your projects' repos
   (then only project lists are uploaded, not your whole library).
3. Want a master repo but don't have one yet? Make a private one on github.com (top right **+** > **New repository**), then add it to the
   token. **Create it for me** can try instead, but a token limited to selected repos usually isn't allowed to
   create repos; if so the app says so and you make it on github.com.
4. Click **Test** (it checks the token and every repo it would upload to), then **Save**. To upload, use **☁ Sync catalogue to GitHub** in the Library page's menu.
5. Give your AI agent read access to those repos and tell it to look at the `asset-catalogue` branch.

The token is stored encrypted with your Windows login, so only your Windows account can read it.
