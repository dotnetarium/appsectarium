using Appsectarium.Testing;

namespace Appsectarium.Go.Tests;

public sealed class GoMongoTests
{
    [Fact]
    public void CoversMongoCollectionVariantsWithTheirOwnOperands()
    {
        using var source = new TestRepository();
        using var output = new TestRepository();
        source.Write("api.go", """
            package books
            import ("context"; "net/http"; "go.mongodb.org/mongo-driver/bson"; "go.mongodb.org/mongo-driver/mongo")
            func run(c *mongo.Collection, r *http.Request, replacement bson.M, pipeline []bson.D, models []mongo.WriteModel) {
                c.CountDocuments(context.Background(), bson.M{"active": true})
                c.Distinct(context.Background(), "name", bson.M{"active": true})
                c.Distinct(context.Background(), r.FormValue("field"), bson.M{"active": true})
                c.ReplaceOne(context.Background(), bson.M{"_id": "fixed"}, bson.M{"name": "fixed"})
                c.ReplaceOne(context.Background(), bson.M{"_id": "fixed"}, replacement)
                c.Aggregate(context.Background(), pipeline)
                c.BulkWrite(context.Background(), models)
            }
            """);
        var calls = source.Evidence().Evidence.OfType<GoEvidence>().Where(e => e.RuleId == "go-mongodb-query").ToArray();
        Assert.Equal(7, calls.Length);
        Assert.All(calls.Where((_, index) => index is 0 or 1 or 3), e =>
            Assert.Contains("query-role:structured-filter", e.Tags));
        Assert.All(calls.Where((_, index) => index is 2 or 4 or 5 or 6), e =>
            Assert.DoesNotContain("query-role:structured-filter", e.Tags));
        Assert.Equal("r.FormValue(\"field\")", calls[2].Captures!["dynamic_operand"].Text);
        Assert.Equal("pipeline", calls[5].Captures!["pipeline"].Text);
        Assert.Equal("models", calls[6].Captures!["models"].Text);
        string inventory = Path.Combine(output.Root, "inventory");
        ReviewBundles.CreateInventory(source.Root, inventory, false, null, null, null, out _);
        var reviews = ReviewBundles.InventoryList(inventory, new(Selection: "comprehensive", Cwe: "CWE-943"))["entries"]!.AsArray();
        Assert.Equal(4, reviews.Count);
    }

    [Fact]
    public void ResolvesCollectionReturnedBySourceOwnedMethod()
    {
        using var source = new TestRepository();
        source.Write("go.mod", "module example.test/books\n");
        source.Write("store.go", """
            package books
            import ("context"; "go.mongodb.org/mongo-driver/bson"; "go.mongodb.org/mongo-driver/mongo")
            type Store struct { collection *mongo.Collection }
            func (s *Store) getCollection() *mongo.Collection { return s.collection }
            func (s *Store) query(stages []bson.D) { s.getCollection().Aggregate(context.Background(), stages) }
            """);
        var call = Assert.Single(source.Evidence().Evidence.OfType<GoEvidence>(), e => e.RuleId == "go-mongodb-query");
        Assert.Contains("mongo-pipeline", call.Tags);
        Assert.Equal("stages", call.Captures!["pipeline"].Text);
    }


