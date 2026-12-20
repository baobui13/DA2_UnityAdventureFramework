# Kitchen and Garden

Open **Window > Adventure Framework > Validate Game** and assign the imported `Game/KitchenGarden.asset` to **Game Config**. In Unity 6.3, enable **Input System Package (New)** or **Both** under **Project Settings > Player > Other Settings > Configuration > Active Input Handling**. Restart the Editor if Unity prompts you.

## Play and save

1. Click **Generate Game Catalog**, then **Preview**. In Game view, click **New Game**.
2. In Kitchen, click the gold **Brass Key** on the left. Select **Brass Key** in the inventory, then click the brown **Back Door** on the right. The key is consumed and the door turns green.
3. Click the green door to enter Garden. Open **Save / Load** and click **Save** in an empty slot. Check for the saved confirmation.
4. Click **Close slots**, then click the blue **Return Gate** on the right to return to Kitchen. Open **Save / Load** and click **Load** in the same slot. Check that you return to Garden and the inventory remains empty.

If you reopen Preview or restart the player, click **Load** in the same slot directly from the opening menu. When saving into an occupied slot, confirm **Overwrite**.

## Talk to Caretaker

1. Click the teal **Caretaker** in the Kitchen and ask **Where is the key?**. Read the hint and choose **End conversation**.
2. Save to a slot, restart the player, and load that slot.
3. Talk to Caretaker again. The conversation offers a reminder after the hint has been heard.

`Game/CaretakerDialogue.asset` defines the conversation. The **Start Dialogue** action on Caretaker's rules opens it. For editing and save compatibility, see **Dialogue** in the package guide at `Documentation~/KitchenGarden.md`.

## Open the Canvas or build

- To view both scenes and their rules, open **Window > Adventure Framework > Game Setup**, assign `KitchenGarden.asset` to **Existing GameConfig**, and click **Open Existing**.
- For a Linux player, enable `Game/Bootstrap.unity`, `Game/Kitchen.unity`, and `Game/Garden.unity` in **File > Build Profiles**, in that order. Use either the global Scene List or the override Scene List of your Linux profile. Choose the matching **Build Profile** in **Validate Game** or leave it empty to use the global list. Click **Build Adventure Player** and choose a new output path ending in `.x86_64`.
- After changing a scene, save it. If you used **Edit Scene Art**, click **Prepare for Play** before saving. Generate the catalog again after changing gameplay data or moving scenes.

See [asset provenance](ASSET-PROVENANCE.md) for the source of the artwork, audio, and scene assets.
