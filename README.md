# DA2_UnityAdventureFramework
A Unity package for building point-and-click adventure games with visual authoring, interaction rules, inventory, animation, audio, dialogue, and persistent game state.

Import **Kitchen and Garden** from this package's **Samples** tab in Package Manager to play the demo, inspect its Canvas, or build a Linux player. [Install and run the sample](Documentation~/KitchenGarden.md).

See the [1.0.0-rc.3 release notes](Documentation~/Release-Candidate.md), [upgrade guide](Documentation~/Upgrade-Guide.md), and [changelog](CHANGELOG.md).

For package verification, see [Run the Linux test player](Documentation~/Linux-Test-Player.md).

## Preview a blank game

Choose **Blank** for an empty scene. **Puzzle Room** and **NPC Dialogue** include their own interactions and require the default devices and menu. [Create, play and recover a game](Documentation~/GameSetup.md).

In **Window > Adventure Framework > Game Setup**, enter a name and select **Create Adventure Game**. The defaults add an orthographic camera and an AudioListener under the inactive Gameplay root. **Default UI** creates a local panel and theme for the New Game menu. No sample import is required.

In **Game Setup**, select an existing game or inspect its **ContentConfig**. Save pending changes first. Drop a saved library or dialogue into an empty field, or choose **Create & Assign**. **Add Dialogue** appends a new conversation. Undo keeps the asset file. To recover a partial assignment, drag the reported file into the indicated field. Use **Check Setup** and **Open Validate Game** to verify the catalog.

- With **Self-managed**, Preview starts Entry automatically. Provide your own interface.
- If you clear **Add 2D Camera & Listener**, select **Open Entry**. Add an active child under Gameplay with one enabled Camera and one enabled AudioListener. Leave Gameplay inactive and save the scene before generating the catalog.

Save your edits. Select **Open Validate Game** and check the Game Config field. Choose **Generate Game Catalog**, then **Preview**. With Default UI, press **New Game** to enter the empty scene.

## Try the Adventure Canvas

Use Unity 6.3 LTS or later. The primary development version is **6000.3.25f1**.

1. Open the test project in Unity. In **Window > Package Management > Package Manager**, click **+** in the toolbar and choose **Install package from disk** and select this repository's `package.json`.
2. Open **Window > Adventure Framework > Game Setup**. Enter a name and choose a parent folder under `Assets`, then select **Create Adventure Game**. Use **Open Existing** with the new `GameConfig.asset` to open its Canvas. Select **Check Setup** to inspect Entry, UI and the catalog. Save dirty scenes before checking. Use **Locate Entry** or **Locate Bootstrap** to find the scene, **Open Fix** to follow a validation diagnostic, and **Check Global Scene List** for exclusions. Select a specific build profile in **Open Validate Game**. Use **Repair Setup** to review missing structure, devices and menu components. Select the existing PanelSettings asset when restoring a missing menu. Choose **Apply Repair** to save the listed scenes or **Cancel** to discard the preview. Resolve duplicate devices and broken bindings in the scene first.
3. In **Project Games**, compare the config and Entry paths, select a row or set **Existing GameConfig**, then choose **Open Existing**. Selection alone leaves the Canvas unchanged. **Refresh** updates the list. Use **Repair Setup** for a missing workspace. If two games share a GameId, they may use the same saves even though their files are listed separately.
4. **Adventure Canvas** reopens the last workspace that opened successfully. Each workspace keeps its own pan, zoom and Snap settings. The list uses the local opening time of each config and follows its GUID after a move. New games start with an Entry scene in their `Scenes` folder. Use **Scene folder** to select a different scope.
5. Use **New Scene** to create `Kitchen` and `Garden`, or use existing scenes. Drag a node header to move it, drag its lower-right corner to resize, middle-drag or hold Space and left-drag to pan, and scroll to zoom. Shift-click or drag a selection box to select multiple nodes. **Frame All** brings the nodes into view. Node layout for a new game is saved in its `Editor/AdventureWorkspace.asset`.
6. Select a node to open its scene additively or rename it. Rename or move a scene from the Project window to check that its node keeps the same position. Moved or deleted scenes can be inspected through their node status.

