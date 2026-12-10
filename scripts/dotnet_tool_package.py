"""Assemble the platform release ZIPs into one .NET tool and verify it."""

import argparse
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import re
import shutil
import subprocess
import sys
import tempfile
from xml.etree import ElementTree
from zipfile import ZIP_DEFLATED, ZipFile


ROOT = Path(__file__).resolve().parents[1]
PACKAGE_ID = "appsectarium"
TOOL_FRAMEWORK = "net10.0"
SETTINGS = "DotnetToolSettings.xml"
NUGET_SOURCE = "https://api.nuget.org/v3/index.json"
SDK_SIGNATURE_NOTICE = "Skipping NuGet package signature verification."
VERSION = r"\d+\.\d+\.\d+"
TARGETS = {
    "linux-x64": ("linux", "x86_64", "appsectarium", "libappsectarium_syntax.so", "libe_sqlite3.so"),
    "win-x64": ("windows", "x86_64", "appsectarium.exe", "appsectarium_syntax.dll", "e_sqlite3.dll"),
    "osx-x64": ("macos", "x86_64", "appsectarium", "libappsectarium_syntax.dylib", "libe_sqlite3.dylib"),
    "osx-arm64": ("macos", "aarch64", "appsectarium", "libappsectarium_syntax.dylib", "libe_sqlite3.dylib"),
}


def checked_files(names):
    seen = set()
    for name in names:
        path = PurePosixPath(name)
        if path.as_posix() != name or not path.parts or path.is_absolute() or ".." in path.parts or "\\" in name or ":" in name:
            raise ValueError(f"Invalid package path {name!r}")
        if name.casefold() in seen:
            raise ValueError(f"Duplicate package path {name!r}")
        seen.add(name.casefold())
    return sorted(names)


def archive_name(rid, version):
    system, architecture, *_ = TARGETS[rid]
    return f"appsectarium-v{version}-{system}-{architecture}.zip"


def checksum(path):
    with path.open("rb") as artifact:
        return f"{hashlib.file_digest(artifact, 'sha256').hexdigest()}  {path.name}"


def publish_artifact(path, output):
    shutil.copyfile(path, output / path.name)
    (output / (path.name + ".sha256")).write_text(checksum(path) + "\n", encoding="ascii")


def run(command, cwd, env=None):
    return subprocess.run([str(arg) for arg in command], check=True, capture_output=True,
                          text=True, encoding="utf-8", timeout=120, cwd=cwd, env=env).stdout.strip()


def nuget_config(path, feed=None):
    settings = ElementTree.Element("configuration")
    sources = ElementTree.SubElement(settings, "packageSources")
    ElementTree.SubElement(sources, "clear")
    if feed is not None:
        ElementTree.SubElement(sources, "add", key="package-feed", value=str(feed))
    ElementTree.ElementTree(settings).write(path, encoding="utf-8", xml_declaration=True)
    return path


def command_settings(binary):
    return {"Name": PACKAGE_ID, "Runner": "executable", "EntryPoint": binary}


def extract_archive(archive, stage, rid, version):
    if archive.with_name(archive.name + ".sha256").read_text(encoding="ascii").strip() != checksum(archive):
        raise ValueError(f"Checksum mismatch for {archive.name}")
    system, architecture, binary, syntax, sqlite = TARGETS[rid]
    required = {binary, syntax, sqlite, "LICENSE", "THIRD-PARTY-NOTICES.txt", "skills/appsectarium/SKILL.md"}
    with ZipFile(archive) as release:
        files = checked_files(release.namelist())
        manifest = json.loads(release.read("release-manifest.json"))
        if (manifest["product"], manifest["version"], manifest["platform"], manifest["architecture"]) != (
            PACKAGE_ID, version, system, architecture
        ):
            raise ValueError(f"Unexpected platform or version in {archive.name}")
        if files != checked_files(manifest["files"]) or not required.issubset(files):
            raise ValueError(f"Release manifest does not match the payload in {archive.name}")
        if SETTINGS.casefold() in {name.casefold() for name in files}:
            raise ValueError(f"{archive.name} contains the reserved tool settings file")
        release.extractall(stage)


