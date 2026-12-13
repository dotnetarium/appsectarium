# Language and framework coverage

Appsectarium recognizes syntax and applies evidence checks in each language. A check can identify an input, an operation, a control, or a bounded connection between them. Whether a connection can be traced depends on the language, framework, and code shape. Use the scan's file coverage rows and the review's open checks when explaining what was assessed. [Read scan output](scanning.md#read-or-export-results)

| Source | What to look for |
| --- | --- |
| C#, Razor, Blazor, Web Forms | HTTP and RPC input, routing and authorization, database and file operations, rendering, serialization, and configuration. [C# and ASP.NET](#c-and-aspnet) |
| JavaScript, JSX, TypeScript, TSX, EJS, Vue | Browser and server inputs, HTML and navigation, SQL, filesystem access, and auth policy. JavaScript in EJS and scripts and template directives in Vue cite the original file. [JS and TS audit](https://github.com/dotnetarium/appsectarium/blob/main/docs/javascript-typescript-parity-audit.md) |
| Java | Servlet and Spring inputs and controller-to-service handoffs, JDBC and Spring Data, filesystem and archives, outbound HTTP, XML, deserialization, and security configuration. [Java audit](https://github.com/dotnetarium/appsectarium/blob/main/docs/java-parity-audit.md) |
| Kotlin | Spring MVC and Ktor request operands, bounded helper returns, Spring Data, JDBC, and deployment context for Ktor modules and method security. Rebuild older inventories when the CLI reports an analysis revision change. [Kotlin audit](https://github.com/dotnetarium/appsectarium/blob/main/docs/kotlin-parity-audit.md) |
| Go | HTTP and gRPC, database clients and ORMs, LDAP, processes, filesystem operations, templates, cookies, and transport policy. [Go verification](https://github.com/dotnetarium/appsectarium/blob/main/MIGRATION.md#go) |
| Rust | HTTP inputs and outputs for Axum, Actix, Warp, and Iron, database calls, filesystem, process and HTTP operations. Inventory work also covers allocation, archives, unsafe memory, parser availability, and credential policy. [Rust verification](https://github.com/dotnetarium/appsectarium/blob/main/MIGRATION.md#rust) |
| Python | Structural queries and a subset of semantic evidence, including selected Flask, FastAPI, Django, and DRF bindings. [Python audit](https://github.com/dotnetarium/appsectarium/blob/main/docs/python-parity-audit.md) |
| PHP and Blade | PHP source and template evidence with selected framework and binding support. [PHP audit](https://github.com/dotnetarium/appsectarium/blob/main/docs/php-parity-audit.md) |
| Ruby | Calls in Rails and the standard library, with direct request paths when bindings resolve. [Ruby and Rails](#ruby-and-rails) |
| C and C++ | Native API calls, operand and reachability facts, buffer checks, and broader native paths. [Native calls](#c-and-c-native-calls) · [Native port verification](https://github.com/dotnetarium/appsectarium/blob/main/MIGRATION.md#c-and-c) |

Structural queries use the managed parser and ast-grep matcher over UTF-8. Cross-file evidence uses supported bindings. For example, JS and TS resolve ES imports, CommonJS bindings, re-exports, TS path aliases, and npm and pnpm workspaces. Go can resolve import aliases, receiver fields, promoted methods, and local helpers across a scanned module. Rust uses discovered Cargo manifests and modules to resolve supported dependencies, receiver types, and helpers. [Cross-file coverage by language](https://github.com/dotnetarium/appsectarium/blob/main/docs/cross-file-coverage.md)

## C# and ASP.NET

| Source area | Evidence |
| --- | --- |
| Handler inputs and mutations | Action parameters and bindings for MVC and minimal APIs, gRPC, SignalR, and WCF. WCF needs a unique contract signature. Middleware and endpoint rules recognize route registration, authorization, antiforgery, and sensitive state changes. |
| Templates and response handling | `Html.Raw` and Blazor `MarkupString` with HTML text, attribute, URL, or JavaScript context. Web Forms inline output, request validation, and encoding. Response headers, filenames, body writes, log messages, and raw markup. |
| Files, uploads, and archives | Distinct destination filenames and written bytes, file access mode, multipart sources and limits, file-backed copy operations, and ZIP entry containment guards. Classic ASP.NET evidence includes request collections, uploads, script includes, and request-validation attributes. |
| Data access | EF context and set types across files, raw SQL, local text construction, ADO.NET and Dapper command text and binding, MongoDB filters, LDAP and XPath operands, and request-selected resource or model fields. |
| Serialization and execution | Legacy formatter types and their project compatibility settings, typed System.Text.Json, request-selected XML serializer types, Json.NET settings, XML resolvers, process executable and arguments, PowerShell, CodeDOM, and supported standalone serializers. |
| Destinations and controls | HTTP request destinations and dispatch, redirect controls, supported encoding, cookie and token configuration, CORS and proxies, identity, key derivation, encryption, and JWT signing. |

For supported Dapper calls, `CommandDefinition` and ADO.NET commands, the scanner checks explicit command mode separately from command text and parameter values. When the name resolves to a single fixed string, the review inventory records `fixed_csharp_procedure_name_only` in `admission_audit.closed_operands`. Both Value and Comprehensive skip that selection question. The proof applies only to the name at that call. The procedure body, parameter use and access policy remain unassessed.

The proof accepts literals and supported combinations of stable string bindings. A caller choosing between two different literals can still select a procedure, so that question remains open. Unknown explicit modes, reassigned names and appended text also remain open. ADO.NET mode binding checks direct initializers and adjacent assignments in the same block. See [SQL syntax coverage](scanning.md#sql-syntax-coverage) for the separate SQL file summary.

For literal Dapper text and simple inline anonymous objects, `dapper_placeholder_names_match` records an exact, case-sensitive match between visible `@name` placeholders and supplied property names. A separate argument alone earns no match. Driver behavior and runtime binding still need evidence. A supported conditional or switch with identifier-shaped literal results can supply `fixed_identifier_choices`. Confirm each choice against the application's approved mapping and caller permissions. Neither observation closes a review. See [SQL review evidence](review-cli.md#sql-review-evidence).

### Razor output reviews

Each `@Html.Raw` review uses the control linked to that output ID, expression and source range. Nearby controls remain visible in source excerpts. The review checks the exact output context, including attribute quoting, URL policy, JavaScript strings, template literals and JSON embedded in scripts. An observed encoder or serializer still requires verification of its identity, options and final use.

In HTML text, a complete expression made of ordinary or verbatim string literals, parentheses and string concatenation can close the fixed-value question in both queues. The inventory records `fixed_razor_string_expression` in `admission_audit.closed_operands` for these compositions. Plain literals remain validation evidence. An expression containing a model value stays open even when it begins and ends with quotes.

For a complete quoted JavaScript string, Value defers `Url.Action` and `Url.RouteUrl` calls with fixed names and no explicit values or `null`. The `razor_scalar_route_research` hint also covers an anonymous object containing at least one direct `Model.Property` read. Each read must resolve to a Boolean or integer property declared on a class or record in the same project, with a file-scoped namespace imported by the view. Other arguments must be simple literals. Ambiguous imports, inherited or nullable properties, locals, extra overload arguments and appended text stay in Value. Comprehensive keeps the original review IDs. Check the URL helper, ambient values, formatting and JavaScript encoding before closing a review.

For JavaScript arrays in `.cshtml`, the scanner can close a narrow list construction in both queues. For example, the following declaration and projection qualify when the default encoder and collection operations are unambiguous.

```cshtml
@using System.Text.Encodings.Web
@{ var labels = new List<string>(); labels.Add(Model.Title); }
<script>
    const titles = [@Html.Raw(string.Join(", ", labels.Select(x => $"'{JavaScriptEncoder.Default.Encode(x)}'")))];
</script>
```

The local list must be declared at the start of the first Razor code block. The separator must be a literal comma with optional spaces or tabs. Each projected element must contain only the encoded lambda parameter in single quotes. The JavaScript parser must place the whole projection alone in an array assigned to a variable or used as an object property. A different projection, a dynamic separator, a custom collection or projection method, or an unresolved encoder keeps the review open.

The original sink stays in scanner evidence. `admission_audit.closed_operands` records `default_javascript_encoder_quoted_list`, the exact expression and the encoder binding. The proof covers only the initial JavaScript array construction. Later uses of the strings require their own checks.

`review-inventory-list --group-by implementation` keeps separate review IDs. Within one view, repeated direct `Model.Property` reads with a simple `@model` declaration can share a navigation group for the same output context. Repeated HTML text reads such as `@Html.Raw(item.Price)` can also share a group inside one `@foreach (var item in Model.Items)` block. Separate loops and output contexts keep separate groups.

For a counted loop such as `@for (var i = 0; i < Model.Items.Count; i++)`, the first statement must bind the same collection and index, for example `var item = Model.Items[i];`. The citation points to that binding. A bare use of the local, including a reassignment or a by-reference argument, stops reuse for subsequent reads.

When class or record properties resolve uniquely, review bundles can cite the property declaration, collection and loop, and assignments from direct or awaited calls or a single member read such as `Title = row.Label`. The copy identifies where to look for the source value. A nested collection item must belong to the declaration containing the collection. A local initializer can supply a citation if the local reaches the assignment without a detected intervening write.

For a nested model such as `@model Page.Details`, the renderer keeps the outer type on constructors and parameters. It can also follow one property such as `Model.Current.Label`. When multiple top-level types share a name, the renderer checks the file-scoped namespaces and imports separately at the model declaration and the assignment. For a collection on a same-named parent model, it can use a unique view import from the view or an inherited `_ViewImports.cshtml`. Unresolved references do not supply a writer citation.

The renderer reuses matching source excerpts within a batch. Check each use separately, including alternative writers, the active formatter, its configuration and the final output context. These citations alone cannot establish runtime storage, retrieval or encoding.

Use `review-inventory-list --group-by contract` or `review-sweep` to find repeated calls to a Razor `@inject` service in HTML text. The `razor_injected_call` contract matches a direct member such as `row.Title` followed by positional Boolean literals. It preserves the declared type, method and ordered flags. Qualified type names can share a question across views in one project. Short names stay within the declaring view.

Check the service registration and overrides together, then verify each argument type, selected overload and complete output separately. A matching call does not prove encoding. Each review keeps its own ID and decision.

### Interpreting C# evidence

Inspect a path's recorded steps before relying on a `protected` label. An encoder can be associated with the same input elsewhere in the method. Paths through supported service and repository calls cite each call site and receiving parameter. Paths with branch-dependent evidence or unresolved bindings carry uncertainty. Parse recovery can report intact code while the coverage row stays `parse_failed`. C# review bundles can include routes, authorization settings, helpers and call sites, scoped project imports, and Razor model assignments or retrieval code. [C# and Razor audit](https://github.com/dotnetarium/appsectarium/blob/main/docs/dotnet-parity-audit.md)

## Ruby and Rails

Use `appsectarium scan . --format evidence`. The Ruby pass indexes classes, ancestry, and overrides before binding Rails calls. Impact scans can use surrounding files for that index. Bundles can cite a unique helper within the same class and one nested helper call.

The scan covers fixed-key `params`, render, send-file and redirect operations, supported Active Record and Arel patterns, filesystem operations, Marshal and YAML/Psych calls, Net::HTTP, and selected process calls. A direct path links exact input and operation evidence and records dispatch uncertainty. A local `params` binding, override, or ambiguous ancestry can prevent a link. Library observations cite their applicable load.

## C and C++ native calls

Use `appsectarium scan . --format evidence` for call and operand facts. The call-only schema, `mehscan.native-call-evidence/v1`, identifies call and validation rules, evidence IDs, enclosing functions, and source ranges. Mixed evidence for languages such as Ruby, PHP, Kotlin, C#, and ASP.NET templates uses `mehscan.source-evidence/v1`. Read `schema_version`, `coverage`, and `security_paths` when consuming mixed reports.

- **Calls and operands.** Buffer writes, external input, and format output observations record the applicable API spelling and argument positions. A buffer call can resolve through qualifications, namespace aliases, using declarations, and immutable function pointers. A `spelling_only` match carries less binding evidence than `file_local`.
- **Buffer checks.** Capacity validation cites a visible byte array and a fixed count or its own `sizeof`. A supported `strncpy` termination check cites a zero assignment on the same uninterrupted path in the same preprocessor branch. The call's tags and related evidence distinguish proven and unproven checks. These checks describe the destination and copy count. Source extent is a separate question.
- **Context.** `availability` describes preprocessor conditions. `reachability` records supported branch and exit reasoning and reports unknown flow for labels or unstructured jumps. `literals` records known, partial, or unknown operands. Unreachable observations remain visible with their reason.

Use `investigate native-call-sites` to look up a callee in context. [Source lookups](scanning.md#look-up-specific-evidence)
