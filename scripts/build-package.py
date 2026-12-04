"""Package and test one published Appsectarium runtime for both channels."""

import argparse
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import platform
import posixpath
import re
import shutil
import subprocess
import sys
import tempfile
from urllib.parse import unquote, urlsplit, urlunsplit
from zipfile import ZIP_DEFLATED, ZipFile

import dotnet_tool_package


TARGETS = {
    "linux-x64": ("linux", "x86_64", "appsectarium", "libappsectarium_syntax.so", "libe_sqlite3.so"),
    "win-x64": ("windows", "x86_64", "appsectarium.exe", "appsectarium_syntax.dll", "e_sqlite3.dll"),
    "osx-x64": ("macos", "x86_64", "appsectarium", "libappsectarium_syntax.dylib", "libe_sqlite3.dylib"),
    "osx-arm64": ("macos", "aarch64", "appsectarium", "libappsectarium_syntax.dylib", "libe_sqlite3.dylib"),
}
ROOT = Path(__file__).resolve().parents[1]
SKILL = "skills/appsectarium"
UPSTREAM_SKILLS = {
    "mehscan-security": "appsectarium",
    "mehscan-report-quality": "appsectarium-report-quality",
    "mehscan-revalidation": "appsectarium-revalidation",
}
REVIEWER_BRAND = re.compile(r"https?://[^\s<>`\])]+|(?P<name>mehscan-security|mehscan-report-quality|mehscan-revalidation)")
SKILL_BRAND = re.compile(r"https?://[^\s<>`\])]+|(?P<name>(?<![\w/-])[Mm]ehscan\b)(?![/:_-]|\.\w|\s+v?\d+\.\d+)")
LINK_OR_CODE = re.compile(r"(?m)^(?P<fence> {0,3}(?:`{3,}|~{3,})).*\n[\s\S]*?^(?P=fence)[ \t]*$|(`+)[^\n]*?\2|\]\(\s*(?P<link><[^>]+>|[^\s)]+)")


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


def copy_payload(source, destination, names):
    for name in names:
        path = (source / name).resolve(strict=True)
        if not path.is_relative_to(source) or not path.is_file():
            raise ValueError(f"Package input is outside its source tree or is not a file: {name}")
        target = destination / name
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(path, target)


def stage_reviewer(reviewer, stage, names):
    copy_payload(reviewer, stage, names)
    files = []
    for name in names:
        parts = PurePosixPath(name).parts
        skill = parts[0] == "skills" and parts[1] in UPSTREAM_SKILLS
        path = stage / name
        if path.suffix in {".md", ".yaml", ".yml", ".json"} or name in {
            "scripts/github_action.py", "scripts/review_api_docs.py", "scripts/review_worker.py",
        }:
            before = path.read_text(encoding="utf-8")
            after = REVIEWER_BRAND.sub(lambda m: UPSTREAM_SKILLS[m["name"]] if m["name"] else m[0], before)
            if skill and path.suffix in {".md", ".yaml"}:
                after = SKILL_BRAND.sub(lambda m: ("Appsectarium" if m["name"] == "Mehscan" else "appsectarium")
                                        if m["name"] else m[0], after)
            if name == "action.yml":
                after = after.replace("name: Mehscan advisory Changed review", "name: Appsectarium advisory Changed review", 1)
            if after != before:
                path.write_bytes(after.encode("utf-8"))
        if skill:
            name = PurePosixPath("skills", UPSTREAM_SKILLS[parts[1]], *parts[2:]).as_posix()
            target = stage / name
            target.parent.mkdir(parents=True, exist_ok=True)
            path.rename(target)
        files.append(name)
    return files