def stage_archive(archive, stage, rid, version):
    extract_archive(archive, stage, rid, version)
    binary = TARGETS[rid][2]
    settings = ElementTree.Element("DotNetCliTool", {"Version": "2"})
    ElementTree.SubElement(ElementTree.SubElement(settings, "Commands"), "Command", command_settings(binary))
    ElementTree.ElementTree(settings).write(stage / SETTINGS, encoding="utf-8", xml_declaration=True)


def pack(archives, output, expected_tag):
    versions = {name.group(1) for path in archives.glob("appsectarium-v*-*.zip")
                if (name := re.fullmatch(rf"appsectarium-v({VERSION})-.+\.zip", path.name))}
    if len(versions) != 1:
        raise ValueError("Expected platform archives for exactly one release version")
    version = versions.pop()
    if expected_tag and expected_tag != f"v{version}":
        raise ValueError(f"Release tag {expected_tag!r} does not match the archived version {version}")
    inputs = {rid: archives / archive_name(rid, version) for rid in TARGETS}
    if set(archives.glob("appsectarium-v*-*.zip")) != set(inputs.values()):
        raise ValueError("Expected one ZIP for each supported platform")

    with tempfile.TemporaryDirectory(prefix="appsectarium-tool-pack-") as temporary:
        work = Path(temporary)
        stage = work / "payload"
        for rid, archive in inputs.items():
            stage_archive(archive, stage / rid, rid, version)
        package = pack_payloads(work, stage, version)
        check_bundle(inputs, package, version)
        output.mkdir(parents=True, exist_ok=True)
        publish_artifact(package, output)
    return output / package.name


def combine_macos_archives(archives, output, version):
    if re.fullmatch(VERSION, version) is None:
        raise ValueError("Expected a version in MAJOR.MINOR.PATCH format")
    name = f"appsectarium-v{version}-macos-jit.zip"
    with tempfile.TemporaryDirectory(prefix="appsectarium-macos-zip-") as temporary:
        work = Path(temporary)
        stage = work / "payload"
        for rid in ("osx-x64", "osx-arm64"):
            target = stage / rid
            extract_archive(archives / archive_name(rid, version), target, rid, version)
            if not (target / "libcoreclr.dylib").is_file():
                raise ValueError(f"Expected a self-contained JIT archive for {rid}")
            (target / "appsectarium").chmod(0o755)

        launcher = stage / "appsectarium"
        launcher.write_text(
            """#!/bin/sh
set -eu
root=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
case "$(uname -m)" in
  x86_64) rid=osx-x64 ;;
  arm64) rid=osx-arm64 ;;
  *) printf '%s\\n' 'Unsupported macOS architecture' >&2; exit 1 ;;
esac
exec "$root/$rid/appsectarium" "$@"
""",
            encoding="utf-8",
        )
        launcher.chmod(0o755)
        with ZipFile(work / name, "w", compression=ZIP_DEFLATED) as archive:
            for path in sorted(stage.rglob("*")):
                if path.is_file():
                    archive.write(path, path.relative_to(stage))
        output.mkdir(parents=True, exist_ok=True)
        publish_artifact(work / name, output)
    return output / name


def pack_payloads(work, stage, version):
    project = ROOT / "tools/PackAppsectarium/PackAppsectarium.csproj"
    project_version = f"-p:Version={version}"
    intermediate = f"-p:BaseIntermediateOutputPath={(work / 'obj').as_posix()}/"
    config = nuget_config(work / "pack.config")
    run(["dotnet", "restore", project, "--configfile", config, project_version, intermediate], work)
    feed = work / "feed"
    properties = [project_version, intermediate, f"-p:AppsectariumPayloadDir={stage.as_posix()}"]
    if commit := os.environ.get("GITHUB_SHA"):
        properties.append(f"-p:RepositoryCommit={commit}")
    run(["dotnet", "pack", project, "--configuration", "Release", "--no-build",
         "--output", feed, *properties], work)

    package = feed / f"{PACKAGE_ID}.{version}.nupkg"
    if set(feed.glob("*.nupkg")) != {package}:
        raise ValueError("Expected one lowercase appsectarium tool package")
    return package


