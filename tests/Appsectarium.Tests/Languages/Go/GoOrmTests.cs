using Appsectarium.Testing;

namespace Appsectarium.Go.Tests;

public sealed class GoOrmTests
{
    [Fact]
    public void KeepsDynamicXormOrderAndShowsSourceOwnedStringMethod()
    {
        using var source = new TestRepository();
        source.Write("go.mod", "module example.test/books\n");
        source.Write("sort/order.go", """
            package sort
            type Order string
            func (o Order) String() string { return string(o) }
            """);
        source.Write("query.go", """
            package books
            import ("xorm.io/xorm"; "example.test/books/sort")
            func search(s *xorm.Session, order sort.Order) { s.OrderBy(order.String()) }
            """);

        var query = Assert.Single(source.Evidence().Evidence.OfType<GoEvidence>(),
            e => e.RuleId == "go-xorm-query");
        Assert.DoesNotContain(query.Context.OperandFacts!, f => f.RemainingChecks.Contains(GoDocument.FixedSqlProof));
        Assert.Contains(query.Context.OperandFacts!, f => f.Kind == "semantic_definition" &&
            f.Location.Path == "sort/order.go" && f.Value.Contains("return string(o)", StringComparison.Ordinal));
    }

    [Fact]
    public void ProvesFixedXormComparisonMapKeysOnlyForImportedBuilderTypes()
    {
        using var source = new TestRepository();
        using var output = new TestRepository();
        source.Write("go.mod", "module example.test/books\n");
        source.Write("query.go", """
            package books
            import ("net/http"; "xorm.io/xorm"; "xorm.io/builder")
            type Eq map[string]any
            func search(s *xorm.Session, r *http.Request, since int64) {
                s.And(builder.Gte{"updated_unix": since})
                s.And(builder.Eq{"active": r.FormValue("active")})
                fixed := builder.Lte{"created_unix": since}
                s.And(fixed)
                s.And(builder.Eq{r.FormValue("field"): true})
                s.And(builder.Eq{"id": builder.Select("id").From("books")})
                s.And(Eq{"active": true})
            }
            """);
        var conditions = source.Evidence().Evidence.OfType<GoEvidence>().Where(e => e.RuleId == "go-xorm-query").ToArray();
        Assert.Equal(6, conditions.Length);
        Assert.All(conditions.Take(3), e => Assert.Contains("query-role:structured-filter", e.Tags));
        Assert.All(conditions.Skip(3), e => Assert.DoesNotContain("query-role:structured-filter", e.Tags));
        string inventory = Path.Combine(output.Root, "inventory");
        ReviewBundles.CreateInventory(source.Root, inventory, false, null, null, null, out _);
        var reviews = ReviewBundles.InventoryList(inventory, new(Selection: "comprehensive", Cwe: "CWE-89"))["entries"]!.AsArray();
        Assert.Equal(3, reviews.Count);
    }

