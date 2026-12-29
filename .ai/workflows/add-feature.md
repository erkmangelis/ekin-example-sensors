# Workflow: add a feature

A recipe for a new feature with endpoints, storage and tests. Devices (`Features/Devices`) is the
worked example; copy its shape rather than inventing a new one.

1. **Agree on the behaviour.** Write down the endpoints (method, route, request, response, error
   cases) and who may call them before writing code. If the request is unclear, ask.
2. **Make the folder.** `src/Sensors.Api/Features/<Feature>/` holds the entity, the request and
   response contracts, the endpoints and the registration (`Add<Feature>` and `Map<Feature>Endpoints`
   extension methods, as `DeviceEndpoints.cs` has). Register them in `src/Sensors.Api/Program.cs`.
3. **Contracts.** Request records list only what a client may set, with DataAnnotations for
   validation. Responses never expose the entity itself.
4. **Endpoints.** Map them on a versioned group, return `TypedResults`, and answer errors with
   ProblemDetails whose text has an entry in `Resources/Messages.resx`.
5. **Access.** Require authorization: reads with a permission policy (as `MonitoringReaders`
   in `DeviceEndpoints.cs`), changes with `.RequirePermission(...)`. Answer 404 for an unknown id.
   A new action needs a permission in `Permissions.cs`.
6. **Storage.** Add the entity's configuration and a migration (`.ai/workflows/add-migration.md`).
7. **Tests.** Integration tests for the happy path, validation errors and forbidden access; unit
   tests for logic without HTTP. Follow `tests/AGENTS.md`.
8. **Docs.** Describe the feature where users of the API will look (`README.md` or a page in
   `docs/`), and update these agent files if the feature brings a rule others must follow.
9. **Check.** Run the commands in the root `AGENTS.md` and report the results.
