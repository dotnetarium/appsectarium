import copy
from contextlib import redirect_stderr, redirect_stdout
import csv
from decimal import Decimal
import io
import json
from pathlib import Path
import tempfile
import subprocess
import sys
from types import SimpleNamespace
import unittest
from unittest.mock import patch

import inventory
import timing


class Files(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)


class TimingTests(Files):
    key = ("project", "listing", "4", "", "")

    def results(self, spike):
        pairs = {i: {"baseline": Decimal(1), "candidate": Decimal(2)} for i in range(1, 4)}
        pairs[2]["candidate"] = Decimal(1) + Decimal(spike)
        return {self.key: pairs}

    def check(self, initial, repeat, code, status):
        output = io.StringIO()
        self.assertEqual(timing.report(initial, repeat, output), code)
        row, = csv.DictReader(io.StringIO(output.getvalue()))
        self.assertEqual(row["status"], status)
        self.assertEqual(row["candidate_ms"], "2")
        return row

    def test_strict_unrounded_cutoff_and_one_slow_pair(self):
        self.check(self.results("1000"), {}, 0, "ok")
        self.check(self.results("1000.000001"), {}, 1, "recheck")

    def test_spike_retained_when_repeat_clears(self):
        row = self.check(self.results(1200), self.results(1), 0, "isolated_spike")
        self.assertEqual(row["worst_delta_ms"], "1200")
        self.assertEqual(row["repeat_worst_delta_ms"], "1")

    def test_repeat_slowdown_requires_revision(self):
        self.check(self.results(1200), self.results(1100), 1, "revise")

    def test_warmup_then_alternate_and_reverse(self):
        programs = {"baseline": "a", "candidate": "b"}
        for reverse, order in ((False, "ab ab ba ab"), (True, "ab ba ab ba")):
            with patch.object(timing, "elapsed_ms", return_value=Decimal(1)) as clock:
                data = timing.measure(self.root / order, self.key, programs, reverse)
            self.assertEqual("".join(call.args[0] for call in clock.call_args_list), order.replace(" ", ""))
            self.assertEqual(len(data[self.key]), 3)

    def test_invalid_samples(self):
        path = self.root / "samples.csv"
        base = "workload,jobs,pair,engine,wall_ms\n" + "".join(
            f"x,4,{i},{side},100\n" for i in range(1, 4) for side in ("baseline", "candidate"))
        for extra in ("x,4,3,baseline,30", "x,4,4,candidate,10", "x,4,4,candidate,NaN"):
            path.write_text(base + extra)
            with self.assertRaises(ValueError):
                timing.load(path)

    def test_csv_rejects_invalid_worker_counts_and_ambiguous_rows(self):
        path = self.root / "samples.csv"
        header = "workload,jobs,pair,engine,wall_ms"
        for content in (
            header + "\n" + "".join(
                f"x,0,{i},{side},100\n" for i in range(1, 4) for side in ("baseline", "candidate")
            ),
            header + ",jobs\nx,4,1,baseline,100,8\n",
            header + "\nx,4,1,baseline,100,extra\n",
            header + ",mode\nx,4,1,baseline,100\n",
        ):
            with self.subTest(content=content):
                path.write_text(content)
                with self.assertRaises(ValueError):
                    timing.load(path)

    def test_runner_rechecks_only_on_breach_and_keeps_samples(self):
        for delta, expected, code in ((1000, "ok", 0), (1001, "revise", 1)):
            args = SimpleNamespace(output=self.root / expected, baseline=Path("a"), candidate=Path("b"),
                                   workload="demo", workflow="export", jobs=1, effort="full")
            durations = [0, 0, 1, 1 + delta, 1, 1, 1, 1, 0, 0, 1 + delta, 1, 1, 1, 1, 1]
            output = io.StringIO()
            with patch.object(timing, "elapsed_ms", side_effect=durations) as clock, \
                    redirect_stdout(output), redirect_stderr(io.StringIO()):
                self.assertEqual(timing.run(args), code)
            self.assertEqual(clock.call_count, 8 if code == 0 else 16)
            self.assertTrue((args.output / "samples.csv").is_file())
            self.assertEqual((args.output / "recheck.csv").is_file(), code == 1)
            summary = next(csv.DictReader(io.StringIO(output.getvalue())))
            self.assertEqual(summary["mode"], "full")
            self.assertEqual(summary["status"], expected)

    def test_workloads_do_not_cancel_each_other(self):
        key2 = ("other", "listing", "4", "", "")
        output = io.StringIO()
        self.assertEqual(timing.report({**self.results(1200), key2: self.results(10)[self.key]},
                                       {}, output), 1)
        rows = list(csv.DictReader(io.StringIO(output.getvalue())))
        self.assertEqual([r["status"] for r in rows], ["ok", "recheck"])

    def test_new_spike_in_supplied_repeat_requires_recheck(self):
        self.check(self.results(1), self.results(1100), 1, "recheck")

    def test_effort_timings_stay_separate(self):
        path = self.root / "efforts.csv"
        rows = ["workload,jobs,mode,pair,engine,wall_ms"]
        for mode in ("fast", "standard", "full"):
            for pair in range(1, 4):
                rows.append(f"cards,4,{mode},{pair},baseline,10")
                duration = 1011 if mode == "full" and pair == 2 else 10
                rows.append(f"cards,4,{mode},{pair},candidate,{duration}")
        path.write_text("\n".join(rows))
        output = io.StringIO()
        self.assertEqual(timing.report(timing.load(path), {}, output), 1)
        statuses = {row["mode"]: row["status"] for row in csv.DictReader(io.StringIO(output.getvalue()))}
        self.assertEqual(statuses, {"fast": "ok", "standard": "ok", "full": "recheck"})

    def test_unknown_recheck_workload_is_not_accepted(self):
        other = ("other", "listing", "4", "", "")
        with self.assertRaisesRegex(ValueError, "unknown workload"):
            timing.report(self.results(1100), {other: self.results(10)[self.key]}, io.StringIO())