Right-click empty canvas space and choose **New Scene** to create the next available numbered scene (`scene1`, `scene2`, and so on) in the scope folder. Its node appears at the click position. Right-click a node for **Open Additive**, **Rename**, **Position** (enter X/Y or snap to the grid), and **Delete Scene**. Deletion asks for confirmation and moves the actual scene asset to the trash.

Select **Register Scene** to add a scene to the game's content. Open it additively and choose **Setup Gameplay Scene** to configure an inactive gameplay root and its bindings. Choose **Edit Scene Art** to enable the root while editing. Choose **Prepare for Play** and save the scene to persist the inactive root. Use **Relink Scene** on a missing scene to keep its gameplay ID and select a replacement asset.

To draw a presentation link, use **Presentation Link → Start Here** on the source node and **Connect Here** on the destination node. Select a line to inspect it or select **In/Out** on a collapsed group to choose among its links. **Hide Scene Node** hides a scene from the graph, and **Hidden** shows it again.

Each workspace saves group sizes, collapsed state and presentation links. Pan, zoom and Snap are personal view preferences.

To discover the package's Edit Mode tests in a consuming project, add `com.da2.adventure-framework` to the project's `testables` array, then open **Window > General > Test Runner**.

## Find a node or fix a diagnostic

1. Search **Current Canvas** for visible nodes. Choose **Whole Workspace** to include hidden groups, closed scenes in the scope folder and scenes registered with this game. Enter a name, ID, prefab path, action or cue. **Stop** pauses between scenes. **Retry** reads missing results. Each page shows up to 25 matches.
2. Click a match or press Enter on it. A **Temporary** card is read-only. Use **Open for Editing** to open the scene additively and check the target again. Resolve duplicate IDs before editing.
3. Use **Validate** for the same Preview report as Validate Game. Choose an issue to look up its owner, or **Select source asset** if the owner is ambiguous. Run **Validate** again when the report says **Out of date**.
4. Use **Frame Selection** for one or more selected cards. **Back** restores the previous view and results while keeping your edits and open scenes. Narrow windows place extra commands under **More**.

## Author prefabs and scene objects

### Edit directly on the graph

Click **Edit** on a node header or right-click **Edit Node**. One editor opens under the title at a time. **Done** restores the sidebar without changing the saved node size. Use **View → Presentation Mode** to hide the toolbar and sidebar for screenshots. Press **Esc** in the viewport to return.

- **Scene** (blue). Open a registered scene additively, drop a prefab asset into **Prefab** and choose **Add object to scene**. Rename, registration and entry commands use the existing scene tools.
- **Object** (teal). Select **State** or edit **Default state** and press Enter. **Owner scene** moves a registered object and its children to another open registered scene. Moving checks scene bindings. Rules keep their object identity. Save affected scenes after editing.
- **Layout links** (blue). Drag the right socket onto another node. Expand **Layout links** to remove a connection. These wires have no gameplay effect.
- **Gameplay links** (mint). Open **Click** or **UseItem**, expand a condition or action and drag its **Drag to Object** or **Drag to Scene** handle to a compatible node. Use **Clear Link** to review changes. Esc cancels a drag. Gold indicates selection.

Select a Scene Node in the Adventure Canvas and choose **Objects** from its inspector or context menu.

1. Choose **New Prefab** to save an empty prefab under `Assets/`, or use **Browse Prefabs** to select an existing prefab or variant.
2. Use **Edit Prefab** to add shared components in Prefab Mode. Return to the scene, and choose **Open Scene Additive** if the destination is closed.
3. Enter an optional instance name and choose **Place Object**. In a game workspace, register the selected scene and run **Setup Gameplay Scene** before placing. The instance goes under that scene's gameplay root, with its own ID and prefab overrides. Save the destination scene to persist the placement.
4. Select an object in the list to locate it in the Hierarchy. Edit Unity components in the Inspector, or use **Rename**, **Duplicate Object**, and **Delete Object** in the Objects window. Use **Assign New ID** on a chosen copy if an external duplication created a conflict.

Use **Filters** to combine **Registered**, **Has rules**, a source **Prefab**, and **Errors**. Run **Validate** first to enable Errors. A change to game data disables that filter until the next validation. **Clear Filters** restores the graph. **Current Canvas** searches the visible cards. **Whole Workspace** also reads closed scenes and ignores the filters. Select a result to frame it, then use **Back** to restore the previous view.

