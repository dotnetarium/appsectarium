namespace Appsectarium;

internal static partial class Program
{
    private const string Help = """
        appsectarium

        appsectarium --catalog PACK.zip COMMAND [ARGS]
        APPSECTARIUM_CATALOG=PACK.zip selects the catalog for a series of commands.

        appsectarium mcp stdio --source-root DIR [--project-run FILE]
        appsectarium setup --agent codex|claude|vscode --source-root DIR [--project-run FILE]
                          [--scope user|project] [--profile-home DIR] [--check | --install-only | --update-pin] [--json]

        appsectarium report (--run DIR [--source-root ROOT] | --project-run FILE) [--responses DIR] [--reviewer NAME] [--allow-partial true|false]
                       [--include-dismissed true|false] [--format json|sarif|markdown|json-sarif] [--output FILE]
        appsectarium report --close-receipt FILE [--format json|sarif|markdown|json-sarif] [--output FILE]
                       [--scope-label TEXT] [--project NAME] [--revision REF] [--sarif-category CATEGORY] [--sarif-run-id ID]

        appsectarium catalog explain RULE_OR_RELATION_ID [--evidence SCAN_JSON]
        appsectarium catalog list [--cwe CWE-ID] [--language LANGUAGE] [--capability CAPABILITY]
        appsectarium catalog info|verify
        appsectarium evaluate prepare|review-prepare [ROOT] [--manifest PATH]
        appsectarium evaluate score|review-score [ROOT] [--manifest PATH] --responses PATH
        appsectarium evaluate memory-prepare|memory-score [ROOT] --manifest PATH [--responses PATH]
        appsectarium benchmark [ROOT] [--manifest PATH] [--include-optional] [--format text|json]
        appsectarium scan [ROOT] [--format text|matches|matches-text|evidence|json|candidates|sarif-candidates] [--include-tests] [--jobs N] [--timings] [--csharp-hops N]
                     [--changed-from REV | --files-from FILE] [--diff-mode full|impact|files]
                     [--target REV] [--merge-base]
        --csharp-hops N follows 2 to 7 C# calls per input (default 3). Also supported by investigate units, evidence, enclosing and funnel.
        Higher limits may increase scan time and review volume. Saved inventories keep their original depth.
        appsectarium state claim --store DIR --stream NAME --inventory DIR --source-root ROOT --attempt-id ID --expected-generation N --operation-key KEY [--retry true]
        appsectarium state record --store DIR --stream NAME --inventory DIR --source-root ROOT --run DIR --generation N --owner TOKEN --operation-key KEY
                             [--supersessions FILE] [--reviewer NAME] [--allow-partial true] [--memory-store FILE | --memory-mode temporary]
        appsectarium state end --store DIR --stream NAME (--repository-key KEY | --inventory DIR --source-root ROOT) --generation N --owner TOKEN --operation-key KEY --status finished|incomplete|cancelled
                          [--memory-store FILE | --memory-mode temporary]
        appsectarium state status|history --store DIR --stream NAME (--repository-key KEY | --inventory DIR)
        appsectarium state claim --project-run FILE --attempt-id ID --expected-generation N --operation-key KEY
        appsectarium state claim --close-receipt FILE [--policy full | --verify-review-ids ID,ID | --fast-review-ids ID,ID] --attempt-id ID --operation-key KEY
        appsectarium state record --project-run FILE --run DIR --claim CLAIM_FILE --operation-key KEY [--continue-with full]
        appsectarium state end --project-run ADMITTED_FILE --claim CLAIM_FILE --status auto|finished|incomplete|cancelled --operation-key KEY [--prepare-fast true]
        appsectarium state plan (--project-run FILE --claim FILE | --store DIR --stream NAME --inventory DIR --source-root ROOT --generation N --owner TOKEN)
                           --input DRAFT --operation-key KEY [--expected-plan-id ID] [--skill-root DIR] [--provider-contract FILE]
        appsectarium state work --project-run FILE --claim CLAIM [--review-ids ID,ID] [--resume-only true] [--assignment ID]
        appsectarium state allocate --project-run FILE --claim CLAIM --work-package FILE --worker LABEL --operation-key KEY [--reserve-calls N]
        appsectarium state release --project-run FILE --claim CLAIM --assignment ID --operation-key KEY
        appsectarium state pending|pending-batch|fact --project-run FILE --claim CLAIM --input FILE --operation-key KEY
        appsectarium state model-checkpoint --project-run FILE --claim CLAIM --input FILE --operation-key KEY
        appsectarium state plan-template (--inventory DIR --source-root ROOT | --project-run FILE) [--policy value|full] [--selection all|policy] [--scope-review-ids FILE]
                                    [--skill-root DIR] [--provider-contract FILE] [--review-orchestration FILE]
        appsectarium state runtime-template --skill-root DIR [--policy value|full] [--provider-contract FILE] [--review-orchestration FILE]
                                       [--research-rounds N] [--research-queries N] [--research-bytes N] [--timeout SECONDS]
        appsectarium memory import-legacy --store FILE --legacy FILE --origin NAME [--legacy-objects FILE]
        appsectarium memory legacy-history --store FILE --origin NAME [--assessment ID]
        appsectarium memory shared-facts --source-root ROOT --inventory DIR [--store FILE] [--input PAGE]
        appsectarium memory knowledge-put --source-root ROOT --inventory DIR --input FILE [--store FILE]
        appsectarium memory knowledge-list --source-root ROOT --inventory DIR [--item ID] [--history true] [--store FILE]
        appsectarium memory knowledge-withdraw --source-root ROOT --inventory DIR --item ID --author NAME --expected-revision ID [--store FILE]
        appsectarium memory location --source-root ROOT --inventory DIR
        appsectarium memory compare --source-root ROOT --inventory DIR --stream STREAM --batch ID [--store FILE]
        appsectarium memory lead-import --source-root ROOT --inventory DIR --sarif FILE [--store FILE]
        appsectarium memory lead-list --source-root ROOT --inventory DIR [--artifact SHA256] [--store FILE]
        appsectarium memory lead-match --project-run FILE --artifact SHA256 [--input FILE [--output NEW_DIR]]
        appsectarium memory detection-feedback --project-run FILE [--input FILE]
        appsectarium memory lead-propose --project-run FILE --artifact SHA256 --origin ID [--threat-model ID] [--packet FILE --input FILE --model ID]
        appsectarium memory model-import --source-root ROOT --inventory DIR --input FILE [--store FILE]
        appsectarium memory model-work --project-run FILE [--model ID] [--history true]
        appsectarium memory model-delta --project-run FILE [--baseline FILE]
        appsectarium memory review-delta (--close-receipt FILE | --project-run FILE --baseline FILE)
        appsectarium memory model-decide --project-run FILE --input FILE
        appsectarium memory case-export --project-run FILE --output ARCHIVE
        appsectarium memory case-restore --project-run FILE --input ARCHIVE
        appsectarium memory case-history --project-run FILE
        appsectarium memory case-open --project-run FILE --output DIR
        appsectarium memory model-list --source-root ROOT --inventory DIR [--model ID [--revision REV]] [--store FILE]
        appsectarium memory prepare --source-root ROOT --inventory DIR --state-store STATE --stream NAME --generation N --owner TOKEN --skill-root DIR
        appsectarium memory reuse --source-root ROOT --inventory DIR --state-store STATE --stream NAME --owner TOKEN --work-package FILE --skill-root DIR --batch ID --operation-key KEY
        appsectarium memory export (--close-receipt FILE [--source-root ROOT] | --source-root ROOT --inventory DIR --stream STREAM --batch ID [--store FILE])
        appsectarium memory retain --source-root ROOT --inventory DIR --state-store DIR --stream STREAM --generation N [--store FILE]
        appsectarium memory assessments --source-root ROOT --inventory DIR --stream STREAM [--store FILE]
        appsectarium memory sync stage --replica FILE --remote URL --publisher-label LABEL --close-receipt FILE [--resolution FILE]
        appsectarium memory sync stage --replica FILE --remote URL --publisher-label LABEL --source-root ROOT --repository-key KEY --inventory DIR --stream NAME --batch ID [--store FILE] [--resolution FILE]
        appsectarium memory sync init|pull|push|status|checkpoint --replica FILE --remote URL --repository-key KEY --source-root ROOT
        appsectarium memory sync context --replica FILE --remote URL --repository-key KEY --source-root ROOT --inventory DIR --stream NAME
        appsectarium memory snapshot --source-root ROOT --inventory DIR [--store FILE] [--base SNAPSHOT]
        appsectarium project prepare ROOT --config FILE --output NEW_DIR [--stream NAME] [--base SNAPSHOT [--base-inventory FINGERPRINT]] [--pull true|false] [--artifact LABEL] [--memory-mode persistent|temporary] [--syntax-cache DIR] [--csharp-hops N] [--all-marker-pages true]
        appsectarium project bind --source-root ROOT --inventory DIR --stream NAME [--store DIR] [--memory-store FILE | --memory-mode temporary]
        appsectarium project resolve --project-run FILE
        appsectarium investigate funnel [ROOT]
        appsectarium investigate evidence [ROOT] [--kind KIND] [--capability NAME] [--language LANG] [--path FILE] [--limit N]
        appsectarium investigate units [ROOT] [--kind KIND] [--capability NAME] [--language LANG] [--path FILE] [--limit N] [--context-lines N]
        appsectarium investigate enclosing [ROOT] --evidence-id ID
        appsectarium investigate structural [ROOT] --language LANG --pattern PATTERN [--path FILE] [--limit N]
        appsectarium investigate outline [ROOT] --path FILE
        appsectarium investigate import-targets [ROOT] --path FILE
        appsectarium investigate export-target [ROOT] --path FILE --name NAME
        appsectarium investigate native-call-sites [ROOT] --callee NAME [--path FILE] [--limit N]
        appsectarium investigate enclosing-at [ROOT] --path FILE --line N
        appsectarium investigate symbol [ROOT] --name NAME [--path FILE | --path-prefix DIR] [--limit N]
        appsectarium investigate references [ROOT] --symbol NAME [--path FILE | --path-prefix DIR] [--limit N] [--summary true|false]
        appsectarium investigate rust-advisories [ROOT] --database DIR [--include-informational true|false] [--output FILE]
        appsectarium investigate provenance [ROOT] [--inventory DIR] [--path-prefix PATH] [--limit N]
        appsectarium investigate paths [ROOT] --name TEXT [--limit N]
        appsectarium investigate imports [ROOT] --name NAME [--limit N]
        appsectarium investigate source [ROOT] --path FILE --start-line N --end-line N

        appsectarium investigate source-review-admit [ROOT] --inventory DIR --input FILE --output NEW_DIR [--source-plan FILE]
        appsectarium investigate source-review-check [ROOT] --inventory DIR --input FILE [--source-plan FILE]
        appsectarium investigate source-review-plan --close-receipt FILE [--include-supporting-source true|false]
        appsectarium investigate source-review-plan [ROOT] --inventory DIR [--review-ids ID,ID] [--include-supporting-source true|false]
        appsectarium investigate review-facts [ROOT] --inventory DIR (--notes INPUT --output FILE | --runtime INPUT --output FILE | --facts FILE) [--contract KEY]
        appsectarium investigate review-inventory [ROOT] --output DIR [--changed-from REF | --files-from FILE] [--diff-mode files|impact|full] [--syntax-cache DIR] [--csharp-hops N] [--all-marker-pages true]
        appsectarium investigate review-inventory [ROOT] --continue-from DIR --marker-page N --output DIR
        appsectarium investigate review-bundles [ROOT] --output DIR [--csharp-hops N] [--max-bytes N] [--max-reviews N] [--max-total-reviews N]
        appsectarium investigate review-bundles [ROOT] --inventory DIR --review-ids ID,ID --output DIR [--claim-proof FILE]
        appsectarium investigate review-bundles --project-run FILE --review-ids ID,ID --output DIR [--claim-proof FILE]
        appsectarium investigate review-jobs|review-tasks [ROOT] [--csharp-hops N] [--context-lines N] [--limit N] [--offset N]
                         [--include-review-material true|false] [--repository-key KEY] [--source-repository-key KEY]
        appsectarium investigate review-ledger --inventory DIR --history RUN_ROOT[,RUN_ROOT] --output FILE
        appsectarium investigate review-inventory-list --inventory DIR [--ledger FILE] [--selection all|value|deferred|full|excluded]
                         [--capability NAME] [--cwe CWE] [--path-prefix PATH] [--contract KEY] [--operand-kind KIND]
                         [--group-by contract|implementation|handoff] [--offset N] [--limit N]
        appsectarium investigate review-card --bundle FILE --review-id ID
        appsectarium investigate review-sweep --bundle FILE
        appsectarium investigate review-bundle-list --bundle FILE
        appsectarium investigate review-bundle-finalize --bundle FILE --draft FILE --journal-dir DIR --source-root ROOT --output FILE
        appsectarium investigate review-bundle-summary --run DIR [--responses DIR] [--source-root ROOT] [--allow-partial true|false]
        appsectarium investigate review-bundle-triage --bundle FILE --responses FILE [--source-root ROOT] [--summary true|false]
        appsectarium investigate review-response-schema --bundle FILE [--output FILE]
        appsectarium investigate review-bundle-diff --before DIR --after DIR

        Source queries accept --journal FILE.
        scan --format evidence emits C#, Razor, Web Forms, Go, Java, JavaScript, TypeScript, TSX, Ruby and C/C++ observations, bounded paths and per-file coverage.
        """;
}
