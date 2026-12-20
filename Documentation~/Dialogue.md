# Extend NPC dialogue

## Add a conversation

1. Register the NPC as an Adventure Object. Create a **Dialogue** asset under **Create > Adventure Framework > Dialogue** and assign it to **Dialogues** in the game's Content Config.
2. Set a unique Dialogue ID and an Entry Node ID. Give each node a stable ID and each choice an ID that is unique within that node. Set **Next** on a line without choices, or set **Next** on each choice. Use a node ID or the exact value `End`.
3. Give every reachable node a way to exit even when its guarded choices are hidden. Enable **Can Close**, or use an unconditional choice with no effects on a route to `End`. A line with a **Next** button can also be part of that route.
4. Add **Start Dialogue** as the final action of the NPC's rule and enter the Dialogue ID from Content Config. Save the assets and scenes, then run **Generate Game Catalog** before previewing or building.

## Add conditions and effects

Caretaker in Kitchen reads the Bool flag `heardHint`. The first hint requires `false`, sets the flag to `true`, and records the progress ID `hint-heard`. On the next visit the first choice is hidden and the reminder is visible. The **Goodbye** choice is always available.

Choice conditions use the same operands as interaction rules. Use **At Least** with **Has Item** and **Equals** for the other condition kinds. **Selected Item Is** checks the item used to start the conversation and whether it is still in the inventory. An empty Object State operand targets the NPC whose rule opened the dialogue. A shared dialogue using this operand needs a compatible state on each NPC that opens it.

Choice effects can give or consume an item, set a flag, or set an object state. The runner checks a choice when it displays it and when the player submits it. Effects and the optional progress ID commit together. If an effect fails, the runner keeps the same node and state, so the player can choose another option or close the dialogue.

## Use a game-specific dialogue view

Read `AdventureBootstrap.Dialogue.View` for the active line, available choices, and `CanAct`. Submit the view that the player saw to `TryChoose(view, choiceId)`, `TryContinue(view)`, or `TryClose(view)`. Refresh from the session after advancing. Read the latest view after a stale response. Keep text lookup and presentation in the view, with node IDs and choice IDs as the input to that lookup.

The session holds world input and Save while it is active. A rejected load or a load that rolls back to the source keeps the current dialogue and state. A successful load, New Game, or recovery from a lost scene clears the active dialogue. The save contains the committed progress and state.

## Find and fix asset diagnostics

| Diagnostic | What to fix |
| --- | --- |
| `DIALOGUE_DEFINITION_MISSING`, `DIALOGUE_ASSET_UNAVAILABLE` | Open Content Config or the flagged definition. Remove an empty slot or assign a saved runtime asset outside `Editor` and `StreamingAssets`. |
| `DIALOGUE_ID_DUPLICATE` | Remove the duplicate reference or assign a distinct Dialogue ID and update the matching rules. |
| `DIALOGUE_GRAPH_INVALID`, `DIALOGUE_CHOICE_INVALID` | Use **Open Fix** to reach the definition and the reported node, even if the asset moved within the project. Check the entry, choice IDs, destinations, escape route, or operand named in the report. |
| `DIALOGUE_RULE_TARGET_MISSING`, `DIALOGUE_RULE_NOT_TERMINAL` | Update the rule's Dialogue ID or place **Start Dialogue** last. A disabled rule reports a warning. |
| `DIALOGUE_NODE_UNREACHABLE` | Link the node from the entry if players should see it. Build can continue with this warning. |
| `CATALOG_STALE` | Save the changes, then generate the Game Catalog again. |

## Change a published conversation

A progress ID belongs to a dialogue. Saving records the last progress ID committed for that dialogue. You can rewrite lines or choice labels while preserving their IDs. Keep a stable progress ID when it still represents the same milestone. When that milestone moves to a different Dialogue ID or progress ID, increment **Content Version** and map the old pair to the new pair in a **Content Migration** asset. A destination dialogue receives progress from one source dialogue per migration step. If you retire a branch with progress that must remain readable, keep its progress ID on a choice in a structurally valid, unreachable node until your migration maps that marker. Invalid operands in that node produce warnings. If you reconnect it to the entry graph, fix those operands before generating the catalog.

Test the mapping with copies of a schema 2 slot that has progress and a schema 1 slot from the previous player. Schema 1 stores the old state and starts with empty dialogue progress. The next save writes schema 2. Keep a schema 1 copy for players that only support schema 1.