def make_skill_portable(stage, files):
    """Make the installed skill's relative links work independently of the archive."""
    included = set(files)
    targets = {name: name for name in files if name.startswith(SKILL + "/")}
    pending = sorted(targets)
    for name in pending:
        target_name = targets[name]
        source = stage / name
        target = stage / target_name
        target.parent.mkdir(parents=True, exist_ok=True)
        if not name.endswith(".md"):
            if name != target_name:
                shutil.copy2(source, target)
            continue

        def rewrite(match):
            link = match["link"]
            if link is None:
                return match[0]
            url = urlsplit(link.strip("<>"))
            if url.scheme or url.netloc or not url.path:
                return match[0]
            linked = posixpath.normpath(posixpath.join(posixpath.dirname(name), unquote(url.path)))
            if linked not in included:
                raise ValueError(f"Skill document {name} refers to an unpackaged file: {link}")
            if linked not in targets:
                companion = linked
                if PurePosixPath(linked).name == "SKILL.md":
                    companion = str(PurePosixPath(linked).with_name("guide.md"))
                targets[linked] = f"{SKILL}/references/package/{companion}"
                pending.append(linked)
            path = posixpath.relpath(targets[linked], posixpath.dirname(target_name))
            relocated = urlunsplit(("", "", path, url.query, url.fragment))
            if link.startswith("<"):
                relocated = f"<{relocated}>"
            return match[0][:-len(link)] + relocated

        target.write_bytes(LINK_OR_CODE.sub(rewrite, source.read_text(encoding="utf-8")).encode("utf-8"))
    return checked_files([*files, *(target for name, target in targets.items() if name != target)])


def invoke(binary, *arguments, env=None):
    return subprocess.run([str(binary), *map(str, arguments)], check=True, capture_output=True,
                          text=True, encoding="utf-8", timeout=120, env=env).stdout.strip()


def smoke(extracted, binary, reviewer, version, catalog, env):
    executable = extracted / binary
    executable.chmod(0o755)
    if invoke(executable, "--version", env=env) != version:
        raise ValueError("Extracted executable reports a different version")
    if catalog is not None:
        bundled = json.loads(invoke(executable, "catalog", "info", env=env))
        external = json.loads(invoke(executable, "--catalog", catalog, "catalog", "verify", env=env))
        if bundled["source"] != "embedded" or external["source"] != "external" or not external["verified"] or bundled["revision"] != external["revision"]:
            raise ValueError("Standalone catalog must match the extracted package's embedded revision")
        legacy_env = dict(env, MEHSCAN_CATALOG=str(catalog))
        legacy = json.loads(invoke(executable, "catalog", "info", env=legacy_env))
        if legacy["source"] != "external" or legacy["revision"] != external["revision"]:
            raise ValueError("Legacy catalog selection changed the catalog revision")
        env = dict(env, APPSECTARIUM_CATALOG=str(catalog))
    invoke(executable, "catalog", "explain", "php-http-request-data", env=env)
    invoke(executable, "catalog", "explain", "kotlin-jdbc-prepare-query", env=env)
    with tempfile.TemporaryDirectory(prefix="appsectarium-package-fixtures-") as temporary:
        fixtures = Path(temporary)
        for name, language, text, pattern in [
            ("Example.kt", "kotlin", 'fun main() { println("café") }', "println($VALUE)"),
            ("example.rb", "ruby", 'puts %Q{café #{name}}', "puts $VALUE"),
        ]:
            path = fixtures / name
            path.write_text(text, encoding="utf-8")
            matches = json.loads(invoke(executable, "investigate", "structural", fixtures,
                                        "--language", language, "--path", name, "--pattern", pattern, env=env))
            if len(matches["results"]) != 1:
                raise ValueError(f"Expected a structural match in {path.name}")
    subprocess.run([sys.executable, "-B", str(reviewer / "scripts/test-installed-review.py"),
                    "--package", str(extracted)], check=True, timeout=300, env=env)
    smoke_agents(executable, reviewer, env)


def smoke_agents(executable, reviewer, env):
    subprocess.run([sys.executable, "-B", str(ROOT / "scripts/test-local-mcp.py"), str(executable)],
                   check=True, timeout=120, env=env)
    subprocess.run([sys.executable, "-B", str(ROOT / "scripts/test-agent-setup.py"), str(executable),
                    str(reviewer / "scripts/test-installed-review.py")],
                   check=True, timeout=120, env=env)


def publish_artifact(path, output):
    with path.open("rb") as artifact:
        digest = hashlib.file_digest(artifact, "sha256").hexdigest()
    (output / (path.name + ".sha256")).write_text(f"{digest}  {path.name}\n", encoding="ascii")
    shutil.copyfile(path, output / path.name)


