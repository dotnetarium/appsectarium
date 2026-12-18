"""Build and test one Appsectarium release ZIP."""

import argparse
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

from dotnet_tool_package import TARGETS, VERSION, archive_name, checked_files, extract_archive, publish_artifact


ROOT = Path(__file__).resolve().parents[1]
SKILL = "skills/appsectarium"
LOCAL_SKILL = [f"{SKILL}/{name}" for name in ("SKILL.md", "agents/openai.yaml", "references/host-review.md")]
UPSTREAM_SKILLS = {
    "mehscan-security": "appsectarium",
    "mehscan-report-quality": "appsectarium-report-quality",
    "mehscan-revalidation": "appsectarium-revalidation",
}
REVIEWER_BRAND = re.compile(r"https?://[^\s<>`\])]+|(?P<name>mehscan-security|mehscan-report-quality|mehscan-revalidation)")
SKILL_BRAND = re.compile(r"https?://[^\s<>`\])]+|(?P<name>(?<![\w/-])[Mm]ehscan\b)(?![/:_-]|\.\w|\s+v?\d+\.\d+)")
LINK_OR_CODE = re.compile(r"(?m)^(?P<fence> {0,3}(?:`{3,}|~{3,})).*\n[\s\S]*?^(?P=fence)[ \t]*$|(`+)[^\n]*?\2|\]\(\s*(?P<link><[^>]+>|[^\s)]+)")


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


def link_unpacked_docs(stage, files):
    """Point packaged README links to repository docs that are outside the ZIP."""
    readme = stage / "docs/README.md"
    included = set(files)

    def rewrite(match):
        link = match["link"]
        if link is None:
            return match[0]
        url = urlsplit(link.strip("<>"))
        if url.scheme or url.netloc or not url.path:
            return match[0]
        linked = posixpath.normpath(posixpath.join("docs", unquote(url.path)))
        if linked in included or not linked.startswith("docs/") or PurePosixPath(linked).suffix != ".md" or not (ROOT / linked).is_file():
            return match[0]
        remote = urlunsplit(("https", "github.com", f"/dotnetarium/appsectarium/blob/main/{linked}", url.query, url.fragment))
        if link.startswith("<"):
            remote = f"<{remote}>"
        return match[0][:-len(link)] + remote

    readme.write_bytes(LINK_OR_CODE.sub(rewrite, readme.read_text(encoding="utf-8")).encode("utf-8"))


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
    for script in ("test-review-continuity.py", "test-local-mcp.py"):
        subprocess.run([sys.executable, "-B", str(ROOT / "scripts" / script), str(executable)],
                       check=True, timeout=120, env=env)
    subprocess.run([sys.executable, "-B", str(ROOT / "scripts/test-review-presets.py"), str(executable)],
                   check=True, timeout=300, env=env)
    subprocess.run([sys.executable, "-B", str(ROOT / "scripts/test-agent-setup.py"), str(executable),
                    str(reviewer / "scripts/test-installed-review.py")],
                   check=True, timeout=120, env=env)


def host_platform():
    system = {"Darwin": "macos", "Linux": "linux", "Windows": "windows"}.get(platform.system())
    machine = platform.machine().lower()
    return system, {"amd64": "x86_64", "arm64": "aarch64"}.get(machine, machine)


def package_environment(catalog):
    if catalog is None:
        return None
    env = os.environ.copy()
    env.pop("APPSECTARIUM_CATALOG", None)
    env.pop("MEHSCAN_CATALOG", None)
    return env


def verify_archive(archive, reviewer, rid, catalog):
    system, architecture, binary, *_ = TARGETS[rid]
    if host_platform() != (system, architecture):
        raise ValueError(f"{rid} must be tested on its target host")
    match = re.fullmatch(rf"appsectarium-v({VERSION})-{system}-{architecture}\.zip", archive.name)
    if match is None:
        raise ValueError(f"Unexpected release ZIP name: {archive.name}")
    version = match[1]
    with tempfile.TemporaryDirectory(prefix="appsectarium-package-smoke-") as temporary:
        extracted = Path(temporary)
        extract_archive(archive, extracted, rid, version)
        smoke(extracted, binary, reviewer, f"appsectarium {version}", catalog, package_environment(catalog))


