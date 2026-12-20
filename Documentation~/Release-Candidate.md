# Adventure Framework 1.0.0-rc.2

Install the candidate `.tgz` through **Install package from tarball** in Unity Package Manager. To install from the supplied Git bundle, clone it into a local bare repository and use the printed URL with **Install package from git URL**. [Unity Git dependencies](https://docs.unity3d.com/6000.3/Documentation/Manual/upm-git.html) · [Unity tarball installation](https://docs.unity3d.com/6000.3/Documentation/Manual/upm-ui-tarball.html)

```sh
bundle='/absolute/path/to/com.da2.adventure-framework-v1.0.0-rc.2.bundle'
source_dir="$(mktemp -d)"
git clone --bare --branch v1.0.0-rc.2 "$bundle" "$source_dir/adventure.git"
printf 'file://%s/adventure.git#v1.0.0-rc.2\n' "$source_dir"
```

## Compatibility

| Component | Version or scope |
| --- | --- |
| Unity Editor | Unity 6.3 LTS (6000.3) minimum. Verification uses 6000.3.25f1. |
| Verified desktop player | Ubuntu 26.04.1 LTS, StandaloneLinux64 x86-64. |
| Package dependencies | Input System 1.20.0 and Newtonsoft Json 3.2.2. |
| Player input | Input System Package (New) or Both with dynamic updates. |
| Data formats | Game Catalog artifact schema 1 and save schema 1. Game content versions are owned by each project. |

The RC covers point-and-click authoring, additive scene transitions, inventory, animation, audio and save/load. Dialogue authoring is scheduled for a later milestone. Desktop verification covers Linux x86-64.

## Acceptance record

| Case | Evidence |
| --- | --- |
| V19 · Three save slots | The player saves three distinct states, restarts, and restores each slot. The package update keeps schema 1 and keeps game content versioning independent. |
| V20 · Canvas and footprint | The reviewed Canvas implementation met both SC-04 thresholds using pooled drag frames. [Benchmark](Canvas-Delivery-Benchmark.md) |
| V23 · Build validation | Build coverage includes global, override and explicit scene lists, native Build Profiles, stale/dirty source diagnostics, and CLI exit status. |
| V24 · Distribution | Clean consumers verify installation from the candidate tarball and bundled Git tag, sample import, Linux build and gameplay. [Prior 0.1.0 Git trial](KitchenGarden-Quickstart-Proof.md) |
| V25 · First-time usability | The timed newcomer session was waived for this release candidate. The 15-minute criterion remains unmeasured. |

The release verification record accompanies the candidate archive. [Changelog](../CHANGELOG.md) · [Upgrade guide](Upgrade-Guide.md) · [Kitchen and Garden setup](KitchenGarden.md)
