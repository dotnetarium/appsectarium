using System.Text.Json.Nodes;
using Appsectarium.Testing;

namespace Appsectarium.Core.Tests;

public sealed class SqlSyntaxCoverageTests
{
    [Fact]
    public void ExecutionSyntaxIsCountedIndependentlyOfFindingsAndProcedureNameClosures()
    {
        using var repo = new TestRepository();
        using var artifacts = new TestRepository();
        repo.Write("Catalog.cs", """
            using Dapper;
            using System.Data;
            class Catalog {
                void Read(IDbConnection db) => db.Query("dbo.Titles", commandType: CommandType.StoredProcedure);
            }
            """);
        repo.Write("Database/Titles.SQL", """
            CREATE OR ALTER PROCEDURE dbo.Titles AS
            BEGIN
              -- EXECUTE ignored
              /* EXEC(@ignored) /* EXEC dbo.ignored */ still ignored */
              SELECT N'it''s EXEC dbo.ignored', [escaped]] EXEC(@ignored)], "EXECUTE ignored";
              EXEC dbo.ListTitles;
              execute @status = [dbo].[Catalog];
              EXECUTE @proc;
              EXEC /* comment */ (N'SELECT 1');
              EXEC @status = [sys].[sp_executesql] N'SELECT 2';
              EXECUTE sp_executesql N'SELECT 3';
              EXECUTE AS CALLER;
              GRANT EXECUTE ON dbo.Titles TO Reader;
            END
            """);
        var scan = repo.Scan();
        Assert.True(JsonNode.DeepEquals(scan, repo.Scan(workers: 4)));
        var syntax = scan["coverage"]!["tsql_syntax"]!;
        Assert.Equal(1, (int)syntax["files_read"]!);
        Assert.Equal(1, (int)scan["coverage"]!["sql_syntax"]!["routine_declarations"]!);
        Assert.Equal(2, (int)syntax["named_calls"]!);
        Assert.Equal(1, (int)syntax["variable_calls"]!);
        Assert.Equal(1, (int)syntax["parenthesized_batches"]!);
        Assert.Equal(2, (int)syntax["sp_executesql_calls"]!);
        Assert.Equal(0, (int)syntax["unclassified_exec"]!);
        Assert.Equal(0, (int)syntax["incomplete_files"]!);
        Assert.Null(scan["security_paths"]);
        string directory = Path.Combine(artifacts.Root, "inventory");
        ReviewBundles.CreateInventory(repo.Root, directory, false, null, null, null, out _);
        var overview = JsonNode.Parse(File.ReadAllText(Path.Combine(directory, "overview.json")))!;
        Assert.True(JsonNode.DeepEquals(syntax, overview["tsql_syntax"]));
        Assert.Equal(1, (int)overview["deterministic_operand_closures"]!);
        Assert.Equal(0, (int)overview["review_count"]!);
        Assert.Empty(ReviewBundles.InventoryList(directory, new(Selection: "comprehensive"))["entries"]!.AsArray());
    }

    [Fact]
    public void OnlyDecodedCharactersFromTheCurrentFileAreCounted()
    {
        using var repo = new TestRepository();
        repo.Write("A.sql", "SELECT '📚'; EXEC dbo.ListTitles;");
        repo.Write("B.sql", "SELECT '本';");
        repo.Write("C.sql", "");
        var syntax = repo.Scan()["coverage"]!["tsql_syntax"]!;
        Assert.Equal(3, (int)syntax["files_read"]!);
        Assert.Equal(1, (int)syntax["named_calls"]!);
        Assert.Equal(0, (int)syntax["incomplete_files"]!);
    }

    [Fact]
    public void ScopeAndIncompleteReadsAreExplicit()
    {
        using var repo = new TestRepository();
        repo.Write("tests/Example.sql", "EXEC example;");
        Assert.Null(repo.Scan()["coverage"]!["tsql_syntax"]);
        repo.Write("First.sql", "exec dbo.First; /* unfinished");
        repo.Write("Second.sql", "exec dbo.Second 'unfinished");
        repo.Write("Binary.sql", "invalid\0content");
        var syntax = repo.Scan()["coverage"]!["tsql_syntax"]!;
        Assert.Equal(2, (int)syntax["files_read"]!);
        Assert.Equal(1, (int)syntax["files_skipped"]!);
        Assert.Equal(2, (int)syntax["incomplete_files"]!);
        Assert.Equal(2, (int)syntax["named_calls"]!);
        Assert.Equal(3, (int)repo.Scan(includeTests: true)["coverage"]!["tsql_syntax"]!["named_calls"]!);
        var changed = repo.Scan(repo.Changes("files", new ChangedFile("First.sql", "modified")));
        Assert.Equal(1, (int)changed["coverage"]!["tsql_syntax"]!["files_read"]!);
    }