def create_package(publish, reviewer, output, rid, catalog=None, cross_version=None, macos_jit=False):
    system, architecture, binary, filesystem, sqlite = TARGETS[rid]
    if macos_jit and system != "macos":
        raise ValueError("The self-contained JIT package targets macOS")

    runtime = [binary, filesystem, sqlite, "LICENSE", "THIRD-PARTY-NOTICES.txt"]
    macho_files = [binary, filesystem, sqlite]
    if macos_jit:
        runtime_files = checked_files([path.relative_to(publish).as_posix() for path in publish.rglob("*") if path.is_file()])
        required = {*runtime, "appsectarium.dll", "appsectarium.deps.json", "appsectarium.runtimeconfig.json",
                    "libcoreclr.dylib", "libclrjit.dylib", "libhostfxr.dylib", "libhostpolicy.dylib"}
        if missing := required.difference(runtime_files):
            raise ValueError(f"The self-contained JIT publish is missing: {', '.join(sorted(missing))}")
        runtime = runtime_files
        macho_files = [binary, *(name for name in runtime if name.endswith(".dylib"))]

    host = host_platform()
    env = package_environment(catalog)
    if cross_version is None:
        if host != (system, architecture):
            raise ValueError(f"{rid} must be packaged and tested on its target host")
        full_version = invoke(publish / binary, "--version", env=env)
    else:
        if rid != "osx-arm64" or host != ("macos", "x86_64"):
            raise ValueError("Cross-packaging requires an Intel macOS host and an Apple Silicon target")
        for name in macho_files:
            archs = subprocess.check_output(["lipo", "-archs", str(publish / name)], text=True, timeout=30).split()
            if "arm64" not in archs:
                raise ValueError(f"Expected an arm64 slice in {name}, got {archs}")
        full_version = cross_version
    match = re.fullmatch(rf"appsectarium ({VERSION})", full_version)
    if match is None:
        raise ValueError(f"Unexpected .NET scanner version {full_version!r}")
    version = match[1]
    name = archive_name(rid, version)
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
        "docs/review-effort.md",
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
        copy_payload(ROOT, stage, LOCAL_SKILL)
        copy_payload(ROOT, stage, local_docs)
        copy_payload(ROOT / "Appsectarium.Core" / "Contracts", stage / "schemas", contracts)
        files = checked_files([*runtime, *sorted(set(reviewer_files) | set(LOCAL_SKILL)), *local_docs,
                               *(f"schemas/{name}" for name in contracts)])
        link_unpacked_docs(stage, files)
        files = checked_files([manifest, *make_skill_portable(stage, files)])
        (stage / manifest).write_text(json.dumps({"schema_version": "1.0", "product": "appsectarium",
            "version": version, "platform": system, "architecture": architecture, "files": files}, indent=2) + "\n", encoding="utf-8")
        archive_path = root / name
        with ZipFile(archive_path, "w", compression=ZIP_DEFLATED) as archive:
            for member in files:
                archive.write(stage / member, arcname=member)
        with ZipFile(archive_path) as archive:
            if checked_files(archive.namelist()) != files:
                raise ValueError("Archive members differ from the package manifest")
            if cross_version is None:
                archive.extractall(root / "extracted")
        if cross_version is None:
            smoke(root / "extracted", binary, reviewer, full_version, catalog, env)
        publish_artifact(archive_path, output)
    return output / name


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--publish", type=Path)
    mode.add_argument("--verify-archive", type=Path, help="Run the existing ZIP smoke suite on its target platform")
    parser.add_argument("--reviewer", type=Path, required=True)
    parser.add_argument("--output", type=Path)
    parser.add_argument("--cross-version", help="Version reported by the host build for an Intel-to-Apple-Silicon cross-build")
    parser.add_argument("--macos-jit", action="store_true", help="Package all files from a self-contained macOS JIT publish")
    parser.add_argument("--rid", choices=TARGETS, required=True)
    parser.add_argument("--catalog", type=Path, help="Standalone ZIP to use for the extracted review smoke test")
    args = parser.parse_args()
    if args.publish is not None and args.output is None:
        parser.error("--publish requires --output")
    if args.verify_archive is not None and (args.output is not None or args.cross_version is not None or args.macos_jit):
        parser.error("--output, --cross-version, and --macos-jit require --publish")
    try:
        catalog = args.catalog.resolve() if args.catalog is not None else None
        reviewer = args.reviewer.resolve()
        if args.verify_archive is not None:
            verify_archive(args.verify_archive.resolve(), reviewer, args.rid, catalog)
        else:
            print(create_package(args.publish.resolve(), reviewer, args.output.resolve(), args.rid, catalog,
                                 args.cross_version, args.macos_jit))
    except subprocess.CalledProcessError as error:
        sys.exit(error.stderr or error.stdout or str(error))
