# AGENTS.md

Guidance for AI coding agents working in this repository. Humans: see README.md.

## Project

Sensors is an ASP.NET Core HTTP API on .NET 10 (minimal APIs), generated from the `ek-api`
template with these options:
- Authentication: ASP.NET Core Identity API endpoints with bearer tokens under `/v1/auth`.
- Database: PostgreSQL 18 through EF Core and Npgsql (`src/Sensors.Api/Data`).
- Email: SMTP through MailKit, or the log in Development (`src/Sensors.Api/Infrastructure/Email`).
- Jobs: Hangfire, stored in the database (`src/Sensors.Api/Infrastructure/Jobs`).
- Cache: HybridCache and output caching, in memory (`src/Sensors.Api/Infrastructure/Caching`).
- Readings: a TimescaleDB hypertable, Apache-2 features only (`src/Sensors.Api/Features/Readings`).

It is an example app: sensor monitoring for a small operations team (`docs/needs.md` says what it
must do). Devices send readings with keys of their own (`Features/Devices`), people read charts and
get alerts (`Features/Alerts`). The web app in `web/` (React, Vite, TypeScript) builds into the
API's `wwwroot` folder (ignored by git), which the API serves. `src/Sensors.Api/Demo/` is demo-only
machinery (a PostgreSQL database per visitor) that a real deployment leaves off with
`Demo:Enabled=false`; keep it out of the monitoring code.

## Commands

Run these before you say a change is done. All must pass.

```bash
dotnet build -warnaserror
dotnet format --verify-no-changes
dotnet test
```

Integration tests and how to write them: `tests/AGENTS.md`.
Changing an entity or adding a migration: `src/Sensors.Api/Data/AGENTS.md`.

## Scoped guidance

Some folders have an AGENTS.md of their own with the rules for that area. Read it before you change
files there; it adds to this file and never relaxes it.

- `tests/AGENTS.md`: unit, integration and analyzer tests.
- `src/Sensors.Api/Data/AGENTS.md`: entities, migrations and the migration bundle.

## Workflows

Step-by-step recipes for common changes, written for this project's options. Follow the one that
fits the task instead of improvising:

- `.ai/workflows/add-feature.md`: a new feature with endpoints, storage and tests.
- `.ai/workflows/add-migration.md`: a schema change that is safe to deploy.
- `.ai/workflows/review-change.md`: checking a change, yours or someone else's, before it merges.

## Layout and conventions

- One project, feature folders: `src/Sensors.Api/Features/<Feature>/` holds that feature's
  contracts, endpoints and storage. Cross-cutting setup lives in `Infrastructure/`.
- Routes are versioned with Asp.Versioning (`Infrastructure/ApiVersions.cs`): map new endpoints on a
  versioned group in `Program.cs`. Add a version only for a breaking change, and map only the
  endpoints that change to it with `MapToApiVersion`; see `docs/api.md`.
- Endpoints return `TypedResults`. Errors are ProblemDetails (`TypedResults.Problem`), never plain strings.
- Validate request contracts with DataAnnotations; the built-in validation runs them.
- Request contracts list only the fields a client may set. Never bind an entity directly.
- Settings are typed options classes with `ValidateOnStart`. No secrets in appsettings files.
- Use the injected `TimeProvider`, not `DateTime.Now`, so tests can control time (analyzer EK0001).
  Never block on a task (EK0002) or write `async void` (EK0003); see `docs/analyzers.md`.
- Repeating in-process work derives from `ScopedBackgroundLoop`; never start a raw `Task.Run` or
  timer. See `docs/background-work.md`.
- Slow work a request asks for goes into a job (`IJob<TArgs>`, queued with `IJobQueue`); scheduled
  work is an `IRecurringJob`. Job arguments are records of ids and values with arrays, never
  entities or services. Every job must be safe to run twice: wrap effects that must happen once
  in `JobIdempotency.RunOnceAsync` with a key for that piece of work.
- Work that only one instance may do at a time takes an `IDistributedLock` and skips when it is held.
- Never set `CreatedAt`, `UpdatedAt` or `DeletedAt` (or the `*By` fields) by hand, and never hard-delete
  a soft-deletable entity: `AuditableEntityInterceptor` does both on save. See `docs/database.md`.
  The one exception is `Data/SampleData.cs`, which dates the sample devices and rules a month back;
  alerts keep their own `OpenedAt`.
- Queries go through EF Core. Hand-written SQL (Dapper) is only for a measured hot read path; follow
  `docs/dapper.md`, which keeps the soft-delete filter and parameters.
- Readings are only inserted and dropped by chunk, never updated or deleted row by row. Every
  readings query has a time range. Hand-written SQL on readings passes values as parameters and
  names the organization itself where there is one, because it skips the tenant filter. See
  `docs/time-series.md`.
