# Run the Linux test player

Use the [test-player CLI](../Tests/Tools~/run-linux-test-player.py) with Python 3.9 or later, Unity **6000.3.25f1**, Linux Standalone Build Support, and Unity Test Framework **1.6.0**. Run it against a disposable Linux consumer project. Set `"testables": ["com.da2.adventure-framework"]` at the top level of the consumer's `Packages/manifest.json` and verify the resolved version in `packages-lock.json`.

## Prepare the fixtures

1. In the core fixture, open or import Kitchen and Garden. In a separate dialogue fixture, import the sample with Caretaker. Generate each Game Catalog using **Validate Game**.
2. In the effective Scene List, enable the Game Config's Bootstrap first, followed by Kitchen and Garden. For the duplicate-name integration test, enable a separate, empty `Decoy/Garden.unity` after the real Garden. Keep any Preview Garden outside the player Scene List.
3. Give each run a fresh results and build directory outside `Assets` and `Packages`. Keep the results profile on ext4 for the restart and contention checks. Use a graphical display or run the core and dialogue commands under `xvfb-run -a`.

## Run the suites

```bash
python3 DA2_UnityAdventureFramework/Tests/Tools~/run-linux-test-player.py \
  --unity "$unity" --project "$core_project" \
  --game 'Assets/AdventurePuzzle 1/KitchenGarden.asset' \
  --output "$results/core" --build-dir "$builds/core"
```

Use the same entry point for the remaining suites.

| Suite | Project and extra arguments |
| --- | --- |
| `--suite dialogue` | Use the Caretaker fixture's Game Config. Pass `--legacy-slot /path/to/original-schema-1-slot.json` with a compatible save from the older player. The CLI verifies the fixture save's hash after the test. |
| `--suite restart` | Use the core project and Game Config. The CLI builds the writer and runs read, hold, and contend in separate processes against the same isolated profile. |
| `--suite identity` | Use a disposable copy of the core project with a different Unity **Product Name**. Pass `--restart-profile "$results/restart/profile"` to check the real Unity storage identity against the writer. |

The CLI selects `DA2.AdventureFramework.Runtime.Tests` even when the consumer has its own test assemblies. It records the Unity arguments, package lock, effective Scene List, player startup transition, and NUnit XML. It fails on build errors, missing or empty results, failed or inconclusive tests, and unaccounted skips. The core suite maps the two Caretaker cases to `dialogue` and the process restart case to `restart` and `identity`. Run those suites to complete the coverage. [Unity 6.3 Test Framework command-line reference](https://docs.unity.cn/6000.3/Documentation/Manual/test-framework/reference-command-line.html)

## Build and startup behavior

Unity Test Framework 1.6.0 generates a runner scene ahead of the gameplay scenes. Adventure Framework's native build validator requires the configured Bootstrap first. The CLI opts in to a test assembly modifier that verifies the generated runner, resolves Bootstrap through the specified Game Config, and appends the runner after the enabled gameplay scenes. Native build validation then checks the effective order and catalog. A plain `-runTests -testPlatform StandaloneLinux64` invocation can fail with `BOOTSTRAP_BUILD_ORDER`; use the CLI to supply the fixture and opt-in.

The resulting test player starts in Bootstrap, then loads the runner once by its full scene path. The single-scene load releases the startup session before NUnit starts. Normal builds use the ordinary Build Profiles or Adventure Player Build workflow. The modifier and startup code are in the package's test assemblies. [Unity 6.3 BuildPlayerOptions](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/BuildPlayerOptions.html)
