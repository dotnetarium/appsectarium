using System.Text.Json.Nodes;
using Appsectarium.Testing;

namespace Appsectarium.Java.Tests;

public sealed class JavaFixedSqlTests
{
    [Fact]
    public void RepositoryQueryProofClosesOnlyFixedAndCompletelyBoundDeclarations()
    {
        using var source = new TestRepository();
        using var artifacts = new TestRepository();
        source.Write("Books.java", """"
            import org.springframework.data.jpa.repository.Query;
            import org.springframework.data.repository.query.Param;
            import org.springframework.data.domain.Sort;
            interface Books {
                String SELECT = "select title from books";

                @Query(value = SELECT + " where title = :title or summary = :title", nativeQuery = true)
                Object bound(@Param("title") String title);

                @Query("""
                    select title from books
                    -- :ignored
                    where title = 'A:?' /* :also_ignored */
                    """)
                Object parameterless();

                @Query("select title from books where title = :title and color = :color")
                Object partial(@Param("title") String title);

                @Query("select title from books where title = :title")
                Object duplicate(@Param("title") String title, @Param("title") String copy);

                @Query("select title from books where title = ':title'")
                Object unbound(@Param("title") String title);

                @Query("select title from books where title = ?1")
                Object positional(String title);

                @Query("select title from #{#entityName}")
                Object expression();

                @Query(value = SELECT, countQuery = "select count(*) from books")
                Object additionalQuery();

                @Query(queryRewriter = CustomRewriter.class, value = SELECT)
                Object rewritten();

                @Query(ExternalText.SELECT)
                Object externalText();

                @Query("select title from books where title = :title")
                Object sorted(@Param("title") Sort sort);

                @Query("select title from books where title = 'unfinished")
                Object unfinished();
            }
            """");

        var evidence = source.Evidence().Evidence.OfType<JavaEvidence>().ToArray();
        var declarations = evidence.Where(item => item.RuleId == JavaDocument.RepositoryQueryRule).ToArray();
        Assert.Equal(12, declarations.Length);
        var proved = declarations.Where(item => item.Context.OperandFacts?.Any(
            fact => fact.RemainingChecks.SequenceEqual([JavaDocument.FixedRepositoryQueryProof])) == true).ToArray();
        Assert.Equal(["bound", "parameterless"], proved.Select(item => item.EnclosingSymbol));
        Assert.All(proved, item =>
        {
            Assert.Equal("sensitive_operation", item.Kind);
            Assert.Contains(item.Context.OperandFacts!, fact => fact.Kind == "query_structure" &&
                fact.Value == item.Captures!["query"].Text && fact.Location == item.Captures["query"].Location);
        });
        Assert.Contains(proved[0].Context.OperandFacts!, fact => fact.Role == "parameters" &&
            fact.Location.Path == "Books.java" && fact.Value.Contains("@Param"));
        Assert.Contains(proved[1].Context.OperandFacts!, fact => fact.Kind == "semantic_definition" &&
            fact.Value == "select title from books\n-- :ignored\nwhere title = 'A:?' /* :also_ignored */\n");
        Assert.Contains(evidence, item => item.RuleId == "java-spring-data-named-parameter-control" && item.EnclosingSymbol == "partial");

        string inventory = Path.Combine(artifacts.Root, "inventory");
        ReviewBundles.CreateInventory(source.Root, inventory, false, null, null, null, out _);
        foreach (string selection in new[] { "value", "comprehensive" })
        {
            var reviews = ReviewBundles.InventoryList(inventory, new(Selection: selection))["entries"]!.AsArray();
            Assert.Equal(
                ["additionalQuery", "duplicate", "expression", "externalText", "partial", "positional", "rewritten", "sorted", "unbound", "unfinished"],
                reviews.Select(item => (string)item!["symbol"]!).Order(StringComparer.Ordinal));
        }
        var audit = JsonNode.Parse(File.ReadAllText(Path.Combine(inventory, "inventory.json")))!
            ["admission_audit"]!["closed_operands"]!.AsArray();
        Assert.Equal(proved.Select(item => item.Id).Order(StringComparer.Ordinal),
            audit.Select(row => (string)row!["evidence_id"]!).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void JdbcPatternsAreBoundOnlyWhereTheTypeCheckHolds()
    {
        using var source = new TestRepository();
        source.Write("Migration.java", """
            package catalog;
            import java.sql.Statement;
            import liquibase.database.jvm.JdbcConnection;
            import org.springframework.jdbc.core.JdbcTemplate;
            class Migration {
                static final String QUERY = "select title from books";
                Local.Db db;
                void guarded(Object connection) throws Exception {
                    if (!(connection instanceof JdbcConnection db)) {
                        db.prepareStatement("custom operation");
                        throw new IllegalArgumentException();
                    }
                    db.prepareStatement(QUERY);
                }
                void conditional(Object connection, String query) throws Exception {
                    if (connection instanceof Statement statement) statement.executeQuery(query);
                }
                void custom(Object connection) {
                    if (connection instanceof Local.Db local) local.prepareStatement("custom operation");
                }
                void template(JdbcTemplate jdbc, String query) {
                    jdbc.update(connection -> connection.prepareStatement(query), keyHolder);
                }
                static class Local {
                    interface Db { void prepareStatement(String query); }
                }
            }
            """);

        var evidence = source.Evidence().Evidence.OfType<JavaEvidence>().ToArray();
        var queries = evidence.Where(e => e.RuleId == "java-database-query").ToArray();
        Assert.Equal(3, queries.Length);
        Assert.Contains(Assert.Single(queries, e => e.EnclosingSymbol == "guarded").Context.OperandFacts!,
            fact => fact.RemainingChecks.Contains(JavaDocument.FixedSqlTextProof));
        Assert.Equal("query", Assert.Single(queries, e => e.EnclosingSymbol == "conditional").Captures!["query"].Text);
        Assert.Equal("query", Assert.Single(queries, e => e.EnclosingSymbol == "template").Captures!["query"].Text);
        Assert.DoesNotContain(evidence, item => item.RuleId == "java-typed-persistence-query");
    }

    [Fact]
    public void FixedTextStaysInEvidenceWithoutSchedulingASqlReview()
    {
        using var source = new TestRepository();
        using var artifacts = new TestRepository();
        source.Write("Catalog.java", $$""""
            import java.sql.Statement;
            class Catalog {
                static class Columns {
                    private final String table;
                    Columns() { this.table = "from books"; }
                    String projection() {
                        var text = new StringBuilder("select title ");
                        text.append(table).append(" where category = ?");
                        return text.toString();
                    }
                }
                void mapper(Statement db) throws Exception {
                    final Columns columns = new Columns();
                    db.executeQuery(columns.projection() + " order by title");
                }
                void alternatives(Statement db, boolean summaries) throws Exception {
                    String query = summaries ? "select title from books" : "select title from journals";
                    db.executeQuery(query);
                }
                void textBlock(Statement db) throws Exception {
                    db.executeQuery("""
                        select title from books
                        """);
                }
                void inlineBuilder(Statement db) throws Exception {
                    db.executeQuery(new StringBuilder("select ").append("title from books").toString());
                }
                void longTextBlock(Statement db) throws Exception {
                    db.executeQuery("""
                        select title from books -- {{new string('a', 600)}}
                        """);
                }
            }
            """");

        var evidence = source.Evidence().Evidence.OfType<JavaEvidence>().Where(e => e.RuleId == "java-database-query").ToArray();
        Assert.Equal(5, evidence.Length);
        Assert.All(evidence, item => Assert.Contains(item.Context.OperandFacts!, fact =>
            fact.RemainingChecks.SequenceEqual([JavaDocument.FixedSqlTextProof]) && fact.Location == item.Captures!["query"].Location &&
            fact.Value == item.Captures["query"].Text));
        string inventory = Path.Combine(artifacts.Root, "inventory");
        ReviewBundles.CreateInventory(source.Root, inventory, false, null, null, null, out _);
        Assert.Empty(ReviewBundles.InventoryList(inventory, new(Selection: "comprehensive"))["entries"]!.AsArray());
        var audit = JsonNode.Parse(File.ReadAllText(Path.Combine(inventory, "inventory.json")))!["admission_audit"];
        Assert.Equal(5, audit!["closed_operands"]!.AsArray().Count);
    }

    [Fact]
    public void OpenDispatchAndMutableTextStayInComprehensive()
    {
        using var source = new TestRepository();
        using var artifacts = new TestRepository();
        source.Write("Catalog.java", """
            import java.sql.Statement;
            class Catalog {
                private final String query = "select title from books";
                static class Columns {
                    String fragment() { return "title from books"; }
                }
                interface Source { String fragment(); }
                interface SqlConsumer { void accept(String query) throws Exception; }
                void virtualCall(Statement db, Columns columns) throws Exception {
                    db.executeQuery("select " + columns.fragment());
                }
                void overridden(Statement db, Source source) throws Exception {
                    final Columns columns = new Columns() {
                        String fragment() { return source.fragment(); }
                    };
                    db.executeQuery("select " + columns.fragment());
                }
                void mutable(Statement db, Source source) throws Exception {
                    var text = new StringBuilder("select title from books");
                    text.append(source.fragment());
                    db.executeQuery(text.toString());
                }
                void escaped(Statement db) throws Exception {
                    var text = new StringBuilder("select title from books");
                    publish(text);
                    db.executeQuery(text.toString());
                }
                void choice(Statement db, boolean summaries, Source source) throws Exception {
                    db.executeQuery(summaries ? "select title from books" : source.fragment());
                }
                void nextIteration(Statement db, Source source, boolean repeat) throws Exception {
                    String query = "select title from books";
                    do {
                        db.executeQuery(query);
                        query = source.fragment();
                    } while (repeat);
                }
                void lambdaShadow(Statement db) {
                    SqlConsumer consumer = query -> db.executeQuery(query);
                }
                void patternShadow(Statement db, Object candidate) throws Exception {
                    if (candidate instanceof String query) db.executeQuery(query);
                }
                void publish(Object value) {}
            }
            """);

        string inventory = Path.Combine(artifacts.Root, "inventory");
        ReviewBundles.CreateInventory(source.Root, inventory, false, null, null, null, out _);
        var queued = ReviewBundles.InventoryList(inventory, new(Selection: "deferred"));
        Assert.Equal(["choice", "escaped", "lambdaShadow", "mutable", "nextIteration", "overridden", "patternShadow", "virtualCall"],
            queued["entries"]!.AsArray().Select(item => (string)item!["symbol"]!).Order(StringComparer.Ordinal));
        var loop = Assert.Single(source.Evidence().Evidence.OfType<JavaEvidence>(), e => e.RuleId == "java-database-query" && e.EnclosingSymbol == "nextIteration");
        Assert.Equal("unknown", loop.Context.Literals!["query"].State);
    }
}
