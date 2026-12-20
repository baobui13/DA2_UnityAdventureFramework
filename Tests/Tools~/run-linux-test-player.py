#!/usr/bin/env python3
"""Build and verify a DA2 Linux test player using Unity Test Framework."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shlex
import subprocess
import sys
import time
import xml.etree.ElementTree as ET


ASSEMBLY = "DA2.AdventureFramework.Runtime.Tests"
PUZZLE = ASSEMBLY + ".KitchenGardenPuzzleTests."
DIALOGUE = (
    PUZZLE + "CaretakerHintCommitsOnceAndSurvivesBootstrapRestartAndV1Upgrade",
    PUZZLE + "FailedRestoreKeepsTheDialogueAndNewGameInvalidatesItsRequests",
)
RESTART = PUZZLE + "SaveRestartPlayerKeepsThreeSlotsAcrossProcesses"
CORE_SKIPS = {
    **{test: "dialogue" for test in DIALOGUE},
    RESTART: "restart + identity",
}


def launch(command, env, log_folder):
    log_folder.mkdir(parents=True, exist_ok=True)
    context = {key: value for key, value in env.items() if key.startswith("DA2_") or
               key in ("DISPLAY", "TMPDIR", "XDG_CONFIG_HOME")}
    (log_folder / "command.txt").write_text(shlex.join([
        "env", *(f"{key}={value}" for key, value in sorted(context.items())), *command
    ]) + "\n")
    with (log_folder / "stdout.log").open("w") as stdout, (log_folder / "stderr.log").open("w") as stderr:
        return subprocess.Popen(command, env=env, stdout=stdout, stderr=stderr)


def finish(process, log_folder):
    code = process.wait()
    (log_folder / "exit.txt").write_text(f"{code}\n")
    if code:
        raise ValueError(f"Process exited with code {code}. See {log_folder}")


def verify_results(path, expected=(), allowed_skips=None):
    root = ET.parse(path).getroot()
    cases = list(root.iter("test-case"))
    if not cases or any(item.get("result") in ("Failed", "Inconclusive") for item in root.iter()):
        raise ValueError(f"No tests passed cleanly in {path}")
    assemblies = [suite for suite in root.iter("test-suite") if suite.get("type") == "Assembly"]
    if (len(assemblies) != 1 or assemblies[0].get("name", "").removesuffix(".dll") != ASSEMBLY or
            list(assemblies[0].iter("test-case")) != cases):
        raise ValueError(f"Expected only cases from {ASSEMBLY} in {path}")
    names = {case.get("fullname", "") for case in cases}
    if "" in names or (expected and (names != set(expected) or len(cases) != len(expected))):
        raise ValueError(f"Unexpected or missing requested tests in {path}")

    passed = 0
    skipped = {}
    for case in cases:
        name, result = case.get("fullname"), case.get("result")
        if result == "Passed":
            passed += 1
        elif result == "Skipped" and allowed_skips and name in allowed_skips:
            skipped[name] = allowed_skips[name]
        else:
            raise ValueError(f"{name}: {result} has no accepted evidence mapping in {path}")
    if not passed:
        raise ValueError(f"No passing test in {path}")
    print(f"{path}: {passed} passed; {len(skipped)} mapped skips", flush=True)
    for name, suite in sorted(skipped.items()):
        print(f"  {name} -> {suite}", flush=True)
    return {"passed": passed, "mapped_skips": skipped}


def route_evidence(log, output, runner=None):
    content = log.read_text(errors="replace")
    lines = [line for line in content.splitlines() if "[DA2_TEST_PLAYER_" in line]
    routes = [line.partition(" => ")[2].strip() for line in lines if "[DA2_TEST_PLAYER_ROUTE]" in line]
    ready = [line.partition("[DA2_TEST_PLAYER_READY]")[2].strip() for line in lines if "[DA2_TEST_PLAYER_READY]" in line]
    if not (routes or ready) or (runner is not None and runner not in routes and runner not in ready):
        return False
    if len(routes) != 1 or not routes[0] or ready != routes or (runner is not None and routes[0] != runner):
        raise ValueError(f"Expected one Bootstrap-to-runner transition in {log}")
    (output / "startup.txt").write_text("\n".join(lines) + "\n")
    return True


def run_restart_phases(player, env, output):
    profile = Path(env["DA2_SAVE_RESTART_ROOT"])

    def start_phase(name):
        folder = output / name
        command = [
            "timeout", "--kill-after=10s", "220s", str(player), "-batchmode", "-nographics",
            "-logFile", str(folder / "player.log"),
        ]
        return launch(command, {
            **env,
            "DA2_SAVE_RESTART_PHASE": name,
            "DA2_TEST_PLAYER_PROCESS_XML": str(folder / "results.xml"),
        }, folder)

    def finish_phase(name, process):
        folder = output / name
        finish(process, folder)
        verify_results(folder / "results.xml", expected=(RESTART,))
        if not route_evidence(folder / "player.log", folder):
            raise ValueError(f"No startup transition recorded for {name}")

    finish_phase("read", start_phase("read"))
    holder = start_phase("hold")
    try:
        deadline = time.monotonic() + 60
        while not (profile / "lock-ready").is_file() and holder.poll() is None and time.monotonic() < deadline:
            time.sleep(0.1)
        if not (profile / "lock-ready").is_file():
            raise ValueError("The holder did not acquire the slot lock. See the hold player log.")
        finish_phase("contend", start_phase("contend"))
    finally:
        # Release the lock even when the contender or its result check fails.
        (profile / "lock-release").touch()
        finish_phase("hold", holder)


def sha256(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("unity", "project", "output", "build-dir"):
        parser.add_argument(f"--{name}", type=Path, required=True)
    parser.add_argument("--game", required=True, help="Fixture Game Config asset path under Assets/")
    parser.add_argument("--suite", choices=("core", "dialogue", "restart", "identity"), default="core")
    parser.add_argument("--legacy-slot", type=Path, help="Original schema 1 slot for the dialogue suite")
    parser.add_argument("--restart-profile", type=Path, help="Profile from an earlier restart suite, for identity")
    parser.add_argument("--timeout", type=int, default=1800, help="Unity timeout in seconds")
    args = parser.parse_args()

    unity, project, output, build = (path.resolve() for path in (args.unity, args.project, args.output, args.build_dir))
    version = project / "ProjectSettings/ProjectVersion.txt"
    packages = project / "Packages"
    manifest = json.loads((packages / "manifest.json").read_text())
    lock_file = packages / "packages-lock.json"
    locked = json.loads(lock_file.read_text())["dependencies"]["com.unity.test-framework"]["version"]
    if "com.da2.adventure-framework" not in manifest.get("testables", []):
        raise ValueError("Enable com.da2.adventure-framework in Packages/manifest.json testables.")
    if locked != "1.6.0":
        raise ValueError(f"Expected resolved Unity Test Framework 1.6.0. Lock contains {locked}.")
    if not unity.is_file() or not os.access(unity, os.X_OK) or args.timeout <= 0:
        raise ValueError("Use an executable Unity path and a positive timeout.")
    if args.suite in ("core", "dialogue") and not (os.environ.get("DISPLAY") or os.environ.get("WAYLAND_DISPLAY")):
        raise ValueError("Run core and dialogue with a graphical display, such as Xvfb.")
    if args.suite == "dialogue" and not (args.legacy_slot and args.legacy_slot.is_file()):
        raise ValueError("The dialogue suite requires --legacy-slot with a real schema 1 save.")
    if args.suite == "identity" and not (args.restart_profile and (args.restart_profile / "write-process.txt").is_file()):
        raise ValueError("Run the restart suite first and pass its profile with --restart-profile.")
    if output.exists() or build.exists() or build == output:
        raise ValueError("Use fresh, distinct output and test player build directories.")
    if any((project / root) in path.parents or (project / root) == path
           for root in ("Assets", "Packages") for path in (output, build)):
        raise ValueError("Place test output outside the consumer's Assets and Packages directories.")

    output.mkdir(parents=True)
    build.mkdir(parents=True)
    profile = args.restart_profile.resolve() if args.suite == "identity" else output / "profile"
    profile.mkdir(exist_ok=True)
    storage = output / "save-fixtures"
    storage.mkdir()
    device_logs = output / "device-logs"
    device_logs.mkdir()
    env = {key: value for key, value in os.environ.items() if key not in {
        "DA2_TEST_PLAYER_PROCESS_XML", "DA2_SAVE_RESTART_PHASE", "DA2_SAVE_RESTART_ROOT", "DA2_DIALOGUE_V1_SLOT"
    }}
    env.update(DA2_LINUX_TEST_PLAYER="1", DA2_TEST_GAME_CONFIG=args.game, DA2_SAVE_FIXTURE_ROOT=str(storage),
               XDG_CONFIG_HOME=str(profile))
    tests = ()
    legacy_sha = None
    if args.suite == "dialogue":
        tests = DIALOGUE
        env["DA2_DIALOGUE_V1_SLOT"] = str(args.legacy_slot.resolve())
        legacy_sha = sha256(args.legacy_slot)
    elif args.suite in ("restart", "identity"):
        tests = (RESTART,)
        env.update(DA2_SAVE_RESTART_ROOT=str(profile),
                   DA2_SAVE_RESTART_PHASE="write" if args.suite == "restart" else "identity")

    package = Path(__file__).resolve().parents[2]
    revision = subprocess.run(["git", "-C", str(package), "rev-parse", "HEAD"], capture_output=True, text=True)
    dirty = subprocess.run(["git", "-C", str(package), "status", "--porcelain"], capture_output=True, text=True)
    (output / "snapshot.json").write_text(json.dumps({
        "unity_project": version.read_text().strip(), "utf_lock": locked, "lock_sha256": sha256(lock_file),
        "tool_sha256": sha256(Path(__file__)), "tool_revision": revision.stdout.strip() or None,
        "tool_worktree": dirty.stdout.splitlines(), "legacy_slot_sha256": legacy_sha,
    }, indent=2) + "\n")

    command = ["timeout", "--kill-after=15s", f"{args.timeout}s", str(unity), "-batchmode",
               "-projectPath", str(project), "-buildTarget", "Linux64", "-runTests",
               "-testPlatform", "StandaloneLinux64", "-assemblyNames", ASSEMBLY,
               "-buildPlayerPath", str(build), "-deviceLogs", str(device_logs),
               "-playerHeartbeatTimeout", "180", "-testResults", str(output / "results.xml"),
               "-logFile", str(output / "editor.log")]
    if tests:
        command.extend(("-testFilter", "|".join(f"^{re.escape(name)}$" for name in tests)))
    if args.suite in ("restart", "identity"):
        command.append("-nographics")
    finish(launch(command, env, output), output)
    summary = verify_results(output / "results.xml", tests, CORE_SKIPS if args.suite == "core" else None)
    build_logs = (output / "editor.log").read_text(errors="replace").splitlines()
    orders = [line.removeprefix("[DA2_TEST_PLAYER_BUILD_SCENES] ").split(" | ")
              for line in build_logs if line.startswith("[DA2_TEST_PLAYER_BUILD_SCENES] ")]
    if len(orders) != 1:
        raise ValueError("Expected one effective scene order from the opt-in build modifier.")
    logs = [*device_logs.rglob("*.log"), *profile.glob("unity3d/*/*/Player.log")]
    if not any(route_evidence(log, output, orders[0][-1]) for log in logs):
        raise ValueError("No startup transition recorded for the newly built player.")

    if legacy_sha and sha256(args.legacy_slot) != legacy_sha:
        raise ValueError("The legacy fixture save changed during the test.")

    if args.suite == "restart":
        players = list(build.rglob("*.x86_64"))
        if len(players) != 1 or not (profile / "write-process.txt").is_file():
            raise ValueError("Expected one retained player and the restart writer evidence.")
        run_restart_phases(players[0], env, output)
    (output / "summary.json").write_text(json.dumps(summary, indent=2) + "\n")


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, KeyError, ET.ParseError) as error:
        print(error, file=sys.stderr)
        sys.exit(1)
