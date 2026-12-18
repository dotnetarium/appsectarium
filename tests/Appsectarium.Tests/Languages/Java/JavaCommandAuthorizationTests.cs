using System.Text.Json.Nodes;
using Appsectarium.Testing;

namespace Appsectarium.Java.Tests;

public sealed class JavaCommandAuthorizationTests
{
    [Fact]
    public void GroupsRoutesByTheirSourceGuardAndKeepsIndividualPermissionAndResourceFacts()
    {
        using var source = new TestRepository();
        using var artifacts = new TestRepository();
        const string route = "provider/src/main/java/catalog/CatalogResource.java";
        const string domain = "core/src/main/java/catalog/records/";
        const string service = "core/src/main/java/catalog/workflow/";
        source.Write(route, """
            package catalog;
            import jakarta.ws.rs.POST;
            import jakarta.ws.rs.PUT;
            import jakarta.ws.rs.Path;
            import jakarta.ws.rs.PathParam;
            import catalog.records.BookRequest;
            import catalog.workflow.BookRequestDraft;
            import catalog.workflow.BookSubmission;
            @Path("books")
            public class CatalogResource {
                private final BookSubmission commands;
                public CatalogResource(BookSubmission commands) { this.commands = commands; }
                @POST
                public Object createBook(String data) {
                    final BookRequest command = new BookRequestDraft().createBook().withJson(data).finish();
                    return commands.submit(command);
                }
                @PUT @Path("{key}")
                public Object updateBook(@PathParam("key") String catalogKey) {
                    return this.commands.submit(new BookRequestDraft().updateBook(catalogKey).finish());
                }
                @POST @Path("drafts")
                public Object createDraft(String action) {
                    return commands.submit(new BookRequestDraft().selectAction(action).finish());
                }
            }
            """);
        source.Write(domain + "BookTerms.java", """
            package catalog.records;
            public final class BookTerms {
                public static final String CREATE = "CREATE";
                public static final String UPDATE = "UPDATE";
                public static final String BOOK = "BOOK";
            }
            """);
        source.Write(domain + "BookRequest.java", """
            package catalog.records;
            public class BookRequest {
                private final String scopeToken;
                private final String recordKey;
                public BookRequest(String action, String entity, String id) {
                    this.scopeToken = action + "/" + entity;
                    this.recordKey = id;
                }
                public String readScope() { return this.scopeToken; }
            }
            """);
        source.Write(service + "BookRequestDraft.java", """
            package catalog.workflow;
            import static catalog.records.BookTerms.CREATE;
            import static catalog.records.BookTerms.UPDATE;
            import static catalog.records.BookTerms.BOOK;
            import catalog.records.BookRequest;
            public class BookRequestDraft {
                private String verb, catalogName, json;
                private String recordKey;
                public BookRequestDraft createBook() {
                    this.verb = CREATE;
                    this.catalogName = BOOK;
                    return this;
                }
                public BookRequestDraft updateBook(String id) {
                    this.verb = UPDATE;
                    this.catalogName = BOOK;
                    this.recordKey = id;
                    return this;
                }
                public BookRequestDraft selectAction(String action) {
                    this.verb = action;
                    this.catalogName = BOOK;
                    return this;
                }
                public BookRequestDraft withJson(String text) { this.json = text; return this; }
                public BookRequest finish() { return new BookRequest(this.verb, this.catalogName, this.recordKey); }
            }
            """);
        source.Write(service + "BookSubmission.java", """
            package catalog.workflow;
            import catalog.records.BookRequest;
            public interface BookSubmission {
                Object submit(BookRequest wrapper);
            }
            """);
        source.Write(service + "CatalogSubmissionService.java", """
            package catalog.workflow;
            import catalog.records.BookRequest;
            import catalog.identity.Actor;
            import org.springframework.stereotype.Service;
            @Service
            public class CatalogSubmissionService implements BookSubmission {
                private final Context context;
                private final Handler handler;
                CatalogSubmissionService(Context context, Handler handler) { this.context = context; this.handler = handler; }
                public Object submit(BookRequest wrapper) {
                    final Actor user = context.currentActor(wrapper);
                    final String permission = wrapper.readScope();
                    user.requireScope(permission);
                    return handler.apply(wrapper);
                }
                interface Context { Actor currentActor(BookRequest wrapper); }
                interface Handler { Object apply(BookRequest wrapper); }
            }
            """);
        const string actorPath = "core/src/main/java/catalog/identity/Actor.java";
        const string actor = """
            package catalog.identity;
            import java.util.Set;
            import org.springframework.security.access.AccessDeniedException;
            public class Actor {
                private final Set<String> grants;
                public Actor(Set<String> grants) { this.grants = grants; }
                public void requireScope(String permission) {
                    if (!grants.contains(permission)) throw new AccessDeniedException(permission);
                }
            }
            """;
        source.Write(actorPath, actor);

        string fileList = System.IO.Path.Combine(artifacts.Root, "provider-files.txt");
        File.WriteAllText(fileList, route);
        var changes = new ChangeRequest(ChangedSnapshot.FromList(source.Root, fileList), "full");
        string inventory = System.IO.Path.Combine(artifacts.Root, "inventory");
        ReviewBundles.CreateInventory(source.Root, inventory, false, changes, null, null, out _, allMarkerPages: true);
        var listed = ReviewBundles.InventoryList(inventory, new(Selection: "value"))["entries"]!.AsArray();
        Assert.Equal(3, listed.Count);
        Assert.All(listed, entry => Assert.Equal(route, (string?)entry!["path"]));
        var create = Assert.Single(listed, entry => (string?)entry!["symbol"] == "createBook")!;
        var update = Assert.Single(listed, entry => (string?)entry!["symbol"] == "updateBook")!;
        var draft = Assert.Single(listed, entry => (string?)entry!["symbol"] == "createDraft")!;
        Assert.Null(draft["operand_facts"]);
        Assert.Equal("CREATE/BOOK", (string?)Fact(create, JavaDocument.CommandPermissionRole)["value"]);
        Assert.Equal("UPDATE/BOOK", (string?)Fact(update, JavaDocument.CommandPermissionRole)["value"]);
        Assert.Equal("catalogKey", (string?)Fact(update, JavaDocument.CommandResourceRole)["value"]);
        Assert.Equal(service + "CatalogSubmissionService.java", (string?)Fact(update, JavaDocument.CommandGuardRole)["location"]!["path"]);
        var groups = ReviewBundles.InventoryList(inventory, new(Selection: "comprehensive", Grouping: "implementation"))["groups"]!.AsArray();
        Assert.Equal(2, groups.Count);
        var grouped = Assert.Single(groups, group => (string?)group!["grouping_basis"] == "java_command_permission_guard")!;
        Assert.Equal(2, (int)grouped["review_count"]!);
        Assert.False((bool)grouped["verified"]!);
        Assert.Equal(new[] { (string)create["review_id"]!, (string)update["review_id"]! }.Order(StringComparer.Ordinal),
            grouped["review_ids"]!.AsArray().Select(id => (string)id!).Order(StringComparer.Ordinal));
        Assert.Contains(grouped["members"]!.AsArray(), member => (string?)member!["permission"]?["value"] == "UPDATE/BOOK" &&
            (string?)member["resource_selector"]?["value"] == "catalogKey");

        source.Write(actorPath, actor.Replace("new AccessDeniedException(permission)", "new IllegalArgumentException(permission)", StringComparison.Ordinal));
        string unclassified = System.IO.Path.Combine(artifacts.Root, "unclassified");
        ReviewBundles.CreateInventory(source.Root, unclassified, false, changes, null, null, out _, allMarkerPages: true);
        Assert.All(ReviewBundles.InventoryList(unclassified, new(Selection: "comprehensive"))["entries"]!.AsArray(),
            entry => Assert.Null(entry!["operand_facts"]));
        source.Write(actorPath, actor);

        source.Write(service + "SecondarySubmission.java", """
            package catalog.workflow;
            import catalog.records.BookRequest;
            import org.springframework.stereotype.Service;
            @Service
            public class SecondarySubmission implements BookSubmission {
                public Object submit(BookRequest wrapper) { return null; }
            }
            """);
        string ambiguous = System.IO.Path.Combine(artifacts.Root, "ambiguous");
        ReviewBundles.CreateInventory(source.Root, ambiguous, false, changes, null, null, out _, allMarkerPages: true);
        Assert.All(ReviewBundles.InventoryList(ambiguous, new(Selection: "comprehensive"))["entries"]!.AsArray(),
            entry => Assert.Null(entry!["operand_facts"]));

        static JsonNode Fact(JsonNode entry, string role) => Assert.Single(entry["operand_facts"]!.AsArray(),
            fact => (string?)fact!["role"] == role)!;
    }
}
