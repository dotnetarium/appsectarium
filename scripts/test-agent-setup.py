"""Verify skill installation and MCP registration from an extracted archive."""

import argparse
import json
import os
from pathlib import Path
import runpy
import shutil
import subprocess
from tempfile import TemporaryDirectory


def invoke(*command, check=True):
    result = subprocess.run([str(arg) for arg in command], capture_output=True,
                            text=True, encoding="utf-8", timeout=30)
    if check and result.returncode != 0:
        raise RuntimeError(f"{command!r} failed with exit code {result.returncode}: {result.stderr.strip()}")
    return result


def check(scanner, root, validate_links):
    source = root / "source checkout café"
    source.mkdir()
    packaged_skill = scanner.parent / "skills/mehscan-security"
    contents = sorted(file.relative_to(packaged_skill).as_posix()
                      for file in packaged_skill.rglob("*") if file.is_file())

    def setup(agent, executable=scanner, install_only=False, check=True):
        args = [executable, "setup", "--agent", agent, "--source-root", source,
                "--profile-home", root / "agent profiles"]
        if install_only:
            args.append("--install-only")
        call = invoke(*args, check=check)
        return json.loads(call.stdout) if check else call

    def skill_id(executable, skill):
        runtime = invoke(executable, "state", "runtime-template", "--skill-root", skill)
        return json.loads(runtime.stdout)["skill_bundle_id"]

    def verify_skill(installed):
        active = Path(installed["skill"])
        snapshot = Path(installed["archived_skill"])
        for copy in [active, snapshot]:
            assert sorted(file.relative_to(copy).as_posix()
                          for file in copy.rglob("*") if file.is_file()) == contents
            validate_links(copy, contents)
            for name in contents:
                assert (copy / name).read_bytes() == (packaged_skill / name).read_bytes(), name
            assert skill_id(scanner, copy) == skill_id(scanner, packaged_skill)
        assert installed["server"]["args"] == ["mcp", "stdio", "--source-root", str(source.resolve())]
        assert Path(installed["server"]["command"]) == scanner

    profile = root / "agent profiles"
    foreign = {"mcpServers": {"existing": {"type": "http", "url": "https://example.invalid/mcp"}},
               "otherSetting": {"keep": True}}
    for agent, location in [("claude", ".claude.json"), ("vscode", ".copilot/mcp-config.json")]:
        config = profile / location
        config.parent.mkdir(parents=True, exist_ok=True)
        config.write_text(json.dumps(foreign), encoding="utf-8")
        if os.name != "nt":
            config.chmod(0o600)
        installed = setup(agent)
        assert installed["registered"] and Path(installed["config"]) == config
        verify_skill(installed)
        data = json.loads(config.read_text(encoding="utf-8"))
        assert data["mcpServers"][installed["server_name"]] == installed["server"]
        del data["mcpServers"][installed["server_name"]]
        assert data == foreign
        if os.name != "nt":
            assert (config.stat().st_mode & 0o777) == 0o600
        before = config.read_bytes()
        assert setup(agent) == installed
        assert before == config.read_bytes()

    codex = setup("codex", install_only=True)
    assert not Path(codex["config"]).exists()
    verify_skill(codex)

    # Each CI runner exercises discovery without needing an agent login or installation.
    # With Codex on PATH, also run its real configuration commands on an isolated profile.
    if shutil.which("codex"):
        codex_config = Path(codex["config"])
        assert not codex_config.parent.exists()
        registered = setup("codex")
        with codex_config.open("a", encoding="utf-8") as stream:
            stream.write('\n[mcp_servers.existing]\nurl = "https://example.invalid/mcp"\n')
        before = codex_config.read_bytes()
        assert b"[mcp_servers.existing]" in before
        assert registered["registered"] and registered["server_name"] == codex["server_name"]
        assert setup("codex") == registered
        assert before == codex_config.read_bytes()

    example = source / "Example.cs"
    example.write_text('class Example { string Name => "evidence"; }\n', encoding="utf-8")
    project_config = root / "project.json"
    project_config.write_text('{"repository_key":"fixture:setup","stream":"local"}\n', encoding="utf-8")
    inventory = root / "inventory"
    invoke(scanner, "project", "prepare", source, "--config", project_config,
           "--output", inventory, "--memory-mode", "temporary")
    receipt = inventory / "project-run.json"
    bound = ["--project-run", receipt]
    claim = root / "claim.json"
    claim.write_text(invoke(scanner, "state", "claim", *bound, "--attempt-id", "setup-smoke",
                            "--expected-generation", "0", "--operation-key", "claim").stdout, encoding="utf-8")
    old_skill = ["--skill-root", codex["skill"]]
    plan = root / "plan.json"
    plan.write_text(invoke(scanner, "state", "plan-template", *bound, *old_skill,
                           "--policy", "value").stdout, encoding="utf-8")
    bound += ["--claim", claim]
    invoke(scanner, "state", "plan", *bound, *old_skill, "--input", plan, "--operation-key", "plan")

    # Keep a second package path with a changed skill, leaving the original pair readable.
    newer = root / "second release"
    shutil.copytree(scanner.parent, newer)
    new_scanner = newer / scanner.name
    new_skill = newer / "skills/mehscan-security"
    with (new_skill / "SKILL.md").open("ab") as stream:
        stream.write(b"\n<!-- changed skill for upgrade fixture -->\n")
    upgraded = setup("codex", new_scanner, install_only=True)
    assert upgraded["server_name"] != codex["server_name"]
    assert upgraded["skill"] == codex["skill"]
    assert skill_id(new_scanner, upgraded["skill"]) == skill_id(new_scanner, new_skill)
    assert skill_id(scanner, codex["archived_skill"]) == skill_id(scanner, packaged_skill)
    copilot_upgrade = setup("vscode", new_scanner)
    copilot_config = json.loads(Path(copilot_upgrade["config"]).read_text(encoding="utf-8"))
    assert copilot_config["mcpServers"][installed["server_name"]] == installed["server"]
    assert copilot_config["mcpServers"][copilot_upgrade["server_name"]] == copilot_upgrade["server"]
    resumed = invoke(scanner, "state", "work", *bound, "--resume-only", "true",
                     "--skill-root", codex["archived_skill"])
    assert json.loads(resumed.stdout)["payload"]["runtime"]["skill_bundle_id"] == skill_id(scanner, packaged_skill)
    mismatched = invoke(scanner, "state", "work", *bound, "--resume-only", "true",
                        "--skill-root", upgraded["skill"], check=False)
    assert mismatched.returncode == 2 and "Review skill differs from the plan" in mismatched.stderr, mismatched

    active = Path(upgraded["skill"]) / "SKILL.md"
    active.write_bytes(active.read_bytes() + b"\n<!-- user edit -->\n")
    edited = active.read_bytes()
    refused = setup("codex", install_only=True, check=False)
    assert refused.returncode == 2 and "unmanaged or edited skill" in refused.stderr, refused
    assert active.read_bytes() == edited
    assert list(source.iterdir()) == [example]


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("scanner", type=Path)
    parser.add_argument("reviewer_test", type=Path)
    args = parser.parse_args()
    with TemporaryDirectory(prefix="appsectarium-setup-smoke-") as directory:
        root = Path(directory).resolve()
        os.environ["MEHSCAN_STATE_HOME"] = str(root / "review-state")
        check(args.scanner.resolve(strict=True), root,
              runpy.run_path(str(args.reviewer_test))["validate_document_links"])
    print("Installed skills, agent configuration, and skill upgrade checks passed.")
