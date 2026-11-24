# DA2_UnityAdventureFramework
A modular Unity plugin for building point-and-click adventure games with visual tools for interactions, dialogue, inventory, animation, audio, and persistent game state — with full support for custom C# extensions.

## Try the Adventure Canvas

Use Unity 6.3 LTS or later. The primary development version is **6000.3.25f1**.

1. Open the test project in Unity. In **Window > Package Management > Package Manager**, click **+** in the toolbar and choose **Install package from disk** and select this repository's `package.json`.
2. Open **Window > Adventure Framework > Adventure Canvas**. It lists real scene assets under `Assets/Scenes` by default. Change **Scene folder** to use another project folder.
3. Use **New Scene** to create `Kitchen` and `Garden`, or use existing scenes. Drag a node header to move it, drag its lower-right corner to resize, middle-drag to pan, and scroll to zoom. **Frame All** brings the nodes into view. Node layout is saved in `Assets/Editor/AdventureCanvas/CanvasWorkspace.asset`.
4. Select a node to open its scene additively or rename it. Rename or move a scene from the Project window to check that its node keeps the same position. Moved or deleted scenes can be inspected through their node status.

Right-click empty canvas space and choose **New Scene** to create the next available numbered scene (`scene1`, `scene2`, and so on) in the scope folder. Its node appears at the click position. Right-click a node for **Open Additive**, **Rename**, **Position** (enter X/Y or snap to the grid), and **Delete Scene**. Deletion asks for confirmation and moves the actual scene asset to the trash.

The initial slice covers scene authoring and layout. Edge authoring and runtime scene transitions are later milestones.

To discover the package's Edit Mode tests when installed from a local path, enable `com.da2.adventure-framework` in the test project's `testables` array, then open **Window > General > Test Runner**.