    [Fact]
    public void CrossDialectStatementsAndAmbiguousFormsDoNotInflateSqlServerCallCounts()
    {
        using var repo = new TestRepository();
        repo.Write("one.oracle.sql", "BEGIN EXECUTE IMMEDIATE 'SELECT 1 FROM dual' INTO n; END;");
        repo.Write("two.sql", """
            CREATE OR REPLACE FUNCTION display_title() RETURNS void AS $body$
            BEGIN
              EXECUTE statement_text USING title;
              PERFORM 'EXEC dbo.quoted';
            END;
            $body$ LANGUAGE plpgsql;
            SELECT $$EXEC dbo.quoted$$;
            """);
        repo.Write("three.sql", "PREPARE stmt FROM @source; EXECUTE stmt USING @title;");
        repo.Write("four.sql", "EXECUTE query_text USING title; EXECUTE unqualified; CALL catalog();");
        repo.Write("five.sql", "dbo.ListTitles;");
        repo.Write("six.pgsql.sql", "EXECUTE prepared_statement(1);");
        repo.Write("seven.sql", "EXECUTE IMMEDIATE 'SELECT 1';");
        var scan = repo.Scan();
        Assert.True(JsonNode.DeepEquals(scan, repo.Scan(workers: 4)));
        var coverage = scan["coverage"]!;
        var syntax = coverage["sql_syntax"]!;
        Assert.Equal(2, (int)syntax["execute_immediate"]!);
        Assert.Equal(3, (int)syntax["execute_using"]!);
        Assert.Equal(1, (int)syntax["prepare_from"]!);
        Assert.Equal(1, (int)syntax["call_statements"]!);
        Assert.Equal(1, (int)syntax["possible_implicit_calls"]!);
        Assert.Equal(1, (int)syntax["ambiguous_execute"]!);
        Assert.Equal(1, (int)syntax["unsupported_forms"]!);
        Assert.Equal(1, (int)syntax["routine_declarations"]!);
        Assert.Equal(2, (int)syntax["postgresql_files"]!);
        Assert.Equal(1, (int)syntax["mysql_files"]!);
        Assert.Equal(1, (int)syntax["oracle_files"]!);
        Assert.Equal(3, (int)syntax["undetermined_files"]!);
        Assert.Equal(0, (int)coverage["tsql_syntax"]!["named_calls"]!);
        Assert.Empty(scan["evidence"]!.AsArray());
    }

    [Fact]
    public void ConflictingDialectCluesAndOpaqueRoutineBodiesAreExplicit()
    {
        using var repo = new TestRepository();
        repo.Write("Catalog.pgsql.sql", "EXEC dbo.ListTitles;");
        repo.Write("Display.sql", "CREATE FUNCTION display() RETURNS text AS $$ EXEC ignored; $$ LANGUAGE sql;");
        repo.Write("Malformed.sql", "CREATE FUNCTION display() RETURNS text AS $1$ LANGUAGE plpgsql;");
        repo.Write("Partial.sql", "CREATE FUNCTION display() RETURNS text AS $tag$");
        var coverage = repo.Scan()["coverage"]!;
        Assert.Equal(1, (int)coverage["sql_syntax"]!["mixed_files"]!);
        Assert.Equal(3, (int)coverage["sql_syntax"]!["unsupported_forms"]!);
        Assert.Equal(1, (int)coverage["tsql_syntax"]!["incomplete_files"]!);
        Assert.Equal(0, (int)coverage["tsql_syntax"]!["named_calls"]!);
    }