def check_bundle(inputs, bundled, version):
    with ZipFile(bundled) as package:
        names = checked_files(package.namelist())
        metadata = ElementTree.fromstring(package.read(f"{PACKAGE_ID}.nuspec"))
        if (
            metadata.findtext(".//{*}id") != PACKAGE_ID
            or metadata.findtext(".//{*}version") != version
            or metadata.find(".//{*}packageType[@name='DotnetTool']") is None
            or metadata.find(".//{*}dependency") is not None
        ):
            raise ValueError("Expected a lowercase appsectarium .NET tool package")
        expected = set()
        for rid, archive in inputs.items():
            prefix = f"tools/{TOOL_FRAMEWORK}/{rid}/"
            settings_name = prefix + SETTINGS
            settings = ElementTree.fromstring(package.read(settings_name))
            commands = settings.findall("./Commands/Command")
            if (
                len(commands) != 1
                or commands[0].attrib != command_settings(TARGETS[rid][2])
                or settings.find("RuntimeIdentifierPackages") is not None
            ):
                raise ValueError(f"Expected a direct native appsectarium entry point for {rid}")
            expected.add(settings_name)
            with ZipFile(archive) as release:
                for name in release.namelist():
                    check_file(release, name, package, prefix + name)
                    expected.add(prefix + name)
        if {name for name in names if name.startswith("tools/")} != expected:
            raise ValueError("The .NET bundle contains unexpected tool files")


def check_file(expected, name, actual, actual_name):
    with expected.open(name) as original, actual.open(actual_name) as received:
        if hashlib.file_digest(original, "sha256").digest() != hashlib.file_digest(received, "sha256").digest():
            raise ValueError(f"Package content differs at {name}")


def check_published_package(local, published):
    # NuGet can add a repository signature. The tool payload must retain its original bytes.
    with ZipFile(local) as expected, ZipFile(published) as actual:
        def tool_files(package):
            return sorted(name for name in package.namelist()
                          if name.startswith("tools/") or name.endswith(".nuspec") or name == "README.md")

        names = tool_files(expected)
        if names != tool_files(actual):
            raise ValueError("The published NuGet package has different tool files or metadata")
        for name in names:
            check_file(expected, name, actual, name)


def check_version_output(output, version, label, *, sdk_command=False):
    lines = output.strip().splitlines()
    if sdk_command:
        # A cold SDK invocation can print this notice on macOS before running the tool.
        lines = [line for line in lines if line.strip() and line != SDK_SIGNATURE_NOTICE]
    if lines != [f"appsectarium {version}"]:
        raise ValueError(f"{label} reported unexpected version output: {output!r}")


