# Upgrade Adventure Framework

To upgrade from **1.0.0-rc.2**, close Play Mode, save the project, and keep a project revision or backup that includes the previous package reference and authored assets.

## Existing games

1. Install **1.0.0-rc.3** using Package Manager or the consumer's `Packages/manifest.json`. Reopen Unity when it asks to switch input backends. Check that Package Manager resolves the new version. [Install the candidate](Release-Candidate.md)
2. Open the existing Game Config and workspace. Keep the Game ID, stable scene and object IDs, and asset `.meta` files. Keep the game's content version when shipping only the package update.
3. In **Validate Game**, generate the Game Catalog from the saved assets, then check the effective Build Profile. Keep Bootstrap first and enable every registered gameplay scene. Build a new player and load a copy of an existing slot.

If game content changes as part of the upgrade, supply an explicit migration for changed IDs or defaults before raising the game's content version. Review the target game on both the source and upgraded players before distributing a content change.

## Imported Kitchen and Garden sample

An imported sample is already a set of project assets. Keep using its existing versioned folder when upgrading an edited copy. Its scenes and Game Config remain the input to Catalog generation and the Build Profile. Import the RC3 sample in a fresh test project to try Caretaker. Packaged sample revisions share Unity asset GUIDs.

## Save slots and rollback

On Linux, slots are stored in the player's Unity persistent data location under `AdventureFramework/<gameId>`. Preserve the player's Company Name and Product Name as well as its Game ID to keep using the same location. With the player closed, copy the save directory before testing an update. Keep the backup with the matching player and project revision if you need to return to the previous package. [Unity persistent data paths](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/Application-persistentDataPath.html)

RC3 loads schema 1 slots with their saved state and empty dialogue progress. Loading leaves the original file byte-for-byte intact. The next save writes schema 2. Restore your schema 1 backup before rolling back to the RC2 player. [Dialogue progress and content migration](Dialogue.md#change-a-published-conversation)
