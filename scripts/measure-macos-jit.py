"""Compare Native AOT and self-contained JIT distribution sizes for Appsectarium 1.0.2."""

import json
from pathlib import Path
import shutil
import tempfile
from zipfile import ZIP_DEFLATED, ZipFile

from dotnet_tool_package import TARGETS, archive_name, extract_archive, pack, publish_artifact


VERSION = "1.0.2"
MAC_RIDS = ("osx-x64", "osx-arm64")
BASELINE = Path("baseline/zips")
COMPARISON = Path("comparison")
LAUNCHER = """#!/bin/sh
set -eu
root=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
case "$(uname -m)" in
  x86_64) rid=osx-x64 ;;
  arm64) rid=osx-arm64 ;;
  *) printf '%s\\n' 'Unsupported macOS architecture' >&2; exit 1 ;;
esac
exec "$root/$rid/appsectarium" "$@"
"""


def zip_tree(stage, archive):
    with ZipFile(archive, "w", compression=ZIP_DEFLATED) as output:
        for file in sorted(stage.rglob("*")):
            if file.is_file():
                output.write(file, file.relative_to(stage))


def replace_aot_runtime(source, stage, rid):
    extract_archive(source, stage, rid, VERSION)
    _, _, binary, syntax, sqlite = TARGETS[rid]
    for name in (binary, syntax, sqlite):
        (stage / name).unlink()
    shutil.copytree(Path("jit") / rid, stage, dirs_exist_ok=True)
    (stage / binary).chmod(0o755)
    manifest = stage / "release-manifest.json"
    metadata = json.loads(manifest.read_text(encoding="utf-8"))
    metadata["files"] = sorted(str(file.relative_to(stage)) for file in stage.rglob("*") if file.is_file())
    manifest.write_text(json.dumps(metadata, indent=2) + "\n", encoding="utf-8")


def size(path):
    return path.stat().st_size


def installed_size(path):
    with ZipFile(path) as archive:
        return sum(member.file_size for member in archive.infolist())


def record(label, aot, jit):
    print(f"| {label} | {aot:,} | {jit:,} | {jit - aot:+,} |")


def measure(work):
    archives = work / "mixed-zips"
    shutil.copytree(BASELINE, archives)
    standalone = work / "standalone"
    standalone.mkdir()
    launcher = standalone / "appsectarium"
    launcher.write_text(LAUNCHER, encoding="utf-8")
    launcher.chmod(0o755)
    combined_zip = COMPARISON / f"appsectarium-v{VERSION}-macos-jit.zip"
    print("| Artifact | Four Native AOT (bytes) | macOS JIT (bytes) | Difference (bytes) |")
    print("|---|---:|---:|---:|")
    for rid in MAC_RIDS:
        name = archive_name(rid, VERSION)
        source = BASELINE / name
        stage = standalone / rid
        replace_aot_runtime(source, stage, rid)
        jit_archive = work / name
        zip_tree(stage, jit_archive)
        publish_artifact(jit_archive, archives)
        record(f"{rid} release ZIP", size(source), size(jit_archive))
        record(f"{rid} installed ZIP payload", installed_size(source), installed_size(jit_archive))
    zip_tree(standalone, combined_zip)
    baseline_macs = sum(size(BASELINE / archive_name(rid, VERSION)) for rid in MAC_RIDS)
    record("Mac release ZIPs (two AOT ZIPs vs one JIT ZIP)", baseline_macs, size(combined_zip))
    baseline_linux_windows = sum(size(BASELINE / archive_name(rid, VERSION)) for rid in ("linux-x64", "win-x64"))
    record("All release ZIPs", baseline_linux_windows + baseline_macs, baseline_linux_windows + size(combined_zip))
    package = pack(archives.resolve(), COMPARISON.resolve(), f"v{VERSION}")
    record("Single NuGet package", size(Path("baseline/tool") / package.name), size(package))


if __name__ == "__main__":
    COMPARISON.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="appsectarium-jit-size-") as temporary:
        measure(Path(temporary))