    [Fact]
    public void ProvesOnlyFixedNestedGormAndXormBuilderConditions()
    {
        using var source = new TestRepository();
        using var output = new TestRepository();
        source.Write("go.mod", "module example.test/books\n");
        source.Write("filters.go", """
            package books
            import (
                "net/http"
                "gorm.io/gorm"
                "xorm.io/xorm"
                "xorm.io/builder"
            )
            func search(db *gorm.DB, x *xorm.Session, r *http.Request, ids []int64, id int64) {
                db.Where(db.Where("id = ?", id).Or("name = ?", r.FormValue("name")))
                db.Where(db.Where(r.FormValue("column"), id).Or("name = ?", "fixed"))
                db.Where(db.Where("id = ?", gorm.Expr(r.FormValue("sql"))))
                x.And(builder.Or(builder.Expr("private = ?", false), builder.In("id", ids)))
                x.And(builder.Expr(r.FormValue("sql"), id))
                x.And(builder.In(r.FormValue("column"), ids))
            }
            """);

        var scan = source.Evidence();
        var outerGorm = scan.Evidence.OfType<GoEvidence>().Where(e => e.RuleId == "go-gorm-query" &&
            e.Captures!["query"].Text.StartsWith("db.Where(", StringComparison.Ordinal)).ToArray();
        Assert.Equal(3, outerGorm.Length);
        Assert.Contains("query-role:structured-filter", outerGorm[0].Tags);
        Assert.DoesNotContain("query-role:structured-filter", outerGorm[1].Tags);
        Assert.DoesNotContain("query-role:structured-filter", outerGorm[2].Tags);

        var xorm = scan.Evidence.OfType<GoEvidence>().Where(e => e.RuleId == "go-xorm-query").ToArray();
        Assert.Equal(3, xorm.Length);
        Assert.Contains("query-role:structured-filter", xorm[0].Tags);
        Assert.DoesNotContain("query-role:structured-filter", xorm[1].Tags);
        Assert.DoesNotContain("query-role:structured-filter", xorm[2].Tags);
        string inventory = Path.Combine(output.Root, "inventory");
        ReviewBundles.CreateInventory(source.Root, inventory, false, null, null, null, out _);
        var reviews = ReviewBundles.InventoryList(inventory, new(Selection: "comprehensive", Cwe: "CWE-89"))["entries"]!.AsArray();
        Assert.DoesNotContain(reviews, entry => (long?)entry?["line"] is 9 or 12);
        Assert.Contains(reviews, entry => (long?)entry?["line"] == 10);
        Assert.Contains(reviews, entry => (long?)entry?["line"] == 11);
        Assert.Contains(reviews, entry => (long?)entry?["line"] == 13);
        Assert.Contains(reviews, entry => (long?)entry?["line"] == 14);
    }

    [Fact]
    public void ResolvesGormThroughAnEmbeddedTypeFromAnotherPackage()
    {
        using var source = new TestRepository();
        source.Write("go.mod", "module example.test/books\n");
        source.Write("storage/model.go", """
            package storage
            import orm "gorm.io/gorm"
            type Base struct { *orm.DB }
            type Catalog struct { Base }
            """);
        source.Write("search.go", """
            package books
            import ("net/http"; data "example.test/books/storage")
            func search(db *data.Catalog, req *http.Request) {
                db.WithContext(req.Context()).Order(req.FormValue("order"))
                db.Base.DB.Where("title = ?", req.FormValue("title"))
            }
            """);

        var scan = source.Evidence(workers: 4);
        var calls = scan.Evidence.OfType<GoEvidence>().Where(e => e.RuleId == "go-gorm-query").ToArray();
        Assert.Equal(2, calls.Length);
        Assert.Equal("req.FormValue(\"order\")", calls[0].Captures!["query"].Text);
        Assert.Equal("req.FormValue(\"title\")", calls[1].Captures!["parameters"].Text);
        Assert.Contains(calls[1].Context.OperandFacts!, f => f.RemainingChecks.Contains(GoDocument.FixedSqlProof));
        Assert.Contains(scan.SecurityPaths!, path => path.SinkEvidenceId == calls[0].Id && path.State == "direct");
        Assert.Contains(scan.SecurityPaths!, path => path.SinkEvidenceId == calls[1].Id && path.State == "protected");
    }

    [Fact]
    public void HonorsShadowsAndOnlyPromotesAUniqueNearestMethod()
    {
        using var source = new TestRepository();
        source.Write("types.go", """
            package books
            import "gorm.io/gorm"
            type Left struct { *gorm.DB }
            type Right struct { *gorm.DB }
            type Ambiguous struct { Left; Right }
            type Named struct { DB *gorm.DB }
            type Own struct { *gorm.DB }
            type FunctionField struct { *gorm.DB; Where func(string) }
            type Near struct { *gorm.DB; Left }
            type Other struct{}
            type Outer struct { Other; Left }
            type Unknown struct { *missing.Provider; Left }
            """);
        source.Write("service.go", """
            package books
            func (Own) Where(string) {}
            func (Other) Where(string) {}
            func search(a *Ambiguous, n *Named, o *Own, f *FunctionField, near *Near, outer *Outer, unknown *Unknown) {
                a.Where("ambiguous")
                n.Where("named")
                o.Where("override")
                f.Where("function field")
                outer.Where("nearer local method")
                unknown.Where("unknown method set")
                near.Where("title is not null")
            }
            """);

        var query = Assert.Single(source.Evidence().Evidence.OfType<GoEvidence>(), e => e.RuleId == "go-gorm-query");
        Assert.Equal("\"title is not null\"", query.Captures!["query"].Text);
    }