def create_package(publish, reviewer, output, rid, catalog=None):
    system, architecture, binary, filesystem, sqlite = TARGETS[rid]
    host = {"Darwin": "macos", "Linux": "linux", "Windows": "windows"}.get(platform.system())
    cpu = {"amd64": "x86_64", "arm64": "aarch64"}.get(platform.machine().lower(), platform.machine().lower())
    if (system, architecture) != (host, cpu):
        raise ValueError(f"{rid} must be packaged and tested on its target host")
    env = None
    if catalog is not None:
        env = os.environ.copy()
        env.pop("APPSECTARIUM_CATALOG", None)
        env.pop("MEHSCAN_CATALOG", None)
    full_version = invoke(publish / binary, "--version", env=env)
    match = re.fullmatch(r"appsectarium (\d+\.\d+\.\d+)", full_version)
    if match is None:
        raise ValueError(f"Unexpected .NET scanner version {full_version!r}")
    version = match[1]
    name = f"appsectarium-v{version}-{system}-{architecture}.zip"
    runtime = [binary, filesystem, sqlite, "LICENSE", "THIRD-PARTY-NOTICES.txt"]
    reviewer_files = [path for path in json.loads((reviewer / "scripts/release-files.json").read_text(encoding="utf-8-sig"))
                      if path not in {"LICENSE", "README.md"}]
    local_docs = [
        "README.md",
        "docs/README.md",
        "docs/development.md",
        "docs/distribution-plan.md",
        "docs/dotnet-coverage.md",
        "docs/dotnet-preview.md",
        "docs/local-mcp.md",
        "docs/review-cli.md",
        "docs/review-memory.md",
        "docs/review-sharing-dotnet.md",
        "docs/review.md",
        "docs/scanning.md",
    ]
    contracts = ["threat-model.schema.json", "model-decision.schema.json"]
    manifest = "release-manifest.json"

    output.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="appsectarium-package-") as temporary:
        root = Path(temporary)
        stage = root / "stage"
        copy_payload(publish, stage, runtime)
        reviewer_files = stage_reviewer(reviewer, stage, checked_files(reviewer_files))
        copy_payload(ROOT, stage, local_docs)
        copy_payload(ROOT / "Appsectarium.Core" / "Contracts", stage / "schemas", contracts)
        files = checked_files([*runtime, *reviewer_files, *local_docs, *(f"schemas/{name}" for name in contracts)])
        files = checked_files([manifest, *make_skill_portable(stage, files)])
        (stage / manifest).write_text(json.dumps({"schema_version": "1.0", "product": "appsectarium",
            "version": version, "platform": system, "architecture": architecture, "files": files}, indent=2) + "\n", encoding="utf-8")
        archive_path = root / name
        with ZipFile(archive_path, "w", compression=ZIP_DEFLATED) as archive:
            for member in files:
                archive.write(stage / member, arcname=member)
        extracted = root / "extracted"
        with ZipFile(archive_path) as archive:
            if checked_files(archive.namelist()) != files:
                raise ValueError("Archive members differ from the package manifest")
            archive.extractall(extracted)
        smoke(extracted, binary, reviewer, full_version, catalog, env)
        tool_work = root / "dotnet-tool"
        tool_work.mkdir()
        project = ROOT / "tools/PackAppsectarium/PackAppsectarium.csproj"
        pointer, runtime = dotnet_tool_package.pack(project, stage, tool_work, rid, version, TARGETS, archive_path, binary)
        installed = dotnet_tool_package.smoke_install(runtime.parent, tool_work, version, rid, binary)
        if invoke(installed, "catalog", "info", env=env) != invoke(extracted / binary, "catalog", "info", env=env):
            raise ValueError("The installed .NET tool and extracted archive report different catalogs")
        smoke_agents(installed, reviewer, env)
        print(f"Verified ZIP and .NET tool payload parity and installation for {rid}.")
        publish_artifact(archive_path, output)
        publish_artifact(runtime, output)
        # All pointer packages describe the same four RIDs. Publish one from the matrix.
        if rid == "linux-x64":
            publish_artifact(pointer, output)
    return output / name


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--publish", type=Path, required=True)
    parser.add_argument("--reviewer", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--rid", choices=TARGETS, required=True)
    parser.add_argument("--catalog", type=Path, help="Standalone ZIP to use for the extracted review smoke test")
    args = parser.parse_args()
    try:
        catalog = args.catalog.resolve() if args.catalog is not None else None
        print(create_package(args.publish.resolve(), args.reviewer.resolve(), args.output.resolve(), args.rid, catalog))
    except subprocess.CalledProcessError as error:
        sys.exit(error.stderr or error.stdout or str(error))
