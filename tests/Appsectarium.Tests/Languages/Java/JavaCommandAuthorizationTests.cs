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
        const string domain = "core/src/main/java/org/apache/fineract/commands/domain/";
        const string service = "core/src/main/java/org/apache/fineract/commands/service/";
        source.Write(route, """
            package catalog;
            import jakarta.ws.rs.POST;
            import jakarta.ws.rs.PUT;
            import jakarta.ws.rs.Path;
            import jakarta.ws.rs.PathParam;
            import org.apache.fineract.commands.domain.CommandWrapper;
            import org.apache.fineract.commands.service.CommandWrapperBuilder;
            import org.apache.fineract.commands.service.PortfolioCommandSourceWritePlatformService;
            @Path("books")
            public class CatalogResource {
                private final PortfolioCommandSourceWritePlatformService commands;
                public CatalogResource(PortfolioCommandSourceWritePlatformService commands) { this.commands = commands; }
                @POST
                public Object createBook(String data) {
                    final CommandWrapper command = new CommandWrapperBuilder().createBook().withJson(data).build();
                    return commands.logCommandSource(command);
                }
                @PUT @Path("{id}")
                public Object updateBook(@PathParam("id") Long id) {
                    return this.commands.logCommandSource(new CommandWrapperBuilder().updateBook(id).build());
                }
                @POST @Path("drafts")
                public Object createDraft(String action) {
                    return commands.logCommandSource(new CommandWrapperBuilder().selectAction(action).build());
                }
            }
            """);
        source.Write(domain + "CommandWrapperConstants.java", """
            package org.apache.fineract.commands.domain;
            public final class CommandWrapperConstants {
                public static final String CREATE = "CREATE";
                public static final String UPDATE = "UPDATE";
                public static final String BOOK = "BOOK";
            }
            """);
        source.Write(domain + "CommandWrapper.java", """
            package org.apache.fineract.commands.domain;
            public class CommandWrapper {
                private final String taskPermissionName;
                private final Long entityId;
                public CommandWrapper(String action, String entity, Long id) {
                    this.taskPermissionName = action + "_" + entity;
                    this.entityId = id;
                }
                public String getTaskPermissionName() { return this.taskPermissionName; }
            }
            """);
        source.Write(service + "CommandWrapperBuilder.java", """
            package org.apache.fineract.commands.service;
            import static org.apache.fineract.commands.domain.CommandWrapperConstants.CREATE;
            import static org.apache.fineract.commands.domain.CommandWrapperConstants.UPDATE;
            import static org.apache.fineract.commands.domain.CommandWrapperConstants.BOOK;
            import org.apache.fineract.commands.domain.CommandWrapper;
            public class CommandWrapperBuilder {
                private String actionName, entityName, json;
                private Long entityId;
                public CommandWrapperBuilder createBook() {
                    this.actionName = CREATE;
                    this.entityName = BOOK;
                    return this;
                }
                public CommandWrapperBuilder updateBook(Long id) {
                    this.actionName = UPDATE;
                    this.entityName = BOOK;
                    this.entityId = id;
                    return this;
                }
                public CommandWrapperBuilder selectAction(String action) {
                    this.actionName = action;
                    this.entityName = BOOK;
                    return this;
                }
                public CommandWrapperBuilder withJson(String text) { this.json = text; return this; }
                public CommandWrapper build() { return new CommandWrapper(this.actionName, this.entityName, this.entityId); }
            }
            """);
        source.Write(service + "PortfolioCommandSourceWritePlatformService.java", """
            package org.apache.fineract.commands.service;
            import org.apache.fineract.commands.domain.CommandWrapper;
            public interface PortfolioCommandSourceWritePlatformService {
                Object logCommandSource(CommandWrapper wrapper);
            }
            """);
        source.Write(service + "CommandService.java", """
            package org.apache.fineract.commands.service;
            import org.apache.fineract.commands.domain.CommandWrapper;
            import org.apache.fineract.useradministration.domain.AppUser;
            import org.springframework.stereotype.Service;
            @Service
            public class CommandService implements PortfolioCommandSourceWritePlatformService {
                private final Context context;
                private final Handler handler;
                CommandService(Context context, Handler handler) { this.context = context; this.handler = handler; }
                public Object logCommandSource(CommandWrapper wrapper) {
                    final AppUser user = context.authenticatedUser(wrapper);
                    final String permission = wrapper.getTaskPermissionName();
                    user.validateHasPermissionTo(permission);
                    return handler.executeCommand(wrapper);
                }
                interface Context { AppUser authenticatedUser(CommandWrapper wrapper); }
                interface Handler { Object executeCommand(CommandWrapper wrapper); }
            }
            """);
        source.Write("core/src/main/java/org/apache/fineract/useradministration/domain/AppUser.java", """
            package org.apache.fineract.useradministration.domain;
            public abstract class AppUser { public abstract void validateHasPermissionTo(String permission); }
            """);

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
        Assert.Equal("CREATE_BOOK", (string?)Fact(create, JavaDocument.CommandPermissionRole)["value"]);
        Assert.Equal("UPDATE_BOOK", (string?)Fact(update, JavaDocument.CommandPermissionRole)["value"]);
        Assert.Equal("id", (string?)Fact(update, JavaDocument.CommandResourceRole)["value"]);
        Assert.Equal(service + "CommandService.java", (string?)Fact(update, JavaDocument.CommandGuardRole)["location"]!["path"]);
        var groups = ReviewBundles.InventoryList(inventory, new(Selection: "comprehensive", Grouping: "implementation"))["groups"]!.AsArray();
        Assert.Equal(2, groups.Count);
        var grouped = Assert.Single(groups, group => (string?)group!["grouping_basis"] == "java_command_permission_guard")!;
        Assert.Equal(2, (int)grouped["review_count"]!);
        Assert.False((bool)grouped["verified"]!);
        Assert.Equal(new[] { (string)create["review_id"]!, (string)update["review_id"]! }.Order(StringComparer.Ordinal),
            grouped["review_ids"]!.AsArray().Select(id => (string)id!).Order(StringComparer.Ordinal));
        Assert.Contains(grouped["members"]!.AsArray(), member => (string?)member!["permission"]?["value"] == "UPDATE_BOOK" &&
            (string?)member["resource_selector"]?["value"] == "id");

        source.Write(service + "AlternateCommandService.java", """
            package org.apache.fineract.commands.service;
            import org.apache.fineract.commands.domain.CommandWrapper;
            import org.springframework.stereotype.Service;
            @Service
            public class AlternateCommandService implements PortfolioCommandSourceWritePlatformService {
                public Object logCommandSource(CommandWrapper wrapper) { return null; }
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
