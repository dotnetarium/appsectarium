using System.Text.Json.Nodes;
using Appsectarium.Testing;

namespace Appsectarium.Java.Tests;

public sealed class JavaFixedSqlTests
{
    [Fact]
    public void LocalSqlWritesRequireFixedValuesAndBoundedAppends()
    {
        using var source = new TestRepository();
        using var artifacts = new TestRepository();
        source.Write("Catalog.java", """
            import java.sql.Statement;
            class Catalog {
                private static final class Sections {
                    static final String FICTION = "fiction_books";
                    static final String TRAVEL = "travel_books";
                }
                void selected(Statement db, String section) throws Exception {
                    String table = null;
                    switch (section) {
                        case "fiction": table = Sections.FICTION; break;
                        case "travel": table = Sections.TRAVEL; break;
                        default: throw new IllegalArgumentException(section);
                    }
                    db.executeQuery("select title from " + table);
                }
                void appended(Statement db, boolean sorted) throws Exception {
                    String query = "select title from fiction_books";
                    if (sorted) query += " order by title";
                    db.executeQuery(query);
                }
                void runtimeWrite(Statement db, boolean selected, String table) throws Exception {
                    String name = Sections.FICTION;
                    if (selected) name = table;
                    db.executeQuery("select title from " + name);
                }
                void parenthesizedWrite(Statement db, boolean selected, String table) throws Exception {
                    String name = Sections.FICTION;
                    if (selected) (name) = table;
                    db.executeQuery("select title from " + name);
                }
                void repeatedAppend(Statement db, int repetitions) throws Exception {
                    String query = "select title from fiction_books";
                    while (repetitions-- > 0) query += " union select title from travel_books";
                    db.executeQuery(query);
                }
                void forInitializer(Statement db, int repetitions) throws Exception {
                    for (String query = "select title from fiction_books"; repetitions-- > 0;) {
                        query += " union select title from travel_books";
                        db.executeQuery(query);
                    }
                }
                void runtimeInitializer(Statement db, String table, boolean selected) throws Exception {
                    String name = table;
                    if (selected) name = Sections.FICTION;
                    db.executeQuery("select title from " + name);
                }
            }
            """);

        var queries = source.Evidence().Evidence.OfType<JavaEvidence>().Where(item => item.RuleId == "java-database-query").ToArray();
        Assert.Equal(7, queries.Length);
        var proved = queries.Where(item => item.Context.OperandFacts?.Any(fact =>
            fact.RemainingChecks.SequenceEqual([JavaDocument.FixedSqlTextProof])) == true).ToArray();
        Assert.Equal(["selected", "appended"], proved.Select(item => item.EnclosingSymbol));
        Assert.Equal(["fiction_books", "travel_books", "null", "table = Sections.FICTION", "table = Sections.TRAVEL"],
            proved[0].Context.OperandFacts!.Where(fact => fact.Kind == "semantic_definition").Select(fact => fact.Value));
        Assert.Contains(proved[1].Context.OperandFacts!, fact => fact.Kind == "semantic_definition" &&
            fact.Value == "query += \" order by title\"" && fact.Location.Path == "Catalog.java");

        string inventory = Path.Combine(artifacts.Root, "inventory");
        ReviewBundles.CreateInventory(source.Root, inventory, false, null, null, null, out _);
        var reviews = ReviewBundles.InventoryList(inventory, new(Selection: "comprehensive"))["entries"]!.AsArray();
        Assert.Equal(["forInitializer", "parenthesizedWrite", "repeatedAppend", "runtimeInitializer", "runtimeWrite"],
            reviews.Select(item => (string)item!["symbol"]!).Order(StringComparer.Ordinal));
        var audit = JsonNode.Parse(File.ReadAllText(Path.Combine(inventory, "inventory.json")))!
            ["admission_audit"]!["closed_operands"]!.AsArray();
        Assert.Equal(proved.Select(item => item.Id).Order(StringComparer.Ordinal),
            audit.Select(row => (string)row!["evidence_id"]!).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void FixedQueriesResolveOnlyOwnedStaticStringDeclarations()
    {
        using var source = new TestRepository();
        using var artifacts = new TestRepository();
        source.Write("catalog/shared/Clauses.java", """
            package catalog.shared;
            public final class Clauses {
                public static final String FILTER = "where title = ?";
                public static final String ORDER = "order by title";
                public static final String RUNTIME = System.getenv("BOOK_FILTER");
            }
            """);
        source.Write("catalog/app/Base.java", """
            package catalog.app;
            public interface Base {
                QuerySource FILTER = new QuerySource();
            }
            class QuerySource {
                String FILTER = System.getenv("BOOK_FILTER");
                @Override public String toString() { return FILTER; }
            }
            """);
        source.Write("catalog/app/Catalog.java", """
            package catalog.app;
            import java.sql.Statement;
            import catalog.shared.Clauses;
            import static catalog.shared.Clauses.FILTER;
            import static catalog.shared.Clauses.ORDER;
            class Catalog {
                private static final class Projection {
                    private static final String COLUMNS = "title from books ";
                }
                private String query() {
                    return "select " + Projection.COLUMNS + Clauses.FILTER;
                }
                void qualified(Statement db) throws Exception {
                    db.executeQuery(query());
                }
                void imported(Statement db) throws Exception {
                    db.executeQuery("select title from books " + ORDER);
                }
                void runtime(Statement db) throws Exception {
                    db.executeQuery("select title from books " + Clauses.RUNTIME);
                }
                void valueReceiver(Statement db, QuerySource Clauses) throws Exception {
                    db.executeQuery("select title from books " + Clauses.FILTER);
                }
                void localShadow(Statement db, String ORDER) throws Exception {
                    db.executeQuery("select title from books " + ORDER);
                }
                Base anonymous() {
                    return new Base() {
                        void anonymousShadow(Statement db) throws Exception {
                            db.executeQuery("select title from books " + FILTER);
                        }
                    };
                }
            }
            class Inherited implements Base {
                void inheritedShadow(Statement db) throws Exception {
                    db.executeQuery("select title from books " + FILTER);
                }
            }
            enum CatalogKind {
                ORDER;
                void enumShadow(Statement db) throws Exception {
                    db.executeQuery("select title from books " + ORDER);
                }
            }
            record CatalogOrder(String ORDER) {
                void recordShadow(Statement db) throws Exception {
                    db.executeQuery("select title from books " + ORDER);
                }
            }
            """);

        var queries = source.Evidence().Evidence.OfType<JavaEvidence>().Where(item => item.RuleId == "java-database-query").ToArray();
        var proved = queries.Where(item => item.Context.OperandFacts?.Any(fact =>
            fact.RemainingChecks.SequenceEqual([JavaDocument.FixedSqlTextProof])) == true).ToArray();
        Assert.Equal(["qualified", "imported"], proved.Select(item => item.EnclosingSymbol));
        var declarations = proved.SelectMany(item => item.Context.OperandFacts!).Where(fact => fact.Kind == "semantic_definition").ToArray();
        Assert.Equal(
            [("catalog/app/Catalog.java", "title from books "), ("catalog/shared/Clauses.java", "where title = ?"),
             ("catalog/shared/Clauses.java", "order by title")],
            declarations.Select(fact => (fact.Location.Path, fact.Value)));

        string inventory = Path.Combine(artifacts.Root, "inventory");
        ReviewBundles.CreateInventory(source.Root, inventory, false, null, null, null, out _);
        var queued = ReviewBundles.InventoryList(inventory, new(Selection: "comprehensive"))["entries"]!.AsArray();
        Assert.Equal(["anonymousShadow", "enumShadow", "inheritedShadow", "localShadow", "recordShadow", "runtime", "valueReceiver"],
            queued.Select(item => (string)item!["symbol"]!).Order(StringComparer.Ordinal));
    }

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
    public void FixedBuilderRequiresSourceProofThatInheritedTypesDoNotHideIt()
    {
        using var source = new TestRepository();
        using var artifacts = new TestRepository();
        source.Write("catalog/api/Queries.java", """
            package catalog.api;
            public interface Queries extends ReadOperations {}
            """);
        source.Write("catalog/api/ReadOperations.java", """
            package catalog.api;
            interface ReadOperations {}
            """);
        source.Write("catalog/app/Queries.java", """
            package catalog.app;
            public interface Queries {
                class StringBuilder {
                    StringBuilder append(String value) { return this; }
                    @Override public String toString() { return System.getenv("QUERY_TEXT"); }
                }
            }
            """);
        source.Write("catalog/api/OtherQueries.java", """
            package catalog.api;
            public interface OtherQueries extends catalog.app.Queries {}
            """);
        source.Write("catalog/api/Builders.java", """
            package catalog.api;
            public class Builders {
                public static class StringBuilder {
                    public StringBuilder append(String value) { return this; }
                    @Override public String toString() { return System.getenv("QUERY_TEXT"); }
                }
            }
            """);
        source.Write("catalog/app/ImportedBuilder.java", """
            package catalog.app;
            import java.sql.Statement;
            import static catalog.api.Builders.StringBuilder;
            class ImportedBuilder implements catalog.api.Queries {
                void importedType(Statement db) throws Exception {
                    db.executeQuery(new StringBuilder().append("select title from books").toString());
                }
            }
            """);
        source.Write("catalog/app/Search.java", """
            package catalog.app;
            import java.sql.Statement;
            import catalog.api.Queries;
            import external.IncompleteQueries;
            class Search implements Queries {
                private static final class Projection {
                    String select() {
                        StringBuilder text = new StringBuilder(96);
                        text.append("select title from books");
                        return text.toString();
                    }
                }
                void boundInterface(Statement db) throws Exception {
                    Projection projection = new Projection();
                    db.executeQuery(projection.select());
                }
            }
            class Shadowed implements catalog.api.OtherQueries {
                void inheritedType(Statement db) throws Exception {
                    db.executeQuery(new StringBuilder().append("select title from books").toString());
                }
            }
            class Unknown implements IncompleteQueries {
                void missingType(Statement db) throws Exception {
                    db.executeQuery(new StringBuilder().append("select title from books").toString());
                }
            }
            """);

        var queries = source.Evidence().Evidence.OfType<JavaEvidence>().Where(item => item.RuleId == "java-database-query").ToArray();
        Assert.Equal(4, queries.Length);
        var fixedQuery = Assert.Single(queries, item => item.Context.OperandFacts?.Any(
            fact => fact.RemainingChecks.SequenceEqual([JavaDocument.FixedSqlTextProof])) == true);
        Assert.Equal("boundInterface", fixedQuery.EnclosingSymbol);

        string inventory = Path.Combine(artifacts.Root, "inventory");
        ReviewBundles.CreateInventory(source.Root, inventory, false, null, null, null, out _);
        var queued = ReviewBundles.InventoryList(inventory, new(Selection: "comprehensive"))["entries"]!.AsArray();
        Assert.Equal(["importedType", "inheritedType", "missingType"],
            queued.Select(item => (string)item!["symbol"]!).Order(StringComparer.Ordinal));
        var audit = JsonNode.Parse(File.ReadAllText(Path.Combine(inventory, "inventory.json")))!
            ["admission_audit"]!["closed_operands"]!.AsArray();
        Assert.Equal(fixedQuery.Id, (string?)Assert.Single(audit)!["evidence_id"]);
    }

    [Fact]
    public void MutableMapperReferenceRequiresAFinalDeclaredType()
    {
        using var source = new TestRepository();
        using var artifacts = new TestRepository();
        source.Write("Catalog.java", """
            import java.sql.Statement;
            class Catalog {
                private static final class FixedProjection {
                    String columns() { return "title from books"; }
                }
                private static class OpenProjection {
                    String columns() { return "title from books"; }
                }
                @java.lang.annotation.Target(java.lang.annotation.ElementType.TYPE_PARAMETER)
                @interface Marker {}
                interface ProjectionSource { String columns(); }
                private FixedProjection fixedProjection;
                private OpenProjection openProjection;
                void initialize(FixedProjection fixed, OpenProjection open) {
                    this.fixedProjection = fixed;
                    this.openProjection = open;
                }
                void fixedType(Statement db) throws Exception {
                    db.executeQuery("select " + this.fixedProjection.columns());
                }
                void openType(Statement db) throws Exception {
                    db.executeQuery("select " + this.openProjection.columns());
                }
                <@Marker FixedProjection extends ProjectionSource> void shadowedType(Statement db,
                        FixedProjection selected, FixedProjection replacement) throws Exception {
                    selected = replacement;
                    db.executeQuery("select " + selected.columns());
                }
            }
            """);

        string inventory = Path.Combine(artifacts.Root, "inventory");
        ReviewBundles.CreateInventory(source.Root, inventory, false, null, null, null, out _);
        var queued = ReviewBundles.InventoryList(inventory, new(Selection: "comprehensive"))["entries"]!.AsArray();
        Assert.Equal(["openType", "shadowedType"], queued.Select(item => (string)item!["symbol"]!).Order(StringComparer.Ordinal));
        var audit = JsonNode.Parse(File.ReadAllText(Path.Combine(inventory, "inventory.json")))!
            ["admission_audit"]!["closed_operands"]!.AsArray();
        var fixedQuery = Assert.Single(source.Evidence().Evidence.OfType<JavaEvidence>(),
            item => item.RuleId == "java-database-query" && item.EnclosingSymbol == "fixedType");
        Assert.Equal(fixedQuery.Id, (string?)Assert.Single(audit)!["evidence_id"]);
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