def smoke_install(feed, work, version, rid, binary):
    config = nuget_config(work / "install.config", feed)
    checkout = work / "source checkout"
    checkout.mkdir()
    tool_path = work / "tools"
    env = dict(os.environ, DOTNET_CLI_HOME=str(work / "dotnet-home"),
               NUGET_PACKAGES=str(work / "packages"), NUGET_HTTP_CACHE_PATH=str(work / "http-cache"),
               DOTNET_NOLOGO="1")
    package = f"{PACKAGE_ID}@{version}"

    def require_version(command, cwd, label, *, sdk_command=False):
        output = run(command, cwd, env)
        check_version_output(output, version, label, sdk_command=sdk_command)

    run(["dotnet", "tool", "install", package, "--tool-path", tool_path,
         "--configfile", config], work, env)
    # The SDK creates a command script for native Windows tools.
    shim = ["cmd.exe", "/d", "/c", r".\appsectarium.cmd"] if os.name == "nt" else [tool_path / binary]
    require_version([*shim, "--version"], tool_path, "Installed .NET tool")
    result = json.loads(run([*shim, "setup", "--agent", "codex", "--source-root", "../source checkout",
                             "--profile-home", "../profile", "--install-only"], tool_path, env))
    executable = Path(result["server"]["command"]).resolve(strict=True)
    if not executable.is_relative_to(tool_path.resolve()) or executable.parts[-4:] != ("tools", TOOL_FRAMEWORK, rid, binary):
        raise ValueError("Setup must register the installed native executable")
    dnx_path = shutil.which("dnx", path=env.get("PATH"))
    if dnx_path is None:
        raise ValueError("The .NET SDK dnx command is missing from PATH.")
    dnx = Path(dnx_path).resolve()
    dnx_is_batch = dnx.suffix.lower() == ".cmd"
    dnx_command = ["cmd.exe", "/d", "/c", ".\\" + dnx.name] if dnx_is_batch else [dnx]
    require_version([*dnx_command, package, "--yes", "--configfile", config, "--", "--version"],
                    dnx.parent if dnx_is_batch else work, "Pinned dnx invocation", sdk_command=True)

    # A committed tool manifest should restore without a pre-warmed NuGet cache.
    manifest = work / ".config" / "dotnet-tools.json"
    manifest.parent.mkdir()
    manifest.write_text(json.dumps({"version": 1, "isRoot": True,
        "tools": {PACKAGE_ID: {"version": version, "commands": [PACKAGE_ID]}}}), encoding="utf-8")
    env = dict(env, NUGET_PACKAGES=str(work / "manifest-packages"),
               NUGET_HTTP_CACHE_PATH=str(work / "manifest-http-cache"))
    run(["dotnet", "tool", "restore", "--configfile", config], work, env)
    require_version(["dotnet", "tool", "run", "appsectarium", "--", "--version"],
                    work, "Restored manifest", sdk_command=True)
    return executable


def smoke_package(package, rid):
    match = re.fullmatch(rf"{PACKAGE_ID}\.({VERSION})\.nupkg", package.name)
    if match is None:
        raise ValueError(f"Unexpected .NET tool filename: {package.name}")
    smoke_feed(package.parent, match[1], rid)


def smoke_feed(feed, version, rid):
    with tempfile.TemporaryDirectory(prefix="appsectarium-tool-test-") as temporary:
        work = Path(temporary)
        executable = smoke_install(feed, work, version, rid, TARGETS[rid][2])
        run([sys.executable, "-B", ROOT / "scripts/test-local-mcp.py", executable], work)
    print(f"Verified the single .NET tool package on {rid}.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    subcommands = parser.add_subparsers(dest="command", required=True)
    pack_parser = subcommands.add_parser("pack")
    pack_parser.add_argument("--archives", type=Path, required=True)
    pack_parser.add_argument("--output", type=Path, required=True)
    pack_parser.add_argument("--tag", default="")
    macos_zip_parser = subcommands.add_parser("macos-zip")
    macos_zip_parser.add_argument("--archives", type=Path, required=True)
    macos_zip_parser.add_argument("--output", type=Path, required=True)
    macos_zip_parser.add_argument("--version", required=True)
    smoke_parser = subcommands.add_parser("smoke")
    smoke_parser.add_argument("package", type=Path)
    smoke_parser.add_argument("--rid", choices=TARGETS, required=True)
    published_parser = subcommands.add_parser("smoke-published", help="Install and test a version from NuGet.org")
    published_parser.add_argument("version")
    published_parser.add_argument("--rid", choices=TARGETS, required=True)
    verify_parser = subcommands.add_parser("verify")
    verify_parser.add_argument("local", type=Path)
    verify_parser.add_argument("published", type=Path)
    args = parser.parse_args()
    try:
        match args.command:
            case "pack":
                print(pack(args.archives.resolve(), args.output.resolve(), args.tag))
            case "macos-zip":
                print(combine_macos_archives(args.archives.resolve(), args.output.resolve(), args.version))
            case "smoke":
                smoke_package(args.package.resolve(), args.rid)
            case "smoke-published":
                if re.fullmatch(VERSION, args.version) is None:
                    raise ValueError(f"Expected a published version in MAJOR.MINOR.PATCH format: {args.version}")
                smoke_feed(NUGET_SOURCE, args.version, args.rid)
            case "verify":
                check_published_package(args.local, args.published)
    except subprocess.CalledProcessError as error:
        sys.exit(error.stderr or error.stdout or str(error))
    except ValueError as error:
        sys.exit(str(error))
