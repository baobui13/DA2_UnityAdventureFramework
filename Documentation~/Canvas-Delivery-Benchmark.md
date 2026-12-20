# Canvas and Linux player benchmark

Unity **6000.3.25f1**, Ubuntu **26.04.1 LTS** x86-64, Intel Core i9-13900H, 62,662 MiB RAM, Intel Iris Xe with Mesa 26.2.4. Canvas runs used the working tree based on `8773227`. Player measurements used the Linux build from the [clean Git tag test](KitchenGarden-Quickstart-Proof.md).

**SC-04 passed in the T045 review.** The final 1280 × 800 run measured **32.147 ms** pooled drag p95 against the **33 ms** target and **193.927 ms** post-import reconcile p95 against the **250 ms** target. An earlier review run on the same configuration measured **23.794 ms** and **229.450 ms** respectively.

## Canvas workload

The Editor displayed 20 expanded Scene Nodes, 300 Object Nodes from saved Unity GameObjects, and 500 valid presentation links. The benchmark moved a scene group using Canvas pointer events. It warmed up for five seconds, measured three ten-second drags, and recorded elapsed time between UI Toolkit repaint callbacks. It then renamed one open scene ten times and verified its updated path and title in Canvas. Post-import timing starts at the Unity asset notification and includes the Editor delay until the Canvas projection is applied. End-to-end timing starts before the rename. Percentiles use nearest rank.

The review build draws and picks the same Bézier curves, reuses meshes for groups of unchanged edges, and previews moves with UI Toolkit transforms before committing layout on pointer release. Drag updates reuse their buffers and skip edge reprojection when snapping leaves the layout in place. [Unity 6.3 UI Toolkit usage hints](https://docs.unity.com/en-us/engine/6000.3/manual/uitoolkits/uielements/uie-support-for-runtime-ui/uie-performance-consideration-runtime/uie-use-usage-hints-to-reduce-draw-calls-and-geometry-regeneration)

| Run | Screen | Drag p95 | Post-import p95 |
| --- | --- | ---: | ---: |
| Baseline, OpenGL llvmpipe | 1600 × 1000 | 60.624 ms | 190.555 ms |
| Baseline, Iris Xe Vulkan | 1600 × 1000 | 44.894 ms | 251.976 ms |
| Pre-review, Iris Xe Vulkan | 1600 × 1000 | 43.660 ms | 204.705 ms |
| Pre-review, Iris Xe Vulkan | 1280 × 800 | 37.294 ms | 178.060 ms |
| Pre-review, Iris Xe Vulkan, immediate presentation requested | 1280 × 800 | 38.066 ms | 231.746 ms |
| Review, Iris Xe Vulkan | 1280 × 800 | 23.794 ms | 229.450 ms |
| Final review, Iris Xe Vulkan | 1280 × 800 | 32.147 ms | 193.927 ms |

The completed runs used Xvfb. Vulkan rendered on Iris Xe with Mesa's software presentation path. At 1280 × 800 the Canvas viewport measured 1000 × 709 points at 28% zoom with Snap off. The initial idle repaint control had a p95 of 50.397 ms before the drag warm-up. The desktop attempt stopped when the rename failed to reach the view and yielded no complete comparison.

| Final review drag at 1280 × 800 | Frames | p50 | p95 | Max |
| --- | ---: | ---: | ---: | ---: |
| 1 | 472 | 21.030 ms | 33.375 ms | 40.925 ms |
| 2 | 470 | 20.983 ms | 32.542 ms | 50.459 ms |
| 3 | 507 | 19.610 ms | 30.960 ms | 37.408 ms |
| All | 1,449 | 20.397 ms | 32.147 ms | 50.459 ms |

For the final ten renames, post-import p50 was 170.176 ms and p95/max was 193.927 ms. End-to-end p50 was 196.819 ms and p95/max was 216.803 ms. The 33 ms budget is applied to the pooled drag frames. The first trial's p95 was 33.375 ms.

## T050 SC-04 recheck

T050 rechecked the QA010 workload on Unity 6000.3.25f1, Iris Xe Vulkan and Xvfb 1280 × 800. The viewport was 1000 × 709 points at 28% zoom, with pan (46, 38) and Snap off. Each non-batch run verified 20 visible expanded scene cards, 300 visible object cards and 500 projected presentation links before recording three ten-second drags. Each run timed ten scene renames.

| Run | Drag frames | Pooled drag p95 | Post-import reconcile p95 |
| --- | ---: | ---: | ---: |
| QA010 audit at `fd180a7` | 1,239 | 38.684 ms | 235.242 ms |
| T050 baseline with background imports | 1,112 | 82.495 ms | 250.068 ms |
| T050 baseline with warm cache | 1,472 | 28.629 ms | 247.459 ms |
| T050 recheck 1 | 1,476 | **28.172 ms** | **157.263 ms** |
| T050 recheck 2 | 1,502 | **26.266 ms** | **155.210 ms** |

The baseline trace recorded 45 requests to repaint three edge meshes per drag frame. A scene rename also rebuilt the card tree and regenerated UI Toolkit render data. T050 reprojects links whose anchors changed, marks each affected mesh once, and retains compatible card elements when applying a new projection. The captured wall-clock frame time includes other Editor and display work. The two rechecks ran with profiling disabled and met both SC-04 limits. [Unity 6.3 UI Toolkit profiler markers](https://docs.unity.com/en-us/engine/6000.3/manual/uitoolkits/uielements/uie-test-ui/uie-profiler-markers)

### Review after the canceled resize fix

Canceling a child resize now restores the parent frame bounds captured at the start of the gesture. The regression test moves the group, starts a child resize before the next projection, and checks the edge endpoints after canceling.

| Review run | Drag frames | Pooled drag p95 | Post-import reconcile p95 |
| --- | ---: | ---: | ---: |
| 1 | 1,469 | 29.126 ms | 267.732 ms |
| 2 | 1,423 | 27.675 ms | 206.902 ms |
| 3 | 1,660 | 25.858 ms | 171.584 ms |

Run 1 exceeded the 250 ms reconcile limit on one of ten renames. Runs 2 and 3 met both SC-04 limits on the same code and workload. All three runs completed in non-batch mode with profiling disabled.

## Player data and process memory

The StandaloneLinux64 player ran Kitchen and Garden at 1080 × 720 under Xvfb with Mesa llvmpipe. The smoke test drove real mouse events, completed five Kitchen/Garden round trips, and verified save restoration after restart. The sampler read Linux process RSS and PSS from `/proc` at approximately 25 ms intervals during idle, scene handoff and slot loading. Peaks are the highest observed samples.

| Phase | Samples | RSS median / peak | PSS median / peak |
| --- | ---: | ---: | ---: |
| Kitchen or Garden idle | 354 | 324.43 / 328.50 MiB | 263.35 / 267.38 MiB |
| Kitchen ↔ Garden transition | 140 | 327.41 / 328.50 MiB | 266.33 / 267.38 MiB |
| Load slot | 44 | 324.48 / 326.23 MiB | 263.40 / 265.16 MiB |

| Footprint | Bytes |
| --- | ---: |
| Shippable player files | 84,742,065 |
| Player data directory | 43,012,161 |
| Managed assemblies | 27,889,664 |
| Serialized scenes and shared/global asset files | 1,380,729 |
| Adventure Framework runtime DLL | 132,096 |

The generated Game Catalog was 2,225 bytes on disk and accounted for 908 bytes in Unity's packed-asset report. Sample source paths contributed 700,122 packed bytes, including the default UI theme and audio. The shippable file total excludes the adjacent verification JSON.
