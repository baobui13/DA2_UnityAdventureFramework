# Kitchen and Garden clean-install check

Kitchen and Garden passed install from a Git tag, Editor compilation, a Linux player build and a save/load restart smoke test on Unity **6000.3.25f1**, Ubuntu **26.04.1 LTS** x86-64.

| Input | Verified value |
| --- | --- |
| Package | `com.da2.adventure-framework` 0.1.0 |
| Trial tag | `0.1.0-t044` in an isolated bare Git repository |
| Resolved Git revision | `87732273fd4f15a8dad361a0806447f0fce63a8d` |
| Build target | StandaloneLinux64, Global Scene List with Bootstrap, Kitchen and Garden enabled |
| Catalog fingerprint | `8120fc0be10624ae09c461b6963cae6d0491e57b91b05cdda963d8422405c36a` |

## Reproduce

1. Open a fresh Unity 6000.3.25f1 project with Linux Build Support. Install the package from its Git URL ending in `.git#<tag>` and confirm that `Packages/packages-lock.json` reports source `git` and the commit for the tag. To reproduce the trial locally from the package repository, run the following commands and install from the URL they print. [Unity 6.3 Git dependencies](https://docs.unity3d.com/6000.3/Documentation/Manual/upm-git.html)

   ```sh
   trial_dir="$(mktemp -d)"
   git clone --bare --no-hardlinks . "$trial_dir/trial.git"
   git -C "$trial_dir/trial.git" tag 0.1.0-t044 87732273fd4f15a8dad361a0806447f0fce63a8d
   printf 'file://%s/trial.git#0.1.0-t044\n' "$trial_dir"
   ```

2. Follow the [Kitchen and Garden quickstart](KitchenGarden.md) to import the sample, configure input, generate the Game Catalog and build the Linux player.
3. Run the player. Start a new game, pick up the key, unlock the door, enter Garden and save to Slot 1. Use Return Gate and load the slot. Restart the player and load Slot 1 directly from the opening menu.

## Observed results

| Check | Result |
| --- | --- |
| Install and Editor compile | UPM resolved the tag to the expected commit. All three imported scenes loaded with their scripts and the Canvas workspace resolved. The clean consumer passed four Foundation Edit Mode tests and two Session Gate Play Mode tests. |
| Linux player build | Succeeded with 0 errors and 0 warnings. BuildReport contained the Game Catalog and excluded the sample's Editor layout and Adventure Framework Editor DLL. |
| Puzzle and save/load | The key was consumed on unlock. Load returned to Garden after visiting Kitchen. The next player process loaded Slot 1 into Garden and returning to Kitchen confirmed the door stayed unlocked and the key stayed collected. |