    [Fact]
    public void ProcedureBodyAndRuntimeChecksSurviveClosedSelectorsAndBindNotesToTheSnapshot()
    {
        using var repo = new TestRepository();
        using var artifacts = new TestRepository();
        repo.Write("Catalog.cs", """
            using Dapper;
            using System.Data;
            class Catalog {
                void Read(IDbConnection db) => db.Query("dbo.Titles", commandType: CommandType.StoredProcedure);
            }
            """);
        repo.Write("Library.sql", "CREATE PROCEDURE dbo.Titles AS SELECT 1;");
        string dir = Path.Combine(artifacts.Root, "inventory");
        ReviewBundles.CreateInventory(repo.Root, dir, false, null, null, null, out _);
        var overview = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "overview.json")))!;
        Assert.Equal(0, (int)overview["review_count"]!);
        Assert.Equal(1, (int)overview["sql_assessment"]!["observed"]!["fixed_procedure_names"]!);
        var checks = overview["sql_assessment"]!["open_checks"]!.AsObject();
        Assert.Equal(5, checks.Count);
        Assert.All(checks, check => Assert.False((bool)check.Value!["evidence_recorded"]!));
        string notes = artifacts.Write("notes.json", """
            {"facts":[{"contract":"sql:procedure_body","statement":"The source declares the Titles routine.",
              "citations":[{"path":"Library.sql","start_line":1,"end_line":1}],
              "remaining_checks":["Confirm deployment identity."]}]}
            """);
        string saved = Path.Combine(artifacts.Root, "facts.json");
        ReviewBundles.ReviewFacts(dir, repo.Root, notes, null, saved, null);
        var result = ReviewBundles.ReviewFacts(dir, repo.Root, null, saved, null, null);
        var open = result["sql_assessment"]!["open_checks"]!;
        Assert.True((bool)open["sql:procedure_body"]!["evidence_recorded"]!);
        foreach (string key in new[] { "value_binding", "identifier_mapping", "stored_data", "permissions" })
            Assert.False((bool)open["sql:" + key]!["evidence_recorded"]!);
        var filtered = ReviewBundles.ReviewFacts(dir, repo.Root, null, saved, null, "sql:procedure_body");
        Assert.Single(filtered["sql_assessment"]!["open_checks"]!.AsObject());
        repo.Write("Library.sql", "CREATE PROCEDURE dbo.Titles AS SELECT 2;");
        Assert.Throws<InvalidDataException>(() => ReviewBundles.ReviewFacts(dir, repo.Root, null, saved, null, null));
    }

    [Fact]
    public void BindingEvidenceAndIdentifierChoicesAreNarrowAndIndependent()
    {
        using var repo = new TestRepository();
        using var artifacts = new TestRepository();
        repo.Write("Catalog.cs", """
            using Dapper;
            using System.Data;
            class Catalog {
                void Read(IDbConnection db, string name, bool first, int id) {
                    db.Query("SELECT title FROM Books WHERE Id=@id AND Name=@title", new { id, title = name });
                    db.Query(new CommandDefinition("SELECT @id /* @ignored */", new { id }));
                    db.Query("SELECT '@id'", new { id });
                    db.Query("SELECT @other", new { id });
                    db.Query("SELECT @id", null);
                    db.Query("SELECT @id WHERE Name=@missing", new { id });
                    db.Query("SELECT @id", new { id }, commandType: CommandType.StoredProcedure);
                    var column = first ? "Title" : "Subtitle";
                    db.Query($"SELECT {column} FROM Books");
                    db.Query($"SELECT {name} FROM Books");
                    var sort = id switch { 1 => "Title", 2 => "Year", _ => throw new System.Exception() };
                    db.Query("SELECT Title FROM Books ORDER BY " + sort);
                    var other = id switch { 1 => "Title", _ => name };
                    db.Query("SELECT Title FROM Books ORDER BY " + other);
                    db.Execute(first ? "Books" : "Titles", commandType: CommandType.StoredProcedure);
                }
            }
            """);
        string dir = Path.Combine(artifacts.Root, "inventory");
        ReviewBundles.CreateInventory(repo.Root, dir, false, null, null, null, out _);
        var overview = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "overview.json")))!;
        var observed = overview["sql_assessment"]!["observed"]!;
        Assert.Equal(2, (int)observed["dapper_placeholder_name_matches"]!);
        Assert.Equal(6, (int)observed["separate_value_arguments"]!);
        Assert.Equal(3, (int)observed["fixed_identifier_choices"]!);
        var active = ReviewBundles.InventoryList(dir, new(Selection: "value"))["entries"]!.AsArray();
        Assert.Contains(active, row => row!["operand_facts"]?.AsArray().Any(f => (string?)f!["value"] == CsharpDocument.FixedSqlChoices) == true);
        Assert.False((bool)overview["sql_assessment"]!["open_checks"]!["sql:value_binding"]!["evidence_recorded"]!);
    }
}
