# C# handoff validation

These four ASP.NET Core projects cover 32 cases from PR #11. They execute route handlers and Minimal API delegates in-process with an in-memory logger. No server or external service is required.

Use the .NET 11 SDK, Python 3 and an Appsectarium build from PR #11 or later. From the repository root, run:

```sh
python3 benchmarks/csharp-handoff/verify.py --scanner /path/to/appsectarium
```

The runner builds and executes all four apps, compares the recorded outputs, and checks the default three-hop and explicit four-hop inventories. It verifies that the Comprehensive handoff view includes each review ID exactly once. CatalogViewer's TwoRoutes case reaches the same logger through two equal-length call paths. Both IDs must appear in one handoff group. Build artifacts and scanner output go into temporary directories.

For a skill session, scan each project under [apps](apps) separately so its startup registrations and source paths stay in scope. [outcomes.csv](outcomes.csv) contains the 32 rows. The `first`, `second` and `empty` columns hold the logged messages for each test input. The `expected_messages` column summarizes the runtime observations. The `three_hops` and `four_hops` columns give the expected scanner states. Two nullable receiver cases remain conditional, and the four-call case requires the higher limit.