    [Fact]
    public void ProvesOnlySourceVisibleBsonFilterShape()
    {
        using var source = new TestRepository();
        using var output = new TestRepository();
        source.Write("go.mod", "module example.test/books\n");
        source.Write("mongo.go", """
            package books
            import (
                "context"
                "encoding/json"
                "net/http"
                "strings"
                "time"
                "go.mongodb.org/mongo-driver/bson"
                "go.mongodb.org/mongo-driver/mongo"
            )
            type Names []string
            type CustomNames []string
            func (CustomNames) MarshalBSON() ([]byte, error) { return nil, nil }
            func search(c *mongo.Collection, r *http.Request, id string) {
                c.FindOne(context.Background(), bson.M{"_id": r.FormValue("id")})
                fixed := bson.M{"_id": id}
                c.FindOne(context.Background(), fixed)
                c.FindOne(context.Background(), bson.M{"age": bson.M{"$gte": 18}})
                c.FindOne(context.Background(), bson.M{r.FormValue("field"): id})
                c.FindOne(context.Background(), bson.M{"$where": r.FormValue("code")})
                dynamic := bson.M{"_id": id}
                dynamic[r.FormValue("field")] = id
                c.FindOne(context.Background(), dynamic)
                var decoded bson.M
                json.NewDecoder(r.Body).Decode(&decoded)
                c.FindOne(context.Background(), decoded)
                c.UpdateOne(context.Background(), bson.M{"_id": id}, bson.M{"$set": bson.M{"name": r.FormValue("name")}})
                c.UpdateOne(context.Background(), bson.M{"_id": id}, bson.M{"$set": decoded})
                c.FindOne(context.Background(), bson.D{bson.E{Key: "_id", Value: id}})
                c.FindOne(context.Background(), bson.D{bson.E{Key: r.FormValue("field"), Value: id}})
                c.FindOne(context.Background(), bson.D{bson.E{"_id", id}})
                c.FindOne(context.Background(), bson.D{{"_id", id}})
                fields := map[string]any{"created": time.Now().UTC()}
                c.UpdateOne(context.Background(), bson.M{"_id": id}, bson.M{"$set": fields})
                mutable := map[string]any{"name": id}
                mutable[r.FormValue("field")] = id
                c.UpdateOne(context.Background(), bson.M{"_id": id}, bson.M{"$set": mutable})
                c.UpdateOne(context.Background(), bson.M{"_id": id}, bson.M{"$set": bson.M{"db": strings.SplitN(id, ".", 2)[0]}})
                names := Names{"a"}
                custom := CustomNames{"a"}
                c.UpdateOne(context.Background(), bson.M{"_id": id}, bson.M{"$set": bson.M{"names": names}})
                c.UpdateOne(context.Background(), bson.M{"_id": id}, bson.M{"$set": bson.M{"names": custom}})
            }
            """);
        var scan = source.Evidence();
        var filters = scan.Evidence.OfType<GoEvidence>().Where(e => e.RuleId == "go-mongodb-query").ToArray();
        Assert.Equal(18, filters.Length);
        Assert.All(filters.Take(3), e => Assert.Contains("query-role:structured-filter", e.Tags));
        Assert.All(filters.Skip(3).Take(4), e => Assert.DoesNotContain("query-role:structured-filter", e.Tags));
        Assert.Contains("query-role:structured-filter", filters[7].Tags);
        Assert.DoesNotContain("query-role:structured-filter", filters[8].Tags);
        Assert.Contains("query-role:structured-filter", filters[9].Tags);
        Assert.DoesNotContain("query-role:structured-filter", filters[10].Tags);
        Assert.Contains("query-role:structured-filter", filters[11].Tags);
        Assert.Contains("query-role:structured-filter", filters[12].Tags);
        Assert.Contains("query-role:structured-filter", filters[13].Tags);
        Assert.DoesNotContain("query-role:structured-filter", filters[14].Tags);
        Assert.Contains("query-role:structured-filter", filters[15].Tags);
        Assert.Contains("query-role:structured-filter", filters[16].Tags);
        Assert.DoesNotContain("query-role:structured-filter", filters[17].Tags);
        Assert.Equal("r.FormValue(\"field\")", filters[3].Captures!["dynamic_operand"].Text);
        string inventory = Path.Combine(output.Root, "inventory");
        ReviewBundles.CreateInventory(source.Root, inventory, false, null, null, null, out _);
        var reviews = ReviewBundles.InventoryList(inventory, new(Selection: "comprehensive", Cwe: "CWE-943"))["entries"]!.AsArray();
        Assert.DoesNotContain(reviews, e => (long?)e?["line"] is 15 or 17 or 18);
        Assert.Contains(reviews, e => (long?)e?["line"] == 19);
        Assert.DoesNotContain(reviews, e => (long?)e?["line"] == 27);
        Assert.Contains(reviews, e => (long?)e?["line"] == 28);
    }
}
