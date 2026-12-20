# Upgrade Adventure Framework

To upgrade from **0.1.0** or **1.0.0-rc.1**, close Play Mode, save the project, and keep a project revision or backup that includes the previous package reference and authored assets.

## Existing games

1. Install **1.0.0-rc.2** using Package Manager or the consumer's `Packages/manifest.json`. Reopen Unity when it asks to switch input backends. Check that Package Manager resolves the new version. [Install the candidate](Release-Candidate.md)
2. Open the existing Game Config and workspace. Keep the Game ID, stable scene and object IDs, and asset `.meta` files. Keep the game's content version when shipping only the package update.
3. In **Validate Game**, generate the Game Catalog from the saved assets, then check the effective Build Profile. Keep Bootstrap first and enable every registered gameplay scene. Build a new player and load a copy of an existing slot.

If game content changes as part of the upgrade, supply an explicit migration for changed IDs or defaults before raising the game's content version. Review the target game on both the source and upgraded players before distributing a content change.

## Imported Kitchen and Garden sample

An imported sample is already a set of project assets. Keep using its existing versioned folder when upgrading an edited copy. Its scenes and Game Config remain the input to Catalog generation and the Build Profile. Try the shipped RC sample in a fresh test project, since each packaged version uses the same Unity asset GUIDs.

## Save slots and rollback

On Linux, slots are stored in the player's Unity persistent data location under `AdventureFramework/<gameId>`. Preserve the player's Company Name and Product Name as well as its Game ID to keep using the same location. With the player closed, copy the save directory before testing an update. Keep the backup with the matching player and project revision if you need to return to the previous package. [Unity persistent data paths](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/Application-persistentDataPath.html)

For packages with dialogue support, the reader accepts schema 1 slots and the next save writes schema 2. Back up a schema 1 slot with the previous player before verifying the upgrade. [Dialogue progress and content migration](Dialogue.md#change-a-published-conversation)
