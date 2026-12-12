using System.Text.Json.Nodes;

namespace Appsectarium;

internal static partial class ReviewBundles
{
    // These questions belong to the inventory snapshot. Closing a caller operand cannot answer them.
    private static JsonObject? SqlAssessment(JsonNode scan)
    {
        var coverage = scan["coverage"]!;
        var syntax = coverage["sql_syntax"];
        var tsql = coverage["tsql_syntax"];
        int queries = 0, procedures = 0, fixedNames = 0, separate = 0, matched = 0, choices = 0;
        foreach (var e in Objects(scan["evidence"]))
        {
            if (Str(e["capability"]) != "database_query" || !Words(e, "cwe_candidates").Contains("CWE-89") ||
                Str(e["kind"]) != "sink") continue;
            queries++;
            if (Tagged(e, "query-role:stored-procedure-name")) procedures++;
            if (Tagged(e, "query-bindings:separate")) separate++;
            foreach (var f in Objects(e["context"]?["operand_facts"]))
            {
                if (Str(f["kind"]) != "query_structure") continue;
                if (Words(f, "remaining_checks").SequenceEqual([CsharpDocument.FixedProcedureProof])) fixedNames++;
                if (Str(f["value"]) == CsharpDocument.MatchedSqlNames) matched++;
                if (Str(f["value"]) == CsharpDocument.FixedSqlChoices) choices++;
            }
        }
        if (queries == 0 && tsql == null && syntax == null) return null;
        var checks = new JsonObject();
        void Check(string id, string question) => checks[id] = new JsonObject
        {
            ["question"] = question, ["evidence_recorded"] = false
        };
        if (procedures > 0 || Num(syntax?["routine_declarations"]) > 0 || Num(syntax?["call_statements"]) > 0 ||
            Num(tsql?["named_calls"]) > 0 || Num(tsql?["variable_calls"]) > 0 || Num(syntax?["possible_implicit_calls"]) > 0)
            Check("sql:procedure_body", "Confirm the deployed routine definition and its internal statement construction independently of the caller.");
        Check("sql:value_binding", "Confirm provider binding of data values at each execution boundary, including inside routines.");
        Check("sql:identifier_mapping", "Confirm that each table, column, order or procedure choice comes from an approved application mapping.");
        Check("sql:stored_data", "Account for writers, storage, retrieval and how the retrieved values are used later. Record any missing connection.");
        Check("sql:permissions", "Confirm the effective database principal, grants and execution context against the required access policy.");
        return new()
        {
            ["observed"] = new JsonObject
            {
                ["query_sites"] = queries, ["procedure_calls"] = procedures, ["fixed_procedure_names"] = fixedNames,
                ["separate_value_arguments"] = separate, ["dapper_placeholder_name_matches"] = matched,
                ["fixed_identifier_choices"] = choices
            },
            ["open_checks"] = checks
        };
    }
}
