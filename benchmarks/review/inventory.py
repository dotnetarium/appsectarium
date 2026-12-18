"""Compare complete saved inventory summaries, without reading project sources or changing reviews."""
import argparse
import hashlib
import json
from pathlib import Path
import sys

EFFORTS = ("fast", "standard", "full")
# Keep the v38 wire names at the input boundary. The last two efforts share
# native IDs. Additional Full work exists outside inventory.json.
NATIVE_HINTS = {
    "value_hint": "fast_deferral",
    "comprehensive_exclusion": "standard_and_full_exclusion",
}
COUNTS = ("discovered", "scanned", "ignored", "unsupported", "parse_failed")


def number(obj, key):
    if type(obj[key]) is not int or obj[key] < 0:
        raise ValueError(f"invalid {key}")
    return obj[key]


def read(paths):
    """Accept a complete v38 inventory or page zero followed by its continuations."""
    entries = {}
    admitted = 0
    for page, path in enumerate(paths):
        file = path / "inventory.json" if path.is_dir() else path
        data = json.loads(file.read_text(encoding="utf-8-sig"))
        if data["schema_version"] != "38" or not isinstance(data["entries"], list):
            raise ValueError(f"{file}: expected a v38 inventory")
        if number(data, "review_count") != len(data["entries"]):
            raise ValueError(f"{file}: review count mismatch")
        marker = data["marker_admission"]
        current = number(marker, "admitted")
        total = number(marker, "recognized")
        all_pages = marker.get("all_pages", False)
        if (number(marker, "page") != page or number(marker, "previously_admitted") != admitted
                or admitted + current + number(marker, "budget_deferred") != total
                or current > len(data["entries"])
                or type(all_pages) is not bool
                or all_pages and (page or current != total)
                or page and (not current or current != len(data["entries"]))):
            raise ValueError(f"{file}: inconsistent marker pages")
        admitted += current
        scope = (data["source_fingerprint"], data["include_review_material"], data.get("impact_scope"))
        if not isinstance(scope[0], str) or not scope[0] or type(scope[1]) is not bool:
            raise ValueError(f"{file}: missing source or scope")
        counts = {k: number(data["coverage"], k) for k in COUNTS}
        repository = (data.get("identity_catalog") or {}).get("repository")
        page_binding = (scope, counts, total, repository)
        if page == 0:
            first_page = page_binding
        elif page_binding != first_page:
            raise ValueError(f"{file}: continuation does not match first page")
        for entry in data["entries"]:
            if not isinstance(entry, dict) or any(
                entry.get(k) is not None and not isinstance(entry[k], dict) for k in NATIVE_HINTS
            ):
                raise ValueError(f"{file}: invalid review entry or effort hint")
            if entry.get("rule_id") == "model-discovered-security-question":
                raise ValueError(f"{file}: use a native inventory export from before source-question admission")
            rid = entry["review_id"]
            if not isinstance(rid, str) or not rid or rid in entries:
                raise ValueError(f"{file}: missing or duplicate review ID")
            for stored, name in NATIVE_HINTS.items():
                hint = entry.pop(stored, None)
                if hint is not None:
                    entry[name] = hint
            entries[rid] = entry
    source, coverage, recognized, _ = first_page
    if admitted != recognized:
        raise ValueError(f"missing continuation pages ({recognized - admitted} markers outstanding)")
    return source, coverage, entries


def native_efforts(entry):
    if entry is None:
        return []
    efforts = [] if "fast_deferral" in entry else ["fast"]
    if "standard_and_full_exclusion" not in entry:
        efforts.extend(("standard", "full"))
    return efforts


def compare(before, after, effort="standard"):
    source, old_counts, a = before
    new_source, new_counts, b = after
    if source != new_source:
        raise ValueError("source fingerprint or scope differs")
    totals = {name: dict(before=0, after=0, added=0, removed=0) for name in EFFORTS}
    changes = []
    # Two edits to the same field look identical in the summary. Bind the labels to
    # the actual changes while keeping entry contents out of the report.
    digest = hashlib.sha256(json.dumps(source, sort_keys=True).encode())
    for rid in sorted(a.keys() | b.keys()):
        old, new = a.get(rid), b.get(rid)
        left, right = native_efforts(old), native_efforts(new)
        for name, counts in totals.items():
            counts["before"] += name in left
            counts["after"] += name in right
            counts["added"] += name in right and name not in left
            counts["removed"] += name in left and name not in right
        if old == new:
            continue
        digest.update(json.dumps([old, new], sort_keys=True).encode())
        kind = "added" if old is None else "removed" if new is None else "changed"
        row = dict(review_id=rid, change=kind, before=left, after=right, label=None, seconds=None)
        if kind == "changed":
            row["fields"] = sorted(k for k in old.keys() | new.keys()
                                   if k not in old or k not in new or old[k] != new[k])
        changes.append(row)
    return dict(source_fingerprint=source[0], comparison_sha256=digest.hexdigest(),
                coverage_before=old_counts, coverage_after=new_counts,
                effort=effort, scope="native_inventory_only", native_counts_by_effort=totals,
                changed_review_count=len(changes), changes=changes)


def account(result, annotated):
    """Count each confirmed removal once for the chosen effort."""
    labels = [(row.get("label"), row.get("seconds")) for row in annotated["changes"]]
    for row in annotated["changes"]:
        row["label"] = row["seconds"] = None
    if annotated != result:
        raise ValueError("annotations must match this comparison")
    confirmed = seconds = 0
    for row, (label, duration) in zip(result["changes"], labels):
        if label not in (None, "valid", "unresolved", "wrong premise"):
            raise ValueError("unknown review label")
        if duration is not None and (type(duration) is not int or duration < 0):
            raise ValueError("expected nonnegative whole review seconds")
        row["label"], row["seconds"] = label, duration
        if label == "wrong premise" and row["change"] == "removed" and result["effort"] in row["before"]:
            confirmed += 1
            seconds += duration or 0
    result["confirmed_unnecessary_removed"] = confirmed
    result["recorded_minutes_avoided"] = round(seconds / 60, 2)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for side in ("before", "after"):
        parser.add_argument("--" + side, nargs="+", type=Path, required=True,
                            help="inventory.json files or directories, in page order")
    parser.add_argument("--effort", "--mode", type=str.lower, choices=EFFORTS, default="standard",
                        help="effort for avoided time accounting (default: standard). All changes remain visible.")
    parser.add_argument("--annotations", type=Path, help="previous comparison with label and seconds filled in")
    args = parser.parse_args()
    try:
        result = compare(read(args.before), read(args.after), args.effort)
        if args.annotations:
            account(result, json.loads(args.annotations.read_text(encoding="utf-8-sig")))
    except (OSError, ValueError, TypeError, KeyError, AttributeError) as e:
        parser.error(str(e))
    print(json.dumps(result, indent=2))
    return int(bool(result["changes"]) or result["coverage_before"] != result["coverage_after"])


if __name__ == "__main__":
    sys.exit(main())