Card headers show registration and errors. **E?** means validation has not run, **Old** means the report is out of date, and **?** means the scene has not been read. Expand a scene and zoom to 75% or higher to see details. Select an object to see all indicators in the inspector, including those that do not fit on the card. Select **PlayAudio** to locate the action that uses a cue.

Click **+** in a Scene Node header or choose **Expand Scene** to see its Object Nodes inside that Scene Node. Click **−** to collapse it. More than one scene can stay expanded. Use **Open Additive** on a closed scene to load its objects.

The expanded frame follows its Scene Node and fits its child nodes. Drag or resize children to save their graph layout independently of the scene transforms. Select a child to find its GameObject in the Hierarchy or use the Canvas inspector to rename, duplicate, or delete it. Objects created directly in the Unity Hierarchy appear automatically, including children and inactive GameObjects. Canvas and Hierarchy reflect each other’s selection, naming, duplication, and deletion. Project-only prefab assets appear after you place an instance in a scene. Save the scene to make new nodes eligible for persistent layout, or use **Register Adventure Object** to assign a gameplay ID and arrange the node immediately.

Shift-click saved nodes with the same parent and right-click to lock positions, align left, distribute gaps, or arrange a grid. Locked nodes can still be resized. Edit **Group note** and **Scene image** in the scene inspector. Clear the text and apply to remove a note.

Open **View** to manage bookmarks, enable the minimap, or turn on thumbnails. Use **Back** after jumping to a bookmark or clicking the minimap. Thumbnails appear on visible cards at least 212 × 96 units at 75% zoom or higher. These view options are local to each workspace. Opening an older workspace upgrades its layout to schema 3.

## Author interaction rules

1. Select a registered Object in the Canvas and choose **Create Object Rules…**. Add rules under **Click** or **UseItem**, then configure conditions and actions in evaluation order.
2. To set a scene or object reference, drag the action's port to a registered destination. You can also choose **Choose on Canvas** and use **Gameplay Link → Connect Here** from the destination's context menu. Use **Clear Link** or **Edges → Remove Link** to replace the destination, explicitly target **This Object** where compatible, or delete just that action or condition. Deleting the last condition makes a rule unconditional. An enabled rule needs at least one action.
3. Save the authoring assets and select the Game Config in **Window > Adventure Framework > Validate Game**. Click **Generate Game Catalog** to bind the runtime data to Bootstrap, then click **Preview** to play the entry scene.
4. To build a Linux player, put Bootstrap first and enable every registered scene in the effective Scene List. Click **Build Adventure Player** in **Validate Game**. [Sample build instructions](Documentation~/KitchenGarden.md)

## Find and change references

Open **Edges → Scan links** to include closed scenes. A file or stale result is a snapshot. Selecting a gameplay link opens its scene additively and checks the owner, rule and member before focusing the field. Hover over a line for its trigger and step. Click overlapping lines to choose a source. Removing a presentation line leaves the rules intact.

Select a node before opening **Edges** to enable **Only selected node**. It includes incoming and outgoing links, including children of a scene. Combine it with **State Change**, **Scene Transition** or **Errors**. **Reset links** clears both filters for this window.

1. Open **Find Usages** on the Canvas, a node, or a rule field. Choose a type and enter an ID, including a broken ID. Animation cues also need the target object ID.
2. Select **Refresh / Retry** if the scan is incomplete or stale. The scan reads registered scenes and linked content, including inactive objects and disabled rules. Select a result to open its source. Counts separate direct fields from implicit uses and shared contexts.
3. Expand **Rename ID / Retarget Selected**. Rename requires all direct references and updates the definition and its mirrors. To redirect only selected fields, enter an existing ID and choose **Preview Retarget Selected**. Shared fields affect every listed context. Animation cues support lookup only.
4. For a released save key, enter the source version and prepare migrations to the current content version first. Include all released dialogue progress IDs. Confirm unpublished content only if no released saves depend on it.
5. Review the files and any scenes that must open. **Apply** creates one Undo step. Save the listed assets and scenes explicitly, validate the game, and regenerate the Game Catalog.
