using System.Text.Json.Nodes;
using Appsectarium.Testing;

namespace Appsectarium.Java.Tests;

public sealed class JavaSpringAuthorizationTests
{
    [Fact]
    public void GroupsEquivalentPoliciesUnderTheSameConfigurationAndKeepsMethodOverrides()
    {
        using var source = new TestRepository();
        const string app = "app/src/main/java/workshop/";
        const string other = "other/src/main/java/other/";
        source.Write(app + "AccessConfiguration.java", """
            package workshop;
            import org.springframework.context.annotation.Configuration;
            import org.springframework.security.config.annotation.method.configuration.EnableMethodSecurity;
            @Configuration @EnableMethodSecurity @WorkshopProfile
            public class AccessConfiguration {}
            """);
        source.Write(app + "WorkshopProfile.java", """
            package workshop;
            import org.springframework.context.annotation.Profile;
            @Profile("workshop")
            public @interface WorkshopProfile {}
            """);
        const string routes = """
            package workshop;
            import org.springframework.security.access.prepost.PreAuthorize;
            import org.springframework.web.bind.annotation.DeleteMapping;
            @PreAuthorize("hasAnyAuthority('OWNER', 'EDITOR')")
            public class CatalogRoutes {
                @DeleteMapping("/one")
                public void removeOne() {}
                @PreAuthorize("hasAnyAuthority( 'EDITOR', 'OWNER', 'EDITOR' )")
                @DeleteMapping("/two")
                public void removeTwo() {}
                @PreAuthorize("hasAuthority('EDITOR')")
                @DeleteMapping("/three")
                public void removeThree() {}
                @PreAuthorize("hasAuthority('EDITOR') && @catalog.owns(#item)")
                @DeleteMapping("/four")
                public void removeFour(String item) {}
            }
            """;
        source.Write(app + "CatalogRoutes.java", routes);
        source.Write(other + "CatalogRoutes.java", routes.Replace("package workshop;", "package other;", StringComparison.Ordinal));
        source.Write(other + "OtherConfiguration.java", """
            package other;
            import org.springframework.context.annotation.Configuration;
            import org.springframework.security.config.annotation.method.configuration.EnableGlobalMethodSecurity;
            @Configuration @EnableGlobalMethodSecurity(securedEnabled = true)
            public class OtherConfiguration {}
            """);
        using var artifacts = new TestRepository();
        string inventory = Inventory(source, artifacts, app + "CatalogRoutes.java", other + "CatalogRoutes.java");
        var entries = Entries(inventory);
        Assert.Equal(8, entries.Count);
        Assert.All(entries.Where(entry => (string?)entry!["symbol"] == "removeFour"), entry => Assert.Null(entry!["operand_facts"]));
        var disabled = Assert.Single(entries, entry => (string?)entry!["symbol"] == "removeOne" &&
            (string?)entry["path"] == other + "CatalogRoutes.java")!;
        Assert.Equal("disabled", (string?)Fact(disabled, JavaDocument.SpringMethodSecurityRole)["value"]);
        var groups = ReviewBundles.InventoryList(inventory, new(Selection: "comprehensive", Grouping: "implementation"))["groups"]!.AsArray();
        var group = Assert.Single(groups, row => (string?)row!["grouping_basis"] == JavaDocument.SpringAuthorityRole && (int?)row["review_count"] == 2)!;
        Assert.Equal("EDITOR, OWNER", (string?)group["symbol"]);
        Assert.Equal(app + "AccessConfiguration.java", (string?)group["path"]);
        Assert.False((bool)group["verified"]!);
        Assert.All(group["members"]!.AsArray(), member => Assert.Equal(app + "CatalogRoutes.java", (string?)member!["path"]));
        Assert.Contains(group["method_security"]!.AsArray(), fact => (string?)fact!["value"] == "conditional");
        Assert.Contains(group["method_security"]!.AsArray(), fact => (string?)fact!["location"]?["path"] == app + "WorkshopProfile.java");
        Assert.Contains(groups, row => (string?)row!["grouping_basis"] == JavaDocument.SpringAuthorityRole && (string?)row["symbol"] == "EDITOR");

        string[] memberIds = group["review_ids"]!.AsArray().Select(id => (string)id!).ToArray();
        string[] ids = [.. memberIds, (string)disabled["review_id"]!];
        string request = Bundle(source, artifacts, inventory, ids);
        var bundle = JsonNode.Parse(File.ReadAllText(request));
        var clipped = Assert.Single(bundle!["reviews"]!.AsArray(), review => (string?)review!["id"] == memberIds[0])!;
        var facts = clipped["facts"]!.AsArray();
        facts.Remove(Assert.Single(facts, fact => (string?)fact!["role"] == "captured_definition_context" &&
            (string?)fact["location"]?["path"] == app + "AccessConfiguration.java"));
        File.WriteAllText(request, bundle.ToJsonString());
        var individual = ReviewBundles.View(request, memberIds[0]);
        Assert.DoesNotContain(individual["helper_context"]!.AsArray(), fact => (string?)fact!["location"]?["path"] == app + "AccessConfiguration.java");

        var sweep = Sweep(request, ids);
        var configuration = Excerpt(sweep, app + "AccessConfiguration.java", "@EnableMethodSecurity");
        var condition = Excerpt(sweep, app + "WorkshopProfile.java", "@Profile(\"workshop\")");
        var legacyConfiguration = Excerpt(sweep, other + "OtherConfiguration.java", "@EnableGlobalMethodSecurity");
        foreach (string id in memberIds)
        {
            var card = Card(sweep, id);
            Assert.True(References(card, configuration));
            Assert.True(References(card, condition));
            Assert.False(References(card, legacyConfiguration));
        }
        var legacy = Card(sweep, (string)disabled["review_id"]!);
        Assert.False(References(legacy, configuration));
        Assert.True(References(legacy, legacyConfiguration));
    }

