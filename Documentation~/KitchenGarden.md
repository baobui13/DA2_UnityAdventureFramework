# Install and run Kitchen and Garden

1. Open a Unity 6.3 LTS project. For a local checkout, open **Window > Package Management > Package Manager**, click **+ > Install package from disk**, and select the package's `package.json`. For a published Git revision, use **Install package from git URL** with the repository URL and the release tag.
2. In Package Manager, select **Adventure Framework > Samples > Kitchen and Garden > Import**. Open `Assets/Samples/Adventure Framework/1.0.0-rc.2/Kitchen and Garden/README.md` for the play, save, load, Canvas, and build steps. For an existing import, open the folder corresponding to the version you imported.
3. Enable **Input System Package (New)** or **Both** under **Project Settings > Player > Other Settings > Configuration > Active Input Handling**. For a Linux player, install Linux Build Support for the Editor version you use.

Package Manager copies the mutable sample assets into your project. Generate the Game Catalog after import to resolve the scene paths in that project. The Canvas layout lives in `Game/Editor`, and the catalog refers to runtime scenes and definitions.

## Version matrix

| Component | Version or target | Evidence |
| --- | --- | --- |
| Adventure Framework | 1.0.0-rc.2 | Sample distributed with this package manifest. |
| Unity Editor | Minimum Unity 6.3 LTS (6000.3) | Local UPM installation, sample import, and Linux build verified in a clean consumer on 6000.3.25f1. |
| Input System | 1.20.0 | Installed by UPM. Use **Process Events In Dynamic Update**. |
| Newtonsoft Json | 3.2.2 | Installed by UPM for save slot serialization. |
| Desktop player | Ubuntu x86-64, StandaloneLinux64 | Build and save/load are verified on the primary Editor version. Other desktop targets have no recorded verification. |

## Build with the Unity CLI

Enable the three sample scenes using the imported README. Set the paths for your Editor and project in the commands below. Use `-adventureProfile` with the profile asset path to use its effective Scene List. When omitted, the wrapper uses the global Scene List.

```sh
unity_editor='/path/to/6000.3.25f1/Editor/Unity'
project='/path/to/your/Unity project'
game='Assets/Samples/Adventure Framework/1.0.0-rc.2/Kitchen and Garden/Game/KitchenGarden.asset'
output="$(mktemp -d)/KitchenGarden.x86_64"

"$unity_editor" -batchmode -nographics -projectPath "$project" -buildTarget Linux64 \
  -executeMethod DA2.AdventureFramework.Editor.AdventurePlayerBuild.GenerateFromCommandLine \
  -adventureGame "$game"

"$unity_editor" -batchmode -nographics -projectPath "$project" -buildTarget Linux64 \
  -executeMethod DA2.AdventureFramework.Editor.AdventurePlayerBuild.BuildFromCommandLine \
  -adventureGame "$game" -adventureOutput "$output"
```

Both commands return a nonzero exit status on failure. Build writes `.adventure-build.json` beside the supplied output path. A C# custom builder can call `AdventurePlayerBuild.BuildFromOptions(gameConfigPath, options)` with the ordered asset paths in `options.scenes`, starting with Bootstrap, and a non-empty `options.locationPathName`.

See the [Unity 6.3 package sample documentation](https://docs.unity3d.com/6000.3/Documentation/Manual/cus-samples.html) and [Build Profiles documentation](https://docs.unity3d.com/6000.3/Documentation/Manual/build-profiles.html).

See the [0.1.0 clean-install check](KitchenGarden-Quickstart-Proof.md) for the prior trial's Git revision, Linux player build, and save/load restart results. See the [upgrade guide](Upgrade-Guide.md) if your project already has an imported sample.

## Dialogue

1. Create a **Dialogue** asset from **Create > Adventure Framework > Dialogue**. Give the asset a Dialogue ID, set its Entry Node ID, and add nodes. Use unique node IDs and choice IDs that are unique within their node.
2. For a line with no choices, set **Next** to a node ID or `End`. For a line with choices, set **Next** on each choice. Give every reachable node an unconditional path to `End` or a node with **Can Close** enabled. An unconditional choice on that path needs an empty Conditions list and an empty Effects list.
3. Add the asset to **Dialogues** in Content Config. In an NPC's Object Inspector, add **Start Dialogue** as the last action and enter its Dialogue ID. **Open Dialogue** locates the asset.
4. Add choice conditions and synchronous effects such as **Set Flag**. Use **At Least** for inventory quantities and **Equals** for the other comparisons. To persist a progress marker with the effects, enter a stable Progress ID. Generate the Game Catalog before previewing or building.

The Caretaker uses `heardHint` to show a reminder after the first hint. Choosing the first hint also records `caretaker/hint-heard` in the slot. Saving returns **Busy** during dialogue. A successful load restores committed state and closes the conversation.

Players with dialogue read schema 1 slots and start with empty dialogue progress. The next save writes schema 2. Older players reject schema 2. When renaming a shipped dialogue or progress ID, increase the Game Config's Content Version and add a mapping for each changed pair in a Content Migration asset. Each destination dialogue in a migration step can receive progress from one source dialogue.

See [Extend NPC dialogue](Dialogue.md) for shared conversations, diagnosing assets, custom views, and published content changes.