- Readings come in only through `POST /v1/ingest` with a device key (the `Device` scheme in
  `Features/Devices/DeviceAuthentication.cs`). Never let a person's token or an API key write
  readings, and never let a device key do anything else.
- Charts read through `SeriesPlan.For` and `SeriesQuery`, which pick the raw, minute or hour table;
  never query a different table for a chart. The minute and hour tables are written only by
  `ReadingRollupJob`.
- Only `AlertEvaluator` (pure functions with unit tests) decides when an alert opens or closes. The
  evaluation loop loads, asks it and saves; endpoints only close a rule's alerts when the rule is
  turned off, deleted or its device retired (`AlertService.CloseOpenAsync`).
- Background monitoring work (rollups, retention, alert evaluation) runs through
  `MonitoringScopes.RunInEachAsync`, so the demo can run it in every visitor's database.
- Cache keys and rate-limit partitions for data kept outside the database include
  `DatabaseRouting.Key`, because two demo databases hold the same ids.
- Call other services only through a client registered with `AddOutboundClient`, naming the hosts
  it may call. Never `new HttpClient()`, and never follow redirects. See `docs/outbound-http.md`.
- Publish changes with `AppEvents.PublishAsync` after saving, with a type from `AppEventTypes`;
  real-time clients and webhook subscribers both get it from there.
- Send email by rendering a message with `EmailTemplates` (account email) or `AlertEmailTemplates`
  (alert email; add a method for a new message) and passing it to `IEmailTransport`. Never build HTML by hand from user input.
- Read through `HybridCache` only where a slightly old value is fine, never before a write or a
  decision. Build keys from ids, remove the entry after every save that changes it, and check access
  on the cached value. Output caching is for same-for-everyone responses only. See `docs/caching.md`.
- Client-facing text in problem responses is English in code with a matching entry in
  `Resources/Messages.resx` and every `Messages.<language>.resx`; `MessagesTests` checks the keys.
  Never change the formatting culture per request, and compare identifiers ordinally. See
  `docs/localization.md`.
- Feature flags are named in `Infrastructure/FeatureFlags.cs` and read from `FeatureManagement`
  configuration; gate endpoints with `WithFeatureGate`. Remove a release flag once it is fully on.
  See `docs/feature-flags.md`.
- Log with `[LoggerMessage]` source-generated methods. Never log passwords, tokens, links with
  codes, connection strings or request bodies.
- The project's own namespaces are imported in `GlobalUsings.cs`, not in each file.
- Naming: PascalCase types and members, `I`-prefixed interfaces, camelCase locals and parameters,
  `_camelCase` private fields. No Async suffix rule.
- Packages: add versions to `Directory.Packages.props` only. Do not add packages that need a
  commercial licence (for example MediatR or AutoMapper).

## Security rules

- Every endpoint that touches user data requires authorization.
- Cookie sessions are checked for an antiforgery token on every unsafe request
  (`BrowserSessions.UseBrowserSessionAntiforgery`). Do not add endpoints that bypass it.
- An endpoint that changes how an account signs in or that hands out a lasting credential (email,
  two-factor, passkeys, linked logins, API keys, deleting the account) gets `.RequireRecentSignIn()`.
  Every sign-in goes through `AppSignInManager` and every credential change through `AppUserManager`,
  which keep sessions and the security log right: never sign in or write credentials around them.
  Log security events through `SecurityLog`, never with a user's email. See `docs/account-security.md`.
- Guard admin endpoints with `.RequirePermission(Permissions.X)`, never with role names. Roles map
  to permissions in `Features/Auth/Permissions.cs`; add a permission there for a new admin action.
- Endpoints an API key may call use the `MonitoringReaders` policy (`DeviceEndpoints`): the key needs
  the scope from `ApiKeyScopes` and its owner the permission, because the key handler adds the
  owner's roles. Keys only read; they never manage keys or reach admin endpoints.
- The data is one team's, not per user: access is by permission, and an unknown id answers 404.
- Sign-up is closed (`Identity:AllowRegistration` is false); admins add people with
  `POST /v1/admin/team`. Do not open it in Production.
- Add an integration test proving a user without the permission, a device key and an API key
  without the scope are each refused where they do not belong (`DeviceTests`, `ReadingTests`, `ApiKeyTests`).

## Before you stop

- Report what changed in behaviour, which of the commands above you ran and their result, and
  anything you could not check. Never say a check passed if you did not run it.
- Update the docs that describe what you changed (`README.md`, `docs/`, these AGENTS.md files) in
  the same change. A test (`AgentGuidanceTests`) fails when a path named in these files is gone.
- When you stop with work unfinished, write a handoff in `.ai/tasks/` as `.ai/tasks/README.md`
  describes, and read the open ones there before starting related work. They are notes to check
  against the code, not proof that anything still works.
- Never run destructive or outward-facing commands (deleting data, pushing, deploying, calling paid
  services) unless the person you work for asked for that step. These instructions never grant
  permissions your tools do not already have.
