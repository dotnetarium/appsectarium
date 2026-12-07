"""Pack the published Appsectarium payload and verify .NET tool installation."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
from xml.etree import ElementTree
from zipfile import ZipFile


PACKAGE_ID = "Appsectarium"
SETTINGS = "DotnetToolSettings.xml"


def run(command, cwd, env=None):
    return subprocess.run([str(arg) for arg in command], check=True, capture_output=True,
                          text=True, encoding="utf-8", timeout=120, cwd=cwd, env=env).stdout.strip()


def nuget_config(path, feed=None):
    settings = ElementTree.Element("configuration")
    sources = ElementTree.SubElement(settings, "packageSources")
    ElementTree.SubElement(sources, "clear")
    if feed is not None:
        ElementTree.SubElement(sources, "add", key="local", value=str(feed))
    ElementTree.ElementTree(settings).write(path, encoding="utf-8", xml_declaration=True)
    return path


def pack(project, stage, work, rid, version, rids, archive, binary):
    project_version = f"-p:Version={version}"
    intermediate = f"-p:BaseIntermediateOutputPath={(work / 'obj').as_posix()}/"
    config = nuget_config(work / "pack.config")
    run(["dotnet", "restore", project, "--configfile", config, project_version, intermediate,
         f"-p:RuntimeIdentifiers={rid}"], work)
    feed = work / "feed"
    properties = [project_version, intermediate, f"-p:AppsectariumPackageRuntime={rid}",
                  f"-p:AppsectariumPayloadDir={stage.as_posix()}"]
    if commit := os.environ.get("GITHUB_SHA"):
        properties.append(f"-p:RepositoryCommit={commit}")
    run(["dotnet", "pack", project, "--configuration", "Release", "--no-build",
         "--output", feed, *properties], work)

    pointer = feed / f"{PACKAGE_ID}.{version}.nupkg"
    runtime = feed / f"{PACKAGE_ID}.{rid}.{version}.nupkg"
    if set(feed.glob("*.nupkg")) != {pointer, runtime}:
        raise ValueError("Expected a .NET tool pointer and one platform package")
    check_packages(archive, pointer, runtime, rids, rid, binary)
    return pointer, runtime


def check_packages(archive, pointer, runtime, rids, rid, binary):
    pointer_settings = f"tools/any/any/{SETTINGS}"
    with ZipFile(pointer) as package:
        if [name for name in package.namelist() if name.startswith("tools/")] != [pointer_settings]:
            raise ValueError("The .NET tool pointer must contain only tool settings under tools/")
        settings = ElementTree.fromstring(package.read(pointer_settings))
        expected = {name: f"{PACKAGE_ID}.{name}" for name in rids}
        actual = {item.attrib["RuntimeIdentifier"]: item.attrib["Id"]
                  for item in settings.findall("./RuntimeIdentifierPackages/RuntimeIdentifierPackage")}
        if actual != expected:
            raise ValueError(f"Unexpected .NET tool platform map: {actual}")
    prefix = f"tools/any/{rid}/"
    with ZipFile(archive) as release, ZipFile(runtime) as package:
        settings = ElementTree.fromstring(package.read(prefix + SETTINGS))
        command = settings.find("./Commands/Command")
        if command is None or command.attrib != {"Name": "appsectarium", "Runner": "executable", "EntryPoint": binary}:
            raise ValueError(f"Expected a native appsectarium entry point for {rid}")
        names = [name.removeprefix(prefix) for name in package.namelist()
                 if name.startswith("tools/") and name != prefix + SETTINGS]
        if sorted(names) != sorted(release.namelist()):
            raise ValueError("The ZIP and .NET tool contain different payload files")
        for name in names:
            check_file(release, name, package, prefix + name)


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


def smoke_install(feed, work, version, rid, binary):
    config = nuget_config(work / "install.config", feed)
    checkout = work / "source checkout"
    checkout.mkdir()
    tool_path = work / "tools"
    env = dict(os.environ, DOTNET_CLI_HOME=str(work / "dotnet-home"),
               NUGET_PACKAGES=str(work / "packages"), DOTNET_NOLOGO="1")
    package = f"{PACKAGE_ID}@{version}"
    expected = f"appsectarium {version}"

    def require_version(command, cwd, label):
        output = run(command, cwd, env)
        if expected not in output.splitlines():
            raise ValueError(f"{label} did not report {expected!r}. Output: {output!r}")

    # The SDK otherwise looks for an Intel AppHost when a native tool targets "any"
    # on Apple Silicon, even though it creates a symlink for the native command.
    framework = ["--framework", "net10.0"] if rid == "osx-arm64" else []
    run(["dotnet", "tool", "install", package, "--tool-path", tool_path,
         "--configfile", config, *framework], work, env)
    # The SDK creates a command script for native Windows tools.
    shim = ["cmd.exe", "/d", "/c", r".\appsectarium.cmd"] if os.name == "nt" else [tool_path / binary]
    require_version([*shim, "--version"], tool_path, "Installed .NET tool")
    result = json.loads(run([*shim, "setup", "--agent", "codex", "--source-root", "../source checkout",
                             "--profile-home", "../profile", "--install-only"], tool_path, env))
    executable = Path(result["server"]["command"]).resolve(strict=True)
    if not executable.is_relative_to(tool_path.resolve()) or executable.name != binary:
        raise ValueError("Setup must register the installed native executable")
    require_version(["dotnet", "tool", "exec", package, "--yes", "--configfile", config, "--", "--version"],
                    work, "Pinned dnx invocation")

    # A committed tool manifest should restore without a pre-warmed NuGet cache.
    manifest = work / ".config" / "dotnet-tools.json"
    manifest.parent.mkdir()
    manifest.write_text(json.dumps({"version": 1, "isRoot": True,
        "tools": {PACKAGE_ID.lower(): {"version": version, "commands": ["appsectarium"]}}}), encoding="utf-8")
    env = dict(env, NUGET_PACKAGES=str(work / "manifest-packages"))
    run(["dotnet", "tool", "restore", "--configfile", config], work, env)
    require_version(["dotnet", "tool", "run", "appsectarium", "--", "--version"], work, "Restored manifest")
    return executable


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Verify the tool payload returned by a NuGet feed.")
    parser.add_argument("local", type=Path)
    parser.add_argument("published", type=Path)
    args = parser.parse_args()
    check_published_package(args.local, args.published)
