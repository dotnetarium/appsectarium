"""Time two offline jobs or check paired CSV timings for one-second regressions."""
import argparse
import csv
from decimal import Decimal, InvalidOperation
from pathlib import Path
from statistics import median
import subprocess
import sys
from tempfile import TemporaryDirectory
from time import perf_counter_ns

LIMIT_MS = 1000
KEY = ("workload", "workflow", "jobs", "mode", "build")
SAMPLES = (*KEY, "pair", "order", "engine", "wall_ms")


def load(path):
    """Read the paired format from benchmarks/scan/compare.py, plus optional dimensions."""
    groups = {}
    with path.open(encoding="utf-8-sig", newline="") as stream:
        reader = csv.DictReader(stream, strict=True)
        fields = reader.fieldnames or []
        required = {"workload", "jobs", "pair", "engine", "wall_ms"}
        if not required.issubset(fields) or len(fields) != len(set(fields)):
            raise ValueError(f"{path}: expected unique columns including {', '.join(sorted(required))}")
        for row in reader:
            if None in row or None in row.values():
                raise ValueError(f"{path}:{reader.line_num}: row does not match the header")
            jobs = int(row["jobs"])
            side = row["engine"]
            pair = int(row["pair"])
            ms = Decimal(row["wall_ms"])
            if not row["workload"] or jobs < 1 or pair < 1 or side not in ("baseline", "candidate"):
                raise ValueError(f"{path}: expected workload, positive jobs and pair, and baseline/candidate")
            if not ms.is_finite() or ms < 0:
                raise ValueError(f"{path}: invalid wall time")
            row["jobs"] = str(jobs)
            key = tuple(row.get(k, "") for k in KEY)
            values = groups.setdefault(key, {}).setdefault(pair, {})
            if side in values:
                raise ValueError(f"{path}: duplicate {side} for {key}, pair {pair}")
            values[side] = ms
    if not groups:
        raise ValueError(f"{path}: no measurements")
    for key, pairs in groups.items():
        if len(pairs) < 3 or any(len(values) != 2 for values in pairs.values()):
            raise ValueError(f"{key}: expected at least three complete pairs")
    return groups


def stats(pairs):
    a = [p["baseline"] for p in pairs.values()]
    b = [p["candidate"] for p in pairs.values()]
    worst = max(y - x for x, y in zip(a, b))
    return len(a), median(a), median(b), worst


def report(initial, repeat, output):
    if repeat.keys() - initial.keys():
        raise ValueError("recheck contains an unknown workload or configuration")
    writer = csv.writer(output)
    metrics = ("pairs", "baseline_ms", "candidate_ms", "worst_delta_ms")
    writer.writerow((*KEY, *metrics, *("repeat_" + m for m in metrics), "status"))
    blocked = False
    for key, pairs in sorted(initial.items()):
        original = stats(pairs)
        followup = stats(repeat[key]) if key in repeat else ("",) * 4
        status = "ok"
        if key in repeat and followup[-1] > LIMIT_MS:
            status = "revise" if original[-1] > LIMIT_MS else "recheck"
        elif original[-1] > LIMIT_MS:
            status = "isolated_spike" if key in repeat else "recheck"
        blocked |= status in ("recheck", "revise")
        writer.writerow((*key, *original, *followup, status))
    return int(blocked)


def elapsed_ms(program, output):
    output.mkdir()
    start = perf_counter_ns()
    subprocess.run([program, output.resolve()], check=True, stdout=subprocess.DEVNULL)
    return Decimal(perf_counter_ns() - start) / 1_000_000


def measure(path, key, programs, reverse=False):
    with path.open("x", newline="") as stream, TemporaryDirectory(dir=path.parent) as scratch:
        writer = csv.writer(stream)
        writer.writerow(SAMPLES)
        for name in programs:
            elapsed_ms(programs[name], Path(scratch) / name)
        for pair in range(1, 4):
            names = list(programs)
            if (pair % 2 == 0) != reverse:
                names.reverse()
            for order, name in enumerate(names, 1):
                # Retain one full pair for comparison. Other outputs stay on the same filesystem.
                parent = path.parent if pair == 1 else Path(scratch)
                duration = elapsed_ms(programs[name], parent / f"{path.stem}-{pair}-{name}")
                writer.writerow((*key, pair, order, name, duration))
                stream.flush()
    return load(path)


def run(args):
    args.output.mkdir(parents=True, exist_ok=False)
    programs = {"baseline": args.baseline.resolve(), "candidate": args.candidate.resolve()}
    key = (args.workload, args.workflow, str(args.jobs), args.effort, "")
    first = measure(args.output / "samples.csv", key, programs)
    repeat = {}
    if stats(first[key])[-1] > LIMIT_MS:
        print("Over one second. Check host load and implementation cost. Repeating.", file=sys.stderr)
        repeat = measure(args.output / "recheck.csv", key, programs, reverse=True)
    return report(first, repeat, sys.stdout)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    modes = parser.add_subparsers(required=True)
    timer = modes.add_parser("run", help="measure two local executable jobs")
    for flag in ("baseline", "candidate", "output"):
        timer.add_argument("--" + flag, type=Path, required=True)
    timer.add_argument("--workload", required=True)
    timer.add_argument("--workflow", required=True)
    timer.add_argument("--effort", "--mode", type=str.lower, choices=("fast", "standard", "full"),
                       default="standard", help="effort label for both jobs (default: standard)")
    timer.add_argument("--jobs", type=int, required=True, help="worker count label only")
    check = modes.add_parser("report", help="summarize existing CSVs")
    check.add_argument("samples", type=Path)
    check.add_argument("--recheck", type=Path)
    args = parser.parse_args()
    try:
        if hasattr(args, "baseline"):
            if args.jobs < 1:
                parser.error("worker count must be positive")
            return run(args)
        return report(load(args.samples), load(args.recheck) if args.recheck else {}, sys.stdout)
    except (OSError, KeyError, ValueError, TypeError, InvalidOperation, csv.Error, subprocess.CalledProcessError) as e:
        parser.error(str(e))


if __name__ == "__main__":
    sys.exit(main())
