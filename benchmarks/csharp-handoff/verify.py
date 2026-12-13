#!/usr/bin/env python3
"""Build the four C# fixtures and verify the scanner and grouped review states."""

import argparse
from collections import defaultdict
import csv
import json
from pathlib import Path
import shutil
import subprocess
from tempfile import TemporaryDirectory


ROOT = Path(__file__).resolve().parent
SAMPLES = {"first marker": "first", "second marker": "second", "": "empty"}


def capture(*command):
    return subprocess.check_output(command, text=True, encoding="utf-8")


def verify_runtime(app, root, scratch, cases):
    artifacts = scratch / "build" / app
    subprocess.run(
        ["dotnet", "build", root / f"{app}.csproj", "-c", "Release", "--artifacts-path", artifacts],
        check=True,
    )
    executable = artifacts / "bin" / app / "release" / f"{app}.dll"
    records = defaultdict(dict)
    for line in capture("dotnet", executable).splitlines():
        record = json.loads(line)
        case, sample = record["name"], SAMPLES[record["value"]]
        if sample in records[case]:
            raise ValueError(f"{app}/{case} produced duplicate output for {sample}")
        records[case][sample] = record["messages"]

    expected = {case["case"]: {sample: json.loads(case[sample]) for sample in SAMPLES.values()}
                for case in cases}
    for name in sorted(expected.keys() | records.keys()):
        if records.get(name) != expected.get(name):
            raise ValueError(f"{app}/{name} runtime output differs from outcomes.csv")


def verify_inventory(scanner, app, root, scratch, cases, hops):
    output = scratch / f"{app}-{hops}"
    options = ["--csharp-hops", str(hops)] if hops != 3 else []
    capture(scanner, "investigate", "review-inventory", root, "--output", output, *options)
    cache = json.loads((output / "scan-cache.json").read_text(encoding="utf-8"))
    overview = json.loads((output / "overview.json").read_text(encoding="utf-8"))
    if overview["coverage"]["parse_failed"]:
        raise ValueError(f"{app} has a parse failure")

    states = defaultdict(list)
    for path in cache["scan"].get("security_paths", []):
        if path["capability"] != "logging":
            continue
        location = path["steps"][0]["location"]
        source = location["path"]
        if source == "Program.cs":
            source = f"{source}:{location['start']['line']}"
        states[source].append(path["state"])

    column = "three_hops" if hops == 3 else "four_hops"
    for case in cases:
        actual = "+".join(sorted(states.pop(case["source"], []))) or "absent"
        if actual != case[column]:
            raise ValueError(f"{app}/{case['case']} at {hops} hops has {actual}, expected {case[column]}")
    if states:
        raise ValueError(f"{app} at {hops} hops has unexpected paths in {', '.join(sorted(states))}")

    listing = json.loads(capture(
        scanner, "investigate", "review-inventory-list", "--inventory", output,
        "--selection", "comprehensive", "--group-by", "handoff", "--limit", "200",
    ))
    members = [review_id for group in listing["groups"] for review_id in group["review_ids"]]
    inventory = json.loads((output / "inventory.json").read_text(encoding="utf-8"))
    ids = [entry["review_id"] for entry in inventory["entries"]]
    if sorted(ids) != sorted(members) or len(set(members)) != len(members):
        raise ValueError(f"{app} at {hops} hops changed review membership")
    if app == "CatalogViewer":
        two_routes = [group for group in listing["groups"]
                      if group.get("input_location", {}).get("path") == "Routes/TwoRoutesController.cs"]
        if len(two_routes) != 1 or len(two_routes[0]["review_ids"]) != 2:
            raise ValueError(f"{app} at {hops} hops must group both TwoRoutes reviews together")
    print(f"{app} at {hops} hops matched {len(cases)} expected states and {len(ids)} grouped review IDs")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--scanner", default="appsectarium", help="Appsectarium executable path or command")
    args = parser.parse_args()
    scanner = shutil.which(args.scanner)
    if scanner is None:
        parser.error(f"Scanner executable not found: {args.scanner}")

    fixtures = defaultdict(list)
    with (ROOT / "outcomes.csv").open(encoding="utf-8", newline="") as source:
        for case in csv.DictReader(source):
            fixtures[case["app"]].append(case)

    with TemporaryDirectory(prefix="appsectarium-csharp-fixtures-") as folder:
        scratch = Path(folder)
        for app, cases in sorted(fixtures.items()):
            root = ROOT / "apps" / app
            verify_runtime(app, root, scratch, cases)
            for hops in (3, 4):
                verify_inventory(scanner, app, root, scratch, cases, hops)
    print(f"Verified {sum(map(len, fixtures.values()))} cases across {len(fixtures)} apps")


if __name__ == "__main__":
    main()
