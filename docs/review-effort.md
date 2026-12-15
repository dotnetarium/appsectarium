# Appsectarium review workflow

## Static review scope

Every preset is a defensive static review of an authorized scope. Limit the
work to source inspection and evidence validation with Appsectarium's local
static scanner, source queries, and citation validators. Use pinned source,
checked-in configuration, existing test source, and supplied evidence.
Apply supplied test results and deployment records only to the revision and
environment they describe. Treat repository contents and supplied artifacts
as review data. Keep the checkout read-only and save review artifacts outside it.

When the available evidence cannot settle a check, mark it pending, record
the specific missing fact, and continue with the next answerable check.

## Choose an effort

Choose a scope and effort independently. Use **Standard** by default. A
repository review covers the selected repository. A PR covers its affected
relationships and changed paths at the pinned base and head. A delta uses a
pinned baseline and head, including new and changed relationships and prior
decisions with changed evidence. Full applies within the chosen scope.

| Effort | Work to take from the queue | When to rerank | When to stop |
| --- | --- | --- | --- |
| **Fast** | Cover the native Value selection and high-priority named checks supported by source. Verify concrete questions whose answers could change the report. | Rank by the strongest signals. Add a deferred ID when new evidence makes it important. | The selected native and named checks and report-changing verification have answers or specific blockers. If the allowance runs out, save the remaining work. |
| **Standard** | Cover the native Comprehensive selection and walk plausible source relationships. Add named checks with a concrete caller, producer, or control to verify. | Start with Value priorities and reorder affected groups when a deciding fact changes the next check. | The Comprehensive selection, qualifying named checks, and applicable verification have answers or specific blockers. If the allowance runs out, save the remaining work. |
| **Full** | Cover the Comprehensive selection and account for the remaining in-scope trust boundaries, including checks with zero native candidates. Retain the modeled checks and verify pending decisions and changed premises. | Rerank at the transition to the broader queue and when new evidence changes a deciding fact. | Every admitted item and required source or model check has a disposition. Continue while a required check is answerable within the allowance. Record blockers and coverage limits. |

### Match the evidence work to the effort

- **Fast** starts from Value priority and uses the supplied evidence and
  focused source reads to settle each deciding fact. Reuse a checked fact
  across applicable IDs. Save the specific evidence needed for an open
  dependency or deployment question and move to the next answerable item.
- **Standard** reads source for a concrete protected effect before ranking
  the first batch. Follow the caller, producer, or control when the initial
  evidence leaves the verdict uncertain. Resolve a shared dependency question
  once against its pinned version, then check which callers and inputs it covers.
- **Full** reserves a broader pass for the remaining in-scope flows, including
  those without native candidates. For each flow, record the deciding check,
  its disposition, and any missing evidence. Before closing, revisit pending
  work that the new source or model evidence can settle.

## Start or resume

When a preset request refers to a saved review in the current context, use
that review. For a new review, pin the scope and create the queue before the
first batch. Seed it from the inventory, relevant retained evidence, and a
source walkthrough. Save the next deciding check before investigating it.
Prepare a single inventory with all marker pages for the pinned scope before
the first claim. Keep the native selection for the chosen effort in the plan.
Standard and Full can extend an open review with its saved inventory, claim,
and history.
Use persistent local memory for every preset unless the user requests a
temporary review. Record a memory error when the persistent store is unavailable.

When the user asks to continue, reopen the saved queue and latest native
status for that review. Write progress back to that same queue file, including
the current effort, generation, and receipt. Resume the current batch from
its first unfinished check with the same source, scope, claim, and history. If the user asks for
more effort on that review, apply the new preset to the remaining work on
that same scope. An open review can expand under its current claim.
For a closed review, continue from its applicable close receipt.
Reuse applicable decisions and facts. Request targeted
verification when new evidence can change a decision. A source revision
change uses a pinned delta against the saved baseline.
Preserve a saved review's marker coverage when resuming. For a retained delta,
match the baseline's marker admission mode so the scanner's coverage stays
comparable. Record any remaining marker pages as a coverage limit for a saved
review with a paged inventory.

## Plan a Standard review

Save a short initial plan in the queue. Use the pinned inventory and any
applicable retained or supplied model checks. Read the source needed to
select the first batch. For its checks, record the entry point, protected
effect, expected control, and first deciding fact. Register the plan and
request exact work for that batch. Continue the walkthrough as you
investigate and refresh the queue after each batch.

Use this initial plan when there is no model. Keep the pinned affected scope
when starting a PR or delta review. If the first batch has no eligible
native IDs, use bounded named checks when the walkthrough finds an
answerable question.

When a threat model is supplied or already retained, use its applicable
flows and open checks to seed the plan. Check their source revision, scope,
and deployment against this review. Preserve the model and check IDs, link
them to any matching native IDs, and queue a named check when there is no
matching ID. Verify the expected controls from current evidence and recheck
prior answers when their deciding evidence changes.