    [Fact]
    public void SeparatesXormQueriesAndBoundValuesAcrossEngineAndSession()
    {
        using var source = new TestRepository();
        source.Write("engine.go", """
            package books
            import legacy "xorm.io/xorm"
            var engine *legacy.Engine
            """);
        source.Write("search.go", """
            package books
            import "net/http"
            type webContext struct{}
            func (webContext) Query(key string) string { return key }
            func search(r *http.Request, c webContext) {
                session := engine.NewSession()
                session.Exec("update books set title = ? where id = ?", r.FormValue("title"), 7)
                session.Table("books").Join("LEFT", "editions", r.FormValue("condition"))
                c.Query("title")
            }
            """);

        var scan = source.Evidence();
        var calls = scan.Evidence.OfType<GoEvidence>().Where(e => e.RuleId == "go-xorm-query").ToArray();
        Assert.Equal(3, calls.Length);
        var exec = Assert.Single(calls, e => e.Tags.Contains("Exec"));
        Assert.Equal("r.FormValue(\"title\")", exec.Captures!["parameters"].Text);
        Assert.Equal("7", exec.Captures["bound_argument_1"].Text);
        Assert.Contains(exec.Context.OperandFacts!, f => f.RemainingChecks.Contains(GoDocument.FixedSqlProof));
        var join = Assert.Single(calls, e => e.Tags.Contains("Join"));
        Assert.Equal("r.FormValue(\"condition\")", join.Captures!["query"].Text);
        Assert.Contains(scan.SecurityPaths!, path => path.SinkEvidenceId == exec.Id && path.State == "protected");
        Assert.Contains(scan.SecurityPaths!, path => path.SinkEvidenceId == join.Id && path.State == "direct");
        Assert.DoesNotContain(scan.Evidence.OfType<GoEvidence>(), e => e.RuleId == "go-database-query");
    }

    [Fact]
    public void PromotesSupportedMethodsOutsideDatabaseChecks()
    {
        using var source = new TestRepository();
        source.Write("request.go", "package books\nimport \"net/http\"\ntype Request struct { *http.Request }\n");
        source.Write("use.go", "package books\nfunc use(r *Request) string { return r.FormValue(\"title\") }\n");

        var input = Assert.Single(source.Evidence().Evidence.OfType<GoEvidence>(), e => e.RuleId == "go-http-request-data");
        Assert.Equal("\"title\"", input.Captures!["name"].Text);
    }

    [Fact]
    public void ReassignedFluentQueryKeepsItsTypeAndUsesTheCurrentOperand()
    {
        using var source = new TestRepository();
        source.Write("store.go", """
            package books
            import "gorm.io/gorm"
            type Store struct { *gorm.DB }
            """);
        source.Write("query.go", """
            package books
            import "net/http"
            func search(db *Store, r *http.Request, filter bool) {
                rows := db.WithContext(r.Context())
                if filter { rows = rows.Where("published = ?", true) }
                order := "title"
                order = r.FormValue("order")
                rows.Order(order)
            }
            """);

        var scan = source.Evidence();
        var order = Assert.Single(scan.Evidence.OfType<GoEvidence>(), e => e.RuleId == "go-gorm-query" && e.Tags.Contains("Order"));
        Assert.Equal("order", order.Captures!["query"].Text);
        Assert.DoesNotContain(order.Context.OperandFacts!, f => f.RemainingChecks.Contains(GoDocument.FixedSqlProof));
        Assert.Contains(GoDocument.SqlResearchTag, order.Tags);
    }

