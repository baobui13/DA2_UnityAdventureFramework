# Game Setup

## From Blank to Preview

1. Save open scenes and assets in Edit Mode. Open **Window > Adventure Framework > Game Setup**. Choose **Blank**, a unique name and a writable parent under Assets. Review the proposed paths before choosing **Create Adventure Game**.
2. Keep **Add 2D Camera & Listener** and **Default UI** to start with a menu. **Self-managed** starts Entry automatically. If you turn off the devices, click **Open Entry**. Add an active child with an enabled Camera and AudioListener under the inactive Gameplay root. Save Entry. Missing devices block generation.
3. Select the game's config and use **Open Existing** for its Canvas. Save changes and choose **Check Setup**. A new game still needs a catalog. Select **Open Validate Game**, verify Game Config, run **Validate Preview**, fix source errors and select **Generate Game Catalog**.
4. Choose **Preview** and click **New Game** with Default UI. An empty view is expected in Blank. Check that Entry is active. Stop Play Mode before editing. Regenerate after source changes.

## Find and repair a game

- In **Project Games**, use **Refresh** after moving files. Compare config and Entry paths before opening. Selecting a row alone leaves the current Canvas open. Games with the same GameId may share saves.
- Use **Locate Entry**, **Locate Bootstrap** or **Open Fix** for the selected game. **Check Global Scene List** checks global settings. Verify the intended build profile separately with Bootstrap first and all registered scenes enabled.
- For missing structure, review **Repair Setup** and choose **Cancel** or **Apply Repair**. Reopen the review if sources change. Use **Add missing Camera / AudioListener** for manual setup. Select the saved panel in **Existing panel** and enable **Restore default menu**. Restore its theme from version control if missing. Resolve duplicate devices, disabled parents and incorrect bindings manually. Check again. A second repair should list no changes.
- After a partial write, inspect the reported step and files. Restore missing assets with their original .meta files and move unrelated files out of reserved paths before retrying. Keep existing game IDs. Legacy games retain their original menu behavior. If an older Entry contains only Gameplay, add the devices in step 2 and regenerate before starting Preview.

## Check a Linux build

In **Validate Game**, select the Build Profile and use **Validate Selected Profile**. If Entry is excluded, enable it in the profile’s Scene List. Keep Bootstrap first. Save the profile, validate again and select **Build Adventure Player**. Use a fresh output directory outside Assets and Packages. Review the .adventure-build.json file beside the executable for the actual scenes and diagnostics.

## Content and workspace

Save edits before assigning State, Audio or Dialogue in Content. Drop an existing asset into an empty field or use **Create & Assign**. **Add Dialogue** appends a conversation. Check which games share the content before confirming. Undo removes the assignment and keeps the file. Redo restores the link. If assignment fails after creation, drag the reported file into the original field.

**Reset Local Preferences** clears local opening history and resets the current Canvas view and Snap after confirmation. Other workspace views and shared node positions survive. Reopen the desired config with **Open Existing**.

## Play a template

Choose a template before creation. Both interactive templates require the camera, listener and Default UI. Switching back to Blank restores your choices. Follow the same catalog and Preview steps for each new copy.

- **Puzzle Room** — click Door (Locked), Switch (Power on), Door (Open). Start a new game to reset power.
- **NPC Dialogue** — click Guide, finish the conversation and click Guide again.

Repair restores setup structure only. If creation stopped halfway through a template, keep the reported files for inspection and create a fresh copy under a new name to get all rules.

## Choose where a door leads

1. In the destination scene, create a Transform under the inactive Gameplay root for each camera view. Position and rotate it in world space. Keep anchors outside the camera and player hierarchies.
2. Select **Adventure Scene Entry** and add a **Destination Point** with **+**. Give it a label such as West and assign **Camera Anchor**. If the scene has a **Player Root**, also assign a **Spawn Anchor** on every point. The player moves first, followed by the camera. Scale and camera lens settings stay unchanged.
3. Save the scene. In the source object's Canvas rule, put **LoadScene** last, link the destination scene and click **Point**. Pick the label and ID for this door. **Default** keeps the authored pose. Same-scene actions accept only Default.
4. Save and regenerate the Game Catalog before Preview or Build. Existing scenes and rules without points use Default. Regenerate older catalogs once for the new fingerprint.

Renaming or reordering points preserves IDs. Changing the scene through its link resets the point in the same Undo step. For bulk Replace, select Default first and choose a point after replacing the scene. If a point disappears, the picker retains the broken ID until you repair it. Select its destination in Scene Details to inspect the Entry. Save slots do not replay door poses.
