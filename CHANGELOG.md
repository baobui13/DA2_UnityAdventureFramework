# Changelog

## 1.0.0-rc.3 — 2026-12-20

- Author modal NPC conversations with guarded choices and add Caretaker to the Kitchen and Garden sample.
- Write save schema 2 with committed dialogue progress. Schema 1 slots load with their saved state and empty dialogue progress.
- Reduce Canvas drag and scene-reconciliation work and restore group bounds when a child resize is canceled.
- Skip file-only diagnostic locations in the asset and GameObject selection commands.
- Provide an opt-in Linux Unity Test Framework player workflow for CI.

## 1.0.0-rc.2 — 2026-12-20

- Place the changelog at the package root for Unity Package Manager.
- Document installation from the RC Git bundle and use the generated Game Catalog workflow in the README.
- Keep existing sample projects and save slots compatible with the package update from 0.1.0 or 1.0.0-rc.1.

## 1.0.0-rc.1 — 2026-12-20

- Author scenes, prefabs, objects and interaction rules in Adventure Canvas. Edit Mode keeps stable scene GUIDs and object IDs, supports Undo for layout changes and projects rule-based scene links.
- Play the Kitchen and Garden sample with inventory, object state, additive scene transitions, animation and audio cues. Three save slots support restart, compatible content migration and backup recovery.
- Validate and generate a runtime Game Catalog, preview through the Editor, or build using a global scene list, a Build Profile override, or an explicit scene list. Build and CI report diagnostics with asset locations.
- Retained Canvas edge meshes limit repaint work during dragging. Hit testing follows the Bézier geometry used to draw edges.
- Added installation, compatibility, benchmark and upgrade guidance for the first v1 release candidate.

### Upgrade from 0.1.0

RC1 kept Game Catalog artifact schema 1 and save schema 1. Preserve game and content IDs when updating the package. The [upgrade guide](Documentation~/Upgrade-Guide.md) covers existing projects, imported samples, and save slots.