    [Fact]
    public void BindsTheInheritedGuardToTheSameObjectAndOperationAtTheMutation()
    {
        using var source = new TestRepository();
        const string routes = "app/src/main/java/workshop/";
        const string core = "support/src/main/java/workshop/";
        source.Write(routes + "CatalogRoutes.java", """
            package workshop;
            import org.springframework.web.bind.annotation.DeleteMapping;
            import org.springframework.web.bind.annotation.PathVariable;
            public class CatalogRoutes extends CatalogSupport {
                private BookStore books;
                @DeleteMapping("/exact")
                public void removeExact(@PathVariable BookKey key) {
                    Book record = load(key, Action.DELETE);
                    books.delete(record);
                }
                @DeleteMapping("/delegated")
                public void removeDelegated(@PathVariable BookKey key) {
                    Book record = delegated(key, Action.DELETE);
                    books.deleteRecord(record);
                }
                @DeleteMapping("/default-method")
                public void removeFromDefaultMethod(@PathVariable BookKey key) {
                    Book record = skipped(key, Action.DELETE);
                    books.deleteRecord(record);
                }
                @DeleteMapping("/different")
                public void removeDifferent(@PathVariable BookKey key, Book other) {
                    Book record = load(key, Action.DELETE);
                    books.delete(other);
                }
                @DeleteMapping("/reassigned")
                public void removeReassigned(@PathVariable BookKey key, Book other) {
                    Book record = load(key, Action.DELETE);
                    record = other;
                    books.delete(record);
                }
                @DeleteMapping("/read")
                public void removeRead(@PathVariable BookKey key) {
                    Book record = load(key, Action.READ);
                    books.delete(record);
                }
                @DeleteMapping("/conditional")
                public void removeConditional(@PathVariable BookKey key) {
                    Book record = loadIfSelected(key, Action.DELETE);
                    books.delete(record);
                }
                @DeleteMapping("/ambiguous")
                public void removeAmbiguous(@PathVariable BookKey key) {
                    Book record = loadAmbiguous(key, Action.DELETE);
                    books.delete(record);
                }
                @DeleteMapping("/caught")
                public void removeCaught(@PathVariable BookKey key) {
                    Book record = loadFallback(key, Action.DELETE);
                    books.delete(record);
                }
            }
            """);
        source.Write(core + "CatalogSupport.java", """
            package workshop;
            public class CatalogSupport {
                private BookStore store;
                private Guard rules;
                Book load(BookKey key, Action wanted) {
                    try {
                        Book result = store.find(key);
                        if (wanted != Action.READ || result.isLocked()) {
                            rules.verify(wanted, key, result);
                        }
                        return result;
                    } catch (RuntimeException e) {
                        throw e;
                    }
                }
                Book loadIfSelected(BookKey key, Action wanted) {
                    Book result = store.find(key);
                    if (wanted != Action.READ && result.isLocked()) rules.verify(wanted, key, result);
                    return result;
                }
                Book loadAmbiguous(BookKey key, Action wanted) { return load(key, wanted); }
                Book loadAmbiguous(Object key, Action wanted) { return null; }
                Book delegated(BookKey key, Action wanted) { return resolve(key, store::find, wanted); }
                Book skipped(BookKey key, Action wanted) { return defaultLookup(key, store::find, wanted); }
                private <K, R> R resolve(K key, LookupByKey<K, R> lookup, Action wanted) {
                    R result = lookup.find(key);
                    return verified(result, wanted);
                }
                private <K, R> R defaultLookup(K key, LookupByKey<K, R> lookup, Action wanted) {
                    R result = lookup.skip(key);
                    return verified(result, wanted);
                }
                private <R> R verified(R book, Action wanted) {
                    rules.verify(wanted, book);
                    return book;
                }
                Book loadFallback(BookKey key, Action wanted) {
                    try {
                        Book result = store.find(key);
                        rules.verify(wanted, key, result);
                        return result;
                    } catch (RuntimeException e) {
                        return store.find(key);
                    }
                }
            }
            """);
        source.Write(core + "BookStore.java", """
            package workshop;
            public interface BookStore { Book find(BookKey key); void delete(Book book); void deleteRecord(Book book); }
            """);
        source.Write(core + "LookupByKey.java", """
            package workshop;
            public interface LookupByKey<K, R> { R find(K key); default R skip(K key) { return null; } }
            """);
        source.Write(core + "Book.java", "package workshop; public interface Book { boolean isLocked(); }");
        source.Write(core + "BookKey.java", "package workshop; public record BookKey(String value) {}");
        source.Write(core + "Action.java", "package workshop; public enum Action { READ, DELETE }");
        source.Write(core + "Guard.java", """
            package workshop;
            public interface Guard { void verify(Action verb, BookKey key, Book book); <R> void verify(Action verb, R book); }
            """);
        source.Write(core + "Policy.java", """
            package workshop;
            public interface Policy { boolean isAllowed(Action verb, BookKey key, Book book); <R> boolean isAllowed(Action verb, R book); }
            """);
        source.Write(core + "AccessRejection.java", "package workshop; public class AccessRejection extends RuntimeException {}");
        source.Write(core + "CatalogGuard.java", """
            package workshop;
            import org.springframework.stereotype.Service;
            @Service
            public class CatalogGuard implements Guard {
                private Policy policy;
                public void verify(Action verb, BookKey key, Book book) {
                    if (!policy.isAllowed(verb, key, book)) deny(verb, key, book);
                }
                public <R> void verify(Action verb, R book) {
                    if (!policy.isAllowed(verb, book)) throw new AccessRejection();
                }
                private void deny(Action verb, BookKey key, Book book) { throw new AccessRejection(); }
            }
            """);
        using var artifacts = new TestRepository();
        string inventory = Inventory(source, artifacts, routes + "CatalogRoutes.java");
        var entries = Entries(inventory);
        Assert.Equal(9, entries.Count);
        Assert.Equal(new[] { "removeDelegated", "removeExact" }, entries.Where(entry => entry!["operand_facts"] != null)
            .Select(entry => (string)entry!["symbol"]!).Order(StringComparer.Ordinal));
        var exact = Assert.Single(entries, entry => (string?)entry!["symbol"] == "removeExact")!;
        Assert.Equal("key", (string?)Fact(exact, "java_resource_selector")["value"]);
        Assert.Equal(core + "CatalogSupport.java", (string?)Fact(exact, "java_resource_guard_call")["location"]!["path"]);
        Assert.Equal(core + "CatalogGuard.java", (string?)Fact(exact, "java_resource_guard_rejection")["location"]!["path"]);
        Assert.Equal("delete(record) · workshop.Action.DELETE", (string?)Fact(exact, "java_resource_mutation_argument")["value"]);
        var delegated = Assert.Single(entries, entry => (string?)entry!["symbol"] == "removeDelegated")!;
        Assert.Equal("deleteRecord(record) · workshop.Action.DELETE", (string?)Fact(delegated, "java_resource_mutation_argument")["value"]);
        Assert.Contains(delegated["operand_facts"]!.AsArray(), fact => (string?)fact!["value"] == "store::find");

        string exactId = (string)exact["review_id"]!, delegatedId = (string)delegated["review_id"]!;
        string unresolvedId = (string)Assert.Single(entries, entry => (string?)entry!["symbol"] == "removeDifferent")!["review_id"]!;
        string[] ids = [exactId, delegatedId, unresolvedId];
        var sweep = Sweep(Bundle(source, artifacts, inventory, ids), ids);
        var rejection = Excerpt(sweep, core + "CatalogGuard.java", "deny(verb, key, book);");
        var directGuard = Excerpt(sweep, core + "CatalogSupport.java", "rules.verify(wanted, key, result);");
        Assert.True(References(Card(sweep, exactId), rejection));
        Assert.True(References(Card(sweep, exactId), directGuard));
        Assert.False(References(Card(sweep, delegatedId), directGuard));
        Assert.Null(Card(sweep, unresolvedId)["helper_context_ids"]);
    }

