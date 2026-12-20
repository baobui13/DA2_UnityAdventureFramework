# Adventure Framework 1.0.0-rc.3

Install the candidate `.tgz` through **Install package from tarball** in Unity Package Manager. To install from the supplied Git bundle, clone it into a local bare repository and use the printed URL with **Install package from git URL**. [Unity Git dependencies](https://docs.unity3d.com/6000.3/Documentation/Manual/upm-git.html) · [Unity tarball installation](https://docs.unity3d.com/6000.3/Documentation/Manual/upm-ui-tarball.html)

```sh
bundle='/absolute/path/to/com.da2.adventure-framework-v1.0.0-rc.3.bundle'
source_dir="$(mktemp -d)"
git clone --bare -b v1.0.0-rc.3 "$bundle" "$source_dir/adventure.git"
printf 'file://%s/adventure.git#v1.0.0-rc.3\n' "$source_dir"
```

## Compatibility

| Component | Version or scope |
| --- | --- |
| Unity Editor | Unity 6.3 LTS (6000.3) minimum. Verification uses 6000.3.25f1. |
| Verified desktop player | Ubuntu 26.04.1 LTS, StandaloneLinux64 x86-64. |
| Package dependencies | Input System 1.20.0 and Newtonsoft Json 3.2.2. |
| Player input | Input System Package (New) or Both with dynamic updates. |
| Data formats | Game Catalog artifact schema 1, Workspace schema 2, save schema 2 with schema 1 read support. Each project owns its game content version. |

RC3 adds modal Dialogue authoring and ships the Caretaker conversation in Kitchen and Garden. The archived RC2 sample predates Dialogue.

## Acceptance record

| Case | Evidence |
| --- | --- |
| V19 · Three save slots | The player saves three distinct states, restarts, and restores each slot. |
| V20 · Canvas and footprint | The Unity 6.3 benchmark records drag and post-import reconciliation against both SC-04 thresholds. [Benchmark](Canvas-Delivery-Benchmark.md) |
| V23 · Build validation | Build coverage includes global, override and explicit scene lists, native Build Profiles, stale/dirty source diagnostics, and CLI exit status. |
| V24 · Distribution | The candidate verification record covers both UPM transports, clean sample imports, Linux builds, and player smoke runs. |
| V25 · First-time usability | The timed newcomer session was waived for this release candidate. The 15-minute criterion remains unmeasured. |
| V26 · Upgrade and Dialogue | An existing RC2 sample can stay in place. RC3 reads schema 1 slots and saves committed conversation progress in schema 2. [Upgrade guide](Upgrade-Guide.md) |

The release verification record accompanies the candidate archive. [Changelog](../CHANGELOG.md) · [Upgrade guide](Upgrade-Guide.md) · [Kitchen and Garden setup](KitchenGarden.md)
