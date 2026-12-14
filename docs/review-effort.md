# Appsectarium review workflow

Choose a scope and effort independently. Use **Standard** by default. A
repository review covers the selected repository. A PR covers its affected
relationships and changed paths at the pinned base and head. A delta uses a
pinned baseline and head, including new and changed relationships and prior
decisions with changed evidence. Full applies within the chosen scope.

| Effort | Work to take from the queue | When to rerank | When to stop |
| --- | --- | --- | --- |
| **Fast** | Investigate the strongest credible signals and verify concrete questions whose answers could change the report. | Rank once. Promote an item when genuinely new evidence makes it materially more important. | Every strong signal and report-changing verification has an answer or a specific blocker, or the allowance is exhausted. |
| **Standard** | Do Fast work and add exact IDs whose source evidence makes a specific risk plausible and points to a concrete caller, producer, or control check. Verify pending decisions and changed or conflicting premises in that work. | Reorder affected groups when a deciding fact changes the next check. | Every qualifying in-scope check and applicable verification has an answer or a specific blocker, or the allowance is exhausted. Keep the remaining IDs visible as unassessed. |
| **Full** | Account for every admitted in-scope ID and required check, including broader groups and changed paths with zero candidates. Verify pending decisions and changed or conflicting premises throughout the scope. | Rerank at the transition from the strongest signals to the broader queue. Reorder remaining work when new evidence changes its priority. | All admitted items and required checks have dispositions. Continue while any required check is answerable within the allowance. Record blockers and coverage limits explicitly. |

## Decide which IDs enter the plan

The inventory is the whole queue for the selected scope. Scanner priority is
an ordering hint. For Fast, select the strongest signals and the decisions
that could change the report. For Standard, add eligible work one ID or
shared evidence group at a time. Record both of the following before selecting
each addition.

- The exact IDs and the source location of the caller, producer, or control
  that makes a particular failure plausible.
- The fact that would settle or materially change the decision and the first
  source location or artifact to check. For a shared fact, record which call
  or condition connects each ID to it.

A scanner label, a generic sink, and an unreviewed item are insufficient
grounds to schedule a batch. For example, a known renderer shared by three
callers can justify checking their common output boundary. Other renderers
stay unassessed until their own evidence qualifies them. If the fact depends
on unavailable deployment evidence, keep the specific prerequisite with the
eligible ID and continue with the next answerable check. Full schedules the
remaining admitted IDs and required checks after the priority work.

## Keep one queue

Save a working queue beside the native project, outside the source checkout.
Record the scope, effort, source and inventory fingerprints, exact scoped IDs,
and the original allowance. Keep the private claim nearby. Key entries by
native review ID, or a stable check ID for a changed path or named check.
For each entry, save its next deciding fact, evidence path and range or the
artifact to obtain, and its state of **ready**, **blocked**, or **resolved**.
Link entries that share a producer, caller, or control. Use the native
decision ID or receipt to refer to recorded evidence and verdicts.

Keep unchanged decisions and untouched backlog visible in delta comparisons.
Use the affected IDs for the live queue. Keep blocked items with the missing
prerequisite, and ready items with the reason they are outside the preset or
remaining allowance. Keep new source questions about an in-scope change with
that operation. A distinct lead trace starts from its saved origin on request.

## Rank, investigate, record, verify, continue

1. Rank by credible impact, reachable actor and effect, evidence of a failed
   control, and the cost of the next deciding check. Group shared facts and
   select the next funded batch.
2. Inspect the deciding source or supplied deployment evidence. Check that
   a shared fact applies to each ID's caller, actor, branch, operand, and effect
   before using it for that ID. Split members whose evidence differs.
3. Finalize and record the exact IDs using the current native work package.
   Keep decisions and supersessions in native history. Refresh native status
   and save the queue after every batch.
4. Verify pending decisions when available evidence can settle them. Reopen a
   settled decision when new evidence changes or conflicts with its basis.
   Record the checked fact and exact current parents. If a fact depends on a
   missing deployment artifact, record which artifact and deployment are
   needed and continue with other answerable work.
5. Update the next checks and continue under the same scope and allowance.
   Rerank at the preset's triggers. A report requested early can be a checkpoint
   while the same review continues. Use a new batch key for new work and the
   original operation key when retrying an interrupted write.

## Save the result

Report coverage under the chosen effort, pending verification, and unassessed
work. Give exact IDs or changed paths, the first check for each unfinished
group, and the stop reason. If a limit or missing prerequisite stopped the
review, save the affected IDs, the first check to resume, and the current
project, plan, and claim or close receipt. An early or partial report should
identify the queue and status snapshot from which it was written.

Resume an open review with the same claim, scope, and queue. For verification
after close, start from the latest applicable receipt and use the saved IDs
and current evidence. Preserve earlier receipts so their original findings
can be reproduced. An **Independent Audit** is an explicit request to reassess
saved decisions independently. Targeted verification is part of the ongoing
review.