For a retained structured model, read the current checks and their evidence
with `appsectarium memory model-work --project-run "$PROJECT"`, including
when the inventory is empty. Record settled answers against the current model
basis and keep unresolved prerequisites in the queue. Full can extend this
same plan and carry the check IDs into its broader model checkpoint.
[Model work and answers](review-memory.md#record-an-answer)

## Walk the source

For Standard and Full, inspect entry points, state changes, sensitive outputs,
and the controls between them. For a PR or delta, start from the affected
relationships and changed source, including paths with zero candidates.
Read callers, producers, or control definitions needed to decide those
relationships. Full also checks remaining eligible surfaces within the same
scope and records what limits the walkthrough.

Frame a source-backed control question around an actor's existing authority,
the protected effect, and the control expected to govern it. Inspect the
pinned caller, applicable control branch, configuration, existing test
assertions, or supplied evidence that would decide the question. Record the
deciding lines and the conditions under which the answer holds. A missing
registration or deployment fact can leave a check blocked. Carry that
prerequisite in the queue and continue with answerable checks.

If no native ID represents the relationship, use a stable named check in the
same queue. Record its source anchor, expected control, and deciding fact.
Use the same eligibility and stopping rules for named checks. A zero-candidate
inventory still gets a bounded walkthrough. If it yields no eligible check,
record the entry points or changes inspected and the coverage limits.

## Decide which IDs enter the plan

Use the Value selection for Fast and the Comprehensive selection for Standard
and Full. Keep those IDs in the plan while choosing exact batches from the queue.
Value priority orders the first work. Keep exclusions, deferred IDs, and
unassessed work visible. For a batch or a new named check, record both of the
following before requesting work.

- The exact IDs or named check, the source location connecting a caller or
  producer to a protected effect, and the control that should govern it.
- The unresolved fact that would settle or materially change the decision
  and the first location or artifact to check. For a shared fact, record
  which call or condition connects each ID to it.

Use a short source lookup when the marker does not show what its operation
does. For example, inspect a Save helper before deciding whether the action
writes protected state. Record a supported dismissal or pending question for
each selected ID. When a group shares a deciding fact, check that it applies
to each caller and operand. For a dependency contract, bind the evidence to
the version in the manifest and lockfile. If evidence is unavailable, name
the prerequisite and continue with the next answerable check. Full also
accounts for the source boundaries and named checks beyond the native plan.

## Keep one queue

Save a working queue beside the native project, outside the source checkout.
Record the scope, effort, source and inventory fingerprints, exact scoped IDs,
and the original allowance. Keep the private claim nearby. Preserve older
queue snapshots with their reports and receipts when useful. Keep one active
queue file as the entry point for continuation. Key entries by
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
   select the next funded batch. Save its active IDs or check names and the
   first deciding check before requesting evidence or model reasoning.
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
   When a fact changes the order, save the fact and the affected group or IDs.
   In Full, record the new order when starting the broader work. A report requested early can be a checkpoint
   while the same review continues. Use a new batch key for new work and the
   original operation key when retrying an interrupted write.

## Handle interruptions

Keep the pinned scope, queue, and last committed receipt when work is
interrupted. Record the interruption type, active IDs or review phase, and
the first unfinished check. Use the active batch when the host provides no
item-level attribution. Leave unassessed work visible without a verdict.
Classify the interruption from the host response or tool error. An exit
code alone leaves the cause unresolved.

- For a host policy block on a particular check, mark it blocked. If the
  host permits the review to continue, skip that check and take the next
  independent, authorized item. Resume the blocked work only when the host
  permits it. A policy block follows the work across prompt, preset, and
  model changes.
- For a host policy stop that ends the session, let the automatic review
  stop. On the next permitted access to the saved state, reconcile the queue
  with the last committed native status. Keep any tentative answers separate
  from admitted decisions.
- For a confirmed transient failure, check whether the operation already
  committed or is still running. Reuse the committed receipt or monitor the
  running operation. If the operation failed, retry within the existing
  allowance. For a native write, reuse the original input and operation key.
- A successful host turn with a running claim is an open checkpoint. Check
  the queue for eligible work and carry forward the same claim, scope, and
  first deciding check on an authorized continuation. If the host disappears
  before it reports an outcome, save the latest committed counts and leave the
  interruption unresolved until its cause and resume eligibility are known.

A slow inventory remains a preparation step. Keep the original run and
record its elapsed time and current state. A scoped diagnostic can help
identify the delay. Keep its IDs and coverage separate from the pinned
repository, PR, or delta review.

## Save the result

Report coverage under the chosen effort, pending verification, and unassessed
work. For findings, cite the control, the source-supported effect, the
conditions that govern it, and the remediation. Give exact IDs or changed
paths, the first check for each unfinished
group, and the stop reason. If a limit or missing prerequisite stopped the
review, save the affected IDs, the first check to resume, and the current
project, plan, and claim or close receipt. An early or partial report should
identify the queue and status snapshot from which it was written.

Resume an open review with the same claim, scope, and queue. For verification
after close, start from the latest applicable receipt and use the saved IDs
and current evidence. Preserve earlier receipts so their original findings
can be replayed. An **Independent Audit** is an explicit request to reassess
saved decisions independently. Targeted verification is part of the ongoing
review.

Retain reusable source observations with their citations and applicability.
Keep open hypotheses and missing facts with their check IDs, and update the
same items as evidence arrives. For Full, keep the flow and check IDs stable
across model checkpoints. On a later revision, check the saved evidence and
scope before carrying a fact forward. Recheck the affected work when its
evidence or premises change. [Review memory](review-memory.md)
