using System.Text.Json.Nodes;
using Appsectarium.Testing;

namespace Appsectarium.Dotnet.Tests;

public sealed class CsharpSqlReviewTests
{
    [Fact]
    public void FixedStatementsAcrossAdoNetAndDapperKeepAnAuditableProof()
    {
        using var source = new TestRepository();
        using var artifacts = new TestRepository();
        source.Write("Catalog.cs", """"
            using System.Data;
            using System.Data.SqlClient;
            using System.Text;
            using Dapper;

            class Catalog
            {
                private readonly string Suffix = " from books";
                private string Select(bool unused) => "select other";
                private string Select() => "select title" + this.Suffix;
                void Alternatives(bool titles, string label, SqlCommand command, IDbConnection db)
                {
                    string sql = titles ? Select() : "select title from journals";
                    command.CommandText = sql;
                    db.Query(sql: "select title from books where title = @label", param: new { label });
                    var definition = new CommandDefinition(Select(), parameters: new { label });
                    db.Query(command: definition);
                }
                void FromBuilder(bool order)
                {
                    var text = new StringBuilder("select ");
                    text.Append("title").Append(" from books");
                    if (order) text.Append(" order by title");
                    _ = new SqlCommand(text.ToString());
                    _ = new SqlCommand("""
                        select title from books
                        """);
                    const string column = "title";
                    _ = new SqlCommand($"select {column} from books");
                    _ = new SqlCommand(order switch { true => "select title from books", false => "select title from journals" });
                }
            }
            """");

        var sql = source.Evidence().Evidence.OfType<DotnetEvidence>().Where(e => e.Capability == "database_query").ToArray();
        Assert.Equal(7, sql.Length);
        Assert.All(sql, e => Assert.Contains(e.Context.OperandFacts!, f => f.RemainingChecks.SequenceEqual([CsharpDocument.FixedSqlTextProof]) &&
            f.Location == e.Captures!["query"].Location && f.Value == e.Captures["query"].Text));
        var inventory = new SqlInventory(source, artifacts);
        Assert.Empty(inventory.List("comprehensive")["entries"]!.AsArray());
        var audit = JsonNode.Parse(File.ReadAllText(Path.Combine(inventory.Directory, "inventory.json")))!["admission_audit"]!;
        Assert.Equal(7, audit["closed_operands"]!.AsArray().Count);
    }

    [Fact]
    public void ComprehensiveGroupsUnresolvedQueriesAndPreservesTheirIndividualAnchors()
    {
        using var source = new TestRepository();
        using var artifacts = new TestRepository();
        source.Write("Catalog.cs", """
            using System;
            using System.Data.SqlClient;
            using Microsoft.AspNetCore.Mvc;
            class Catalog : Controller
            {
                [HttpGet]
                public void Browse([FromQuery] string query, Func<string> provider)
                {
                    _ = new SqlCommand(query);
                    string statement = provider();
                    _ = new SqlCommand(statement);
                    _ = new SqlCommand(statement);
                }
            }
            """);
        var inventory = new SqlInventory(source, artifacts);
        var value = Assert.Single(inventory.List("value")["entries"]!.AsArray())!;
        Assert.Equal("path", (string?)value["review_kind"]);
        var deferred = inventory.List("deferred")["entries"]!.AsArray();
        Assert.Equal(2, deferred.Count);
        Assert.All(deferred, row => Assert.Equal("sdk_query_operand_research", (string?)row?["value_hint"]?["reason"]));
        var ids = deferred.Select(row => (string)row!["review_id"]!).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(2, ids.Count);
        var group = Assert.Single(inventory.List("deferred", "contract")["groups"]!.AsArray())!;
        Assert.Equal("bound_producer", (string?)group["kind"]);
        Assert.True(ids.SetEquals(group["review_ids"]!.AsArray().Select(row => (string)row!)));
        var planned = inventory.Plan("comprehensive")["selected_review_ids"]!.AsArray();
        Assert.True(ids.Append((string)value["review_id"]!).ToHashSet().SetEquals(planned.Select(row => (string)row!)));
        var packets = source.Reviews()["observation_reviews"]!.AsArray().Where(e => ids.Contains((string)e!["id"]!)).ToArray();
        Assert.Equal(2, packets.Length);
        Assert.All(packets, packet => Assert.Contains(packet!["facts"]!.AsArray(), fact => (string?)fact?["role"] == "query_producer_context"));
    }

    [Fact]
    public void AssignmentsRefAliasesAndUnknownHelpersBlockFixedSqlProof()
    {
        using var source = new TestRepository();
        using var artifacts = new TestRepository();
        source.Write("Catalog.cs", """
            using System;
            using System.Data.SqlClient;
            using System.Text;
            class Catalog
            {
                private readonly string Template = "select title from books";
                protected virtual string Projection() => "title";
                void Reassigned(Func<string> source, bool more)
                {
                    string sql = "select title from books";
                    do { _ = new SqlCommand(sql); sql = source(); } while (more);
                }
                void Escaped(ref string external)
                {
                    string sql = "select title from books";
                    ref string alias = ref sql;
                    alias = external;
                    _ = new SqlCommand(sql);
                }
                void Virtual() => _ = new SqlCommand("select " + Projection() + " from books");
                void Pattern(object input)
                {
                    if (input is string Template) _ = new SqlCommand(Template);
                }
                void Builder(Func<string> source)
                {
                    var sql = new StringBuilder("select ");
                    sql.Append(source());
                    _ = new SqlCommand(sql.ToString());
                }
                void Append(SqlCommand command) => command.CommandText += " order by title";
            }
            """);
        var inventory = new SqlInventory(source, artifacts);
        var deferred = inventory.List("deferred")["entries"]!.AsArray();
        Assert.Equal(["Append", "Builder", "Escaped", "Pattern", "Reassigned", "Virtual"],
            deferred.Select(entry => (string)entry!["symbol"]!).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void FixedProcedureNamesCloseOnlyTheSelectorAcrossDapperAndAdoNet()
    {
        using var source = new TestRepository();
        using var artifacts = new TestRepository();
        source.Write("Catalog.cs", """
            using Dapper;
            using System.Data;
            using System.Data.SqlClient;
            class Catalog
            {
                void DapperCalls(IDbConnection db, string label)
                {
                    db.Query("Books", param: new { label }, commandType: CommandType.StoredProcedure);
                    db.Query(commandType: System.Data.CommandType.StoredProcedure, sql: "Books");
                    db.Query<int>("Books", null, null, true, null, global::System.Data.CommandType.StoredProcedure);
                    db.QueryAsync("Books", null, null, null, CommandType.StoredProcedure);
                    db.Execute("Books", null, null, null, CommandType.StoredProcedure);
                    db.Query(new CommandDefinition("Books", commandType: CommandType.StoredProcedure));
                    var definition = new CommandDefinition("Books", new { label }, null, null, CommandType.StoredProcedure);
                    db.Query(command: definition);
                }
                void AdoCalls(SqlCommand command)
                {
                    _ = new SqlCommand("Books") { CommandType = CommandType.StoredProcedure };
                    _ = new SqlCommand { CommandType = System.Data.CommandType.StoredProcedure, CommandText = "Books" };
                    command.CommandType = CommandType.StoredProcedure;
                    command.CommandText = "Books";
                    var other = new SqlCommand("Books");
                    other.CommandType = CommandType.StoredProcedure;
                    var initialized = new SqlCommand { CommandType = CommandType.StoredProcedure };
                    // This comment does not change the command.
                    initialized.CommandText = "Books";
                }
            }
            """);
        var queries = source.Evidence().Evidence.OfType<DotnetEvidence>().Where(e => e.Capability == "database_query").ToArray();
        Assert.Equal(12, queries.Length);
        Assert.All(queries, e =>
        {
            Assert.Contains("query-role:stored-procedure-name", e.Tags);
            Assert.Equal("\"Books\"", e.Captures!["query"].Text);
            Assert.DoesNotContain(e.Context.OperandFacts ?? [], f => f.Value == "command_definition_constructor");
        });
        Assert.Equal(2, queries.Count(e => e.Captures!.GetValueOrDefault("query_values")?.Text == "new { label }"));
        var inventory = new SqlInventory(source, artifacts);
        Assert.Empty(inventory.List("value")["entries"]!.AsArray());
        Assert.Empty(inventory.List("deferred")["entries"]!.AsArray());
        Assert.Empty(inventory.Plan("comprehensive")["selected_review_ids"]!.AsArray());
        var closed = inventory.Closed();
        Assert.Equal(queries.Length, closed.Count);
        Assert.All(closed, row =>
        {
            var query = Assert.Single(queries, q => q.Id == (string?)row!["evidence_id"]);
            var fact = Assert.Single(query.Context.OperandFacts!, f => f.RemainingChecks.SequenceEqual([CsharpDocument.FixedProcedureProof]));
            Assert.Equal(query.Captures!["query"].Location, fact.Location);
            Assert.Equal(query.Captures["query"].Text, fact.Value);
            Assert.Equal(CsharpDocument.FixedProcedureProof, (string?)row!["operand_fact"]!["remaining_checks"]![0]);
        });
    }

    [Fact]
    public void ProcedureSelectionRequiresOneStableName()
    {
        using var source = new TestRepository();
        using var artifacts = new TestRepository();
        source.Write("Catalog.cs", """
            using Dapper;
            using System.Data;
            class Catalog
            {
                private readonly string prefix = "dbo.";
                void Fixed(IDbConnection db)
                {
                    const string title = "Books";
                    db.Query(title, commandType: CommandType.StoredProcedure);
                    db.Execute(prefix + title, commandType: CommandType.StoredProcedure);
                    db.Query($"{prefix}Books", commandType: CommandType.StoredProcedure);
                }
                void Reassigned(IDbConnection db, string other)
                {
                    var name = "Books";
                    name = other;
                    db.Execute(name, commandType: CommandType.StoredProcedure);
                }
                void Choice(IDbConnection db, bool first) =>
                    db.Execute(first ? "Books" : "Titles", commandType: CommandType.StoredProcedure);
                void Indirect(IDbConnection db, bool first)
                {
                    var name = first ? "Books" : "Titles";
                    db.Query($"dbo.{name}", commandType: CommandType.StoredProcedure);
                }
            }
            """);
        var inventory = new SqlInventory(source, artifacts);
        Assert.Equal(3, inventory.Closed().Count);
        Assert.Equal(["Choice", "Indirect", "Reassigned"], inventory.List("value")["entries"]!.AsArray()
            .Select(entry => (string)entry!["symbol"]!).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void AmbiguousModesAndChangingSelectorsRemainActiveAndUnrelatedTextIsIgnored()
    {
        using var source = new TestRepository();
        using var artifacts = new TestRepository();
        source.Write("Catalog.cs", """
            using Dapper;
            using System.Data;
            using System.Data.SqlClient;
            class Catalog
            {
                void Unknown(IDbConnection db, CommandType mode)
                {
                    db.Query("Books", commandType: mode);
                    db.Query(new CommandDefinition("Books", commandType: mode));
                    _ = new SqlCommand("Books") { CommandType = mode };
                }
                void Reused(SqlCommand cmd)
                {
                    cmd.CommandType = CommandType.Text;
                    cmd.CommandText = "select 1";
                    cmd.CommandType = CommandType.StoredProcedure;
                    cmd.CommandText = "Books";
                }
                void Reassigned(SqlCommand other)
                {
                    var cmd = new SqlCommand { CommandType = CommandType.StoredProcedure };
                    cmd = other;
                    cmd.CommandText = "Books";
                }
                private SqlCommand command = new SqlCommand();
                void Shadowed(SqlCommand command)
                {
                    this.command.CommandType = CommandType.StoredProcedure;
                    command.CommandText = "Books";
                }
                void Branch(SqlCommand cmd, bool condition)
                {
                    if (condition) cmd.CommandType = CommandType.StoredProcedure;
                    cmd.CommandText = "Books";
                }
                void Dynamic(IDbConnection db, string name, SqlCommand cmd)
                {
                    db.Query(name, commandType: CommandType.StoredProcedure);
                    db.Execute($"{name}.Books", commandType: CommandType.StoredProcedure);
                    cmd.CommandType = CommandType.StoredProcedure;
                    cmd.CommandText += "Books";
                }
                void Text(IDbConnection db)
                {
                    db.Query("select 'commandType:CommandType.StoredProcedure'");
                    db.Execute("select 1", commandType: System.Data.CommandType.Text);
                    db.Query("select 1", new { commandType = CommandType.StoredProcedure });
                }
            }
            """);
        var inventory = new SqlInventory(source, artifacts);
        var active = inventory.List("value")["entries"]!.AsArray();
        Assert.Equal(["Branch", "Dynamic", "Dynamic", "Dynamic", "Reassigned", "Reused", "Reused", "Shadowed",
            "Unknown", "Unknown", "Unknown"],
            active.Select(entry => (string)entry!["symbol"]!).Order(StringComparer.Ordinal));
        Assert.Empty(inventory.List("deferred")["entries"]!.AsArray());
        var queries = source.Evidence().Evidence.OfType<DotnetEvidence>().Where(e => e.Capability == "database_query").ToArray();
        Assert.Equal(8, queries.Count(e => e.Tags.Contains(CsharpDocument.UnknownModeTag)));
        Assert.Equal(3, queries.Count(e => e.Tags.Contains("query-role:sql-text")));
    }

    [Fact]
    public void NearbyProcedureClosurePreservesTheLinkedQuery()
    {
        using var source = new TestRepository();
        using var artifacts = new TestRepository();
        source.Write("Catalog.cs", """
            using System.Data;
            using System.Data.SqlClient;
            using Microsoft.AspNetCore.Mvc;
            class Catalog : Controller
            {
                [HttpGet]
                public void Browse([FromQuery] string query)
                {
                    _ = new SqlCommand(query);
                    _ = new SqlCommand("Books") { CommandType = CommandType.StoredProcedure };
                }
            }
            """);
        var inventory = new SqlInventory(source, artifacts);
        Assert.Equal("path", (string?)Assert.Single(inventory.List("value")["entries"]!.AsArray())?["review_kind"]);
        Assert.Empty(inventory.List("deferred")["entries"]!.AsArray());
        Assert.Single(inventory.List("comprehensive")["entries"]!.AsArray());
        Assert.Single(inventory.Closed());
    }

    private sealed class SqlInventory
    {
        private readonly string root;
        public string Directory { get; }

        public SqlInventory(TestRepository source, TestRepository artifacts)
        {
            root = source.Root;
            Directory = Path.Combine(artifacts.Root, "inventory");
            ReviewBundles.CreateInventory(root, Directory, false, null, null, null, out _);
        }

        public JsonArray Closed() => JsonNode.Parse(File.ReadAllText(Path.Combine(Directory, "inventory.json")))!
            ["admission_audit"]!["closed_operands"]!.AsArray();

        public JsonObject List(string selection, string? grouping = null)
        {
            return ReviewBundles.InventoryList(Directory, new(Selection: selection, Grouping: grouping, Cwe: "CWE-89"));
        }

        public JsonObject Plan(string policy) => ReviewBundles.StateTemplate("state-plan-template", new()
        {
            ["--source-root"] = root, ["--inventory"] = Directory, ["--policy"] = policy, ["--selection"] = "policy"
        });
    }
}