    private static string Inventory(TestRepository source, TestRepository artifacts, params string[] routes)
    {
        string paths = System.IO.Path.Combine(artifacts.Root, "routes.txt");
        File.WriteAllLines(paths, routes);
        var changes = new ChangeRequest(ChangedSnapshot.FromList(source.Root, paths), "full");
        string inventory = System.IO.Path.Combine(artifacts.Root, "inventory");
        ReviewBundles.CreateInventory(source.Root, inventory, false, changes, null, null, out _, allMarkerPages: true);
        return inventory;
    }

    private static JsonArray Entries(string inventory) =>
        ReviewBundles.InventoryList(inventory, new(Selection: "comprehensive", Capability: "authorization"))["entries"]!.AsArray();

    private static JsonNode Fact(JsonNode entry, string role) =>
        Assert.Single(entry["operand_facts"]!.AsArray(), fact => (string?)fact!["role"] == role)!;

    private static string Bundle(TestRepository source, TestRepository artifacts, string inventory, string[] ids)
    {
        string output = System.IO.Path.Combine(artifacts.Root, "bundles");
        ReviewBundles.BuildRun(source.Root, output, 6, false, 1_000_000, 10, null, new(Inventory: inventory, ReviewIds: ids), null);
        return Assert.Single(Directory.GetFiles(System.IO.Path.Combine(output, "requests"), "*.json"));
    }

    private static JsonObject Sweep(string request, string[] ids)
    {
        var sweep = ReviewBundles.View(request, null);
        Assert.Equal(ids.Order(StringComparer.Ordinal), sweep["reviews"]!.AsArray().Select(card => (string)card!["review_id"]!).Order(StringComparer.Ordinal));
        return sweep;
    }

    private static JsonNode Card(JsonObject sweep, string id) =>
        Assert.Single(sweep["reviews"]!.AsArray(), card => (string?)card!["review_id"] == id)!;

    private static JsonNode Excerpt(JsonObject sweep, string path, string text) =>
        Assert.Single(sweep["source_contexts"]!.AsArray(), context => (string?)context!["location"]?["path"] == path &&
            ((string?)context["excerpt"])?.Contains(text, StringComparison.Ordinal) == true)!;

    private static bool References(JsonNode card, JsonNode excerpt) =>
        card["helper_context_ids"] is JsonArray refs && refs.Any(id => JsonNode.DeepEquals(id, excerpt["id"]));
}