    [Fact]
    public void ClosesOnlySourceVisibleStructuredOrmKeys()
    {
        using var source = new TestRepository();
        using var output = new TestRepository();
        source.Write("filter.go", """
            package books
            import (
                "net/http"
                "gorm.io/gorm"
                "xorm.io/xorm"
            )
            type Filter struct { Title string }
            func search(db *gorm.DB, session *xorm.Session, r *http.Request) {
                db.Where(map[string]any{"title": r.FormValue("title")})
                fixed := map[string]any{"title": r.FormValue("title")}
                db.Where(fixed)
                dynamic := map[string]any{"title": r.FormValue("title")}
                dynamic[r.FormValue("field")] = "other"
                db.Where(dynamic)
                db.Where(map[string]any{r.FormValue("field"): "other"})
                db.Where(map[string]any{"$where": r.FormValue("code")})
                db.Where(Filter{Title: r.FormValue("title")})
                db.Where(map[string]any{"title": gorm.Expr(r.FormValue("sql"))})
                session.Where(map[string]any{"title": r.FormValue("title")})
                session.Table(map[string]any{"title": r.FormValue("title")})
            }
            """);

        var scan = source.Evidence();
        var gorm = scan.Evidence.OfType<GoEvidence>().Where(e => e.RuleId == "go-gorm-query").ToArray();
        Assert.Equal(7, gorm.Length);
        Assert.Contains("query-role:structured-filter", gorm[0].Tags);
        Assert.Contains("query-role:structured-filter", gorm[1].Tags);
        Assert.DoesNotContain("query-role:structured-filter", gorm[2].Tags);
        Assert.DoesNotContain("query-role:structured-filter", gorm[3].Tags);
        Assert.DoesNotContain("query-role:structured-filter", gorm[4].Tags);
        Assert.Equal("r.FormValue(\"field\")", gorm[2].Captures!["dynamic_operand"].Text);
        Assert.Equal("r.FormValue(\"field\")", gorm[3].Captures!["dynamic_operand"].Text);
        Assert.Contains("query-role:structured-filter", gorm[5].Tags);
        Assert.DoesNotContain("query-role:structured-filter", gorm[6].Tags);
        Assert.Contains(gorm[1].Context.OperandFacts!, f => f.Kind == "query_structure" && f.Location.Start.Line == 10);
        var xorm = scan.Evidence.OfType<GoEvidence>().Where(e => e.RuleId == "go-xorm-query").ToArray();
        Assert.Contains("query-role:structured-filter", xorm[0].Tags);
        Assert.DoesNotContain("query-role:structured-filter", xorm[1].Tags);

        string inventory = Path.Combine(output.Root, "inventory");
        ReviewBundles.CreateInventory(source.Root, inventory, false, null, null, null, out _);
        var entries = ReviewBundles.InventoryList(inventory, new(Selection: "comprehensive", Cwe: "CWE-89"))["entries"]!.AsArray();
        Assert.Contains(entries, entry => (long?)entry?["line"] == 15);
        Assert.Contains(entries, entry => (long?)entry?["line"] == 16);
    }

    [Fact]
    public void FixedOrderChoicesCloseButRequestOrderRemainsReviewable()
    {
        using var source = new TestRepository();
        using var output = new TestRepository();
        source.Write("sort.go", """
            package books
            import ("gorm.io/gorm"; "net/http")
            func sort(db *gorm.DB, r *http.Request, newest bool) {
                order := "title"
                if newest { order = "created_at" }
                db.Order(order)
                db.Order(r.FormValue("order"))
            }
            """);
        var scan = source.Evidence();
        var orders = scan.Evidence.OfType<GoEvidence>().Where(e => e.RuleId == "go-gorm-query").ToArray();
        Assert.Equal(2, orders.Length);
        Assert.Contains(orders[0].Context.OperandFacts!, f => f.RemainingChecks.Contains(GoDocument.FixedSqlProof));
        Assert.DoesNotContain(orders[1].Context.OperandFacts!, f => f.RemainingChecks.Contains(GoDocument.FixedSqlProof));
        string inventory = Path.Combine(output.Root, "inventory");
        ReviewBundles.CreateInventory(source.Root, inventory, false, null, null, null, out _);
        var reviews = ReviewBundles.InventoryList(inventory, new(Selection: "comprehensive", Cwe: "CWE-89"))["entries"]!.AsArray();
        Assert.Single(reviews);
        Assert.Equal((long)7, (long)reviews[0]!["line"]!);
    }
}