class InventoryTests(Files):
    def page(self, name, entries, index=0, total=0, current=0, previous=0, **extra):
        data = dict(schema_version="38", review_count=len(entries), source_fingerprint="project",
                    entries=entries, coverage=dict.fromkeys(inventory.COUNTS, 0), include_review_material=False,
                    marker_admission=dict(page=index, admitted=current, previously_admitted=previous,
                                          recognized=total, budget_deferred=total-current-previous))
        data.update(extra)
        path = self.root / name
        path.write_text(json.dumps(data))
        return path

    def test_all_pages_and_order(self):
        a, b = {"review_id": "a"}, {"review_id": "b"}
        first = self.page("first", [a], total=2, current=1)
        last = self.page("last", [b], index=1, total=2, current=1, previous=1)
        whole = self.page("whole", [b, a], total=2, current=2)
        self.assertEqual(inventory.read([first, last]), inventory.read([whole]))
        for pages in ([first], [last], [last, first], [first, first]):
            with self.assertRaises(ValueError):
                inventory.read(pages)

    def test_duplicate_and_incompatible_inputs(self):
        with self.assertRaises(ValueError):
            inventory.read([self.page("dupe", [{"review_id": "x"}]*2)])
        before = inventory.read([self.page("original", [])])
        for kwargs in (dict(include_review_material=True), dict(source_fingerprint="other"),
                       dict(impact_scope={"scope": "partial"})):
            with self.assertRaises(ValueError):
                inventory.compare(before, inventory.read([self.page("other", [], **kwargs)]))

    def test_first_page_cannot_claim_missing_entries(self):
        with self.assertRaisesRegex(ValueError, "inconsistent marker pages"):
            inventory.read([self.page("empty", [], total=1, current=1)])

    def test_all_pages_flag_conflicts_with_outstanding_pages(self):
        first = self.page("first", [{"review_id": "a"}], total=2, current=1)
        data = json.loads(first.read_text())
        data["marker_admission"]["all_pages"] = True
        first.write_text(json.dumps(data))
        last = self.page("last", [{"review_id": "b"}], index=1, total=2, current=1, previous=1)
        with self.assertRaisesRegex(ValueError, "inconsistent marker pages"):
            inventory.read([first, last])

    def test_continuations_must_match_the_first_page_repository(self):
        left = {"repository": {"repository_key": "left"}}
        right = {"repository": {"repository_key": "right"}}
        first = self.page("first", [{"review_id": "a"}], total=2, current=1, identity_catalog=left)
        last = self.page("last", [{"review_id": "b"}], index=1, total=2, current=1, previous=1,
                         identity_catalog=right)
        with self.assertRaisesRegex(ValueError, "continuation does not match first page"):
            inventory.read([first, last])

    def test_native_comparison_rejects_admitted_source_questions(self):
        path = self.page("enriched", [{"review_id": "a", "rule_id": "model-discovered-security-question"}])
        with self.assertRaisesRegex(ValueError, "use a native inventory export"):
            inventory.read([path])

    def test_movement_and_field_changes_are_visible(self):
        old = [{"review_id": "a"}, {"review_id": "b", "line": 1}]
        new = [{"review_id": "a", "value_hint": {}}, {"review_id": "b", "line": 2},
               {"review_id": "c", "comprehensive_exclusion": {}}]
        result = inventory.compare(inventory.read([self.page("before", old)]),
                                   inventory.read([self.page("after", new)]))
        self.assertEqual(result["changed_review_count"], 3)
        self.assertEqual(result["changes"][1]["fields"], ["line"])
        self.assertEqual(result["native_counts_by_effort"]["fast"], dict(before=2, after=2, added=1, removed=1))
        self.assertEqual(result["native_counts_by_effort"]["standard"], dict(before=2, after=2, added=0, removed=0))

        self.assertEqual(result["effort"], "standard")
        self.assertEqual(result["scope"], "native_inventory_only")
        self.assertEqual(result["changes"][0]["after"], ["standard", "full"])
        self.assertEqual(result["changes"][2]["after"], ["fast"])
        self.assertEqual(result["native_counts_by_effort"]["full"], result["native_counts_by_effort"]["standard"])
        for stored in inventory.NATIVE_HINTS:
            self.assertNotIn(stored, json.dumps(result))

    def test_cli_effort_names_default_and_alias(self):
        path = self.page("snapshot", [{"review_id": "a"}])
        command = [sys.executable, inventory.__file__, "--before", str(path), "--after", str(path)]
        for options, expected in [([], "standard"), (["--mode", "Fast"], "fast"),
                                  (["--effort", "Full"], "full")]:
            result = json.loads(subprocess.check_output([*command, *options]))
            self.assertEqual(result["effort"], expected)
            self.assertEqual(list(result["native_counts_by_effort"]), ["fast", "standard", "full"])
            self.assertNotIn("policy_counts", result)

    def test_full_does_not_include_excluded_ids_or_imply_modeled_checks(self):
        entries = [{"review_id": "a", "value_hint": {}, "comprehensive_exclusion": {}}]
        result = inventory.compare(inventory.read([self.page("before", [])]),
                                   inventory.read([self.page("after", entries)]), "full")
        self.assertEqual(result["scope"], "native_inventory_only")
        self.assertEqual(result["changes"][0]["after"], [])
        self.assertEqual(result["native_counts_by_effort"]["full"]["after"], 0)

    def test_selected_effort_controls_minutes_and_annotations(self):
        before = inventory.read([self.page("before", [{"review_id": "x", "value_hint": {}}])])
        after = inventory.read([self.page("after", [])])
        for effort, minutes in [("fast", 0), ("standard", 1), ("full", 1)]:
            result = inventory.compare(before, after, effort)
            edits = copy.deepcopy(result)
            edits["changes"][0].update(label="wrong premise", seconds=60)
            inventory.account(result, edits)
            self.assertEqual(result["recorded_minutes_avoided"], minutes)
        with self.assertRaisesRegex(ValueError, "annotations must match"):
            inventory.account(inventory.compare(before, after, "fast"), edits)

    def test_manual_accounting_counts_only_confirmed_removals_once(self):
        old = [{"review_id": rid} for rid in "abcde"]
        new = [{"review_id": "e", "value_hint": {}}]
        result = inventory.compare(inventory.read([self.page("before", old)]),
                                   inventory.read([self.page("after", new)]))
        edits = copy.deepcopy(result)
        for row, label in zip(edits["changes"], ("wrong premise", None, "unresolved", "valid", "wrong premise")):
            row.update(label=label, seconds=90)
        inventory.account(result, edits)
        self.assertEqual(result["confirmed_unnecessary_removed"], 1)
        self.assertEqual(result["recorded_minutes_avoided"], 1.5)

    def test_stale_annotations_rejected(self):
        before = inventory.read([self.page("before", [])])
        result = inventory.compare(before, before)
        with self.assertRaises(ValueError):
            inventory.account(result, dict(result, source_fingerprint="different"))

    def test_same_field_different_edit_invalidates_annotations(self):
        def snapshot(line):
            return inventory.read([self.page(str(line), [{"review_id": "a", "line": line}])])

        before = snapshot(1)
        annotated = inventory.compare(before, snapshot(2))
        result = inventory.compare(before, snapshot(3))
        self.assertEqual(annotated["changes"], result["changes"])
        with self.assertRaisesRegex(ValueError, "annotations must match"):
            inventory.account(result, annotated)


if __name__ == "__main__":
    unittest.main()
