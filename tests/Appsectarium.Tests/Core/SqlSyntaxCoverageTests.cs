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
}
