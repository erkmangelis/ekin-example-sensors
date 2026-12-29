# Findings: building sensor monitoring with Ekin 1.5.0

This app is the third lab test of [Ekin](https://getekin.dev): devices that send data constantly,
live charts and alerts. It was picked because Ekin was not designed around it, to find what is
missing. The needs were written first ([needs.md](needs.md)), before looking at Ekin's options, so
the project decided and the template had to fit. Below is what fit, what was missing, what was in
excess and what was confusing.

Findings marked **(repeat)** also came up in
[booking](https://github.com/erkmangelis/ekin-example-booking/blob/main/docs/findings.md) or the
[support desk](https://github.com/erkmangelis/ekin-example-support-desk/blob/main/docs/findings.md),
with which one in brackets. A finding all three apps met is the strongest candidate for the next
Ekin release. Demo-only machinery is kept apart at the end, so it counts neither for Ekin nor
against it.

**The short answer: Ekin fit far better than expected.** `--timeseries` already brings a
TimescaleDB hypertable, idempotent batch ingestion, `time_bucket` and chunk retention. What it lacks
is a way for a device (not a person) to send, and the layers a monitoring product puts on top:
summaries for long ranges, and alerts.

## The command and why

```bash
ek new Sensors --auth identity --db postgres --email smtp --jobs hangfire --realtime \
  --timeseries --cache memory --agents claude
```

| Option | Why |
| --- | --- |
| `--timeseries` | Readings every few seconds from every device, charts from an hour to a year, old raw data dropped. |
| `--db postgres` | TimescaleDB is a PostgreSQL extension. |
| `--realtime` | Values on the dashboard move the moment a batch arrives; alerts appear without a reload. |
| `--jobs hangfire` | The minute and hour summaries every minute, alert emails sent once. Durable, because several instances would share it. |
| `--cache memory` | A device sending every 5 seconds must not cost a key lookup and a metric lookup each time. |
| `--auth identity` | Operators and admins sign in with email and password. |
| `--email smtp` | Alert and all-clear emails, and the code a new team member sets a password with. |
| `--agents claude` | The build was done by an AI agent, and the project's AGENTS.md rules are part of what was tested. |
| Left at none | Tenancy (one team, one company), billing, storage, search, AI, messaging. |

## Fine: what fit without a fight

- **`--timeseries` itself.** The hypertable in its own module context with its own migrations, the
  `unnest` batch insert with `ON CONFLICT DO NOTHING` (a resent batch stores nothing twice), the
  `time_bucket` query and the `drop_chunks` retention loop were all right and kept. The licence
  notes (Apache-2 only, `-oss` image) were accurate and saved a wrong turn into continuous
  aggregates.
- **Module database contexts.** A second context with its own migrations and history table worked
  for the two new summary tables too, and the demo could migrate it into each visitor's database.
- **Background work.** `ScopedBackgroundLoop` plus `IDistributedLock` made the alert evaluator a
  short class that runs on one instance at a time. `IRecurringJob` made the minute rollup a cron
  entry. `JobIdempotency.RunOnceAsync` made "each alert email once" a one-liner. **(repeat of a
  fine, support desk)**
- **Server-sent events.** The dashboard is one `EventSource`; the token in the query string, the
  bounded per-connection queues and the keep-alives were already there.
- **HybridCache.** Device keys and metric names cached for 30 seconds, removed on change, with the
  rules in `docs/caching.md` followed as written.
- **Roles and permissions.** A new `operator` role and three permissions (`monitoring.read`,
  `alerts.acknowledge`, `devices.manage`) were a few lines in `Permissions.cs` and one seeded role.
- **AGENTS.md as guard rails.** `TimeProvider` everywhere let the alert evaluator be pure and unit
  tested; `[LoggerMessage]`, ProblemDetails with codes and the analyzers kept the code consistent.
  **(repeat of a fine, both)**

## Missing: what had to be built by hand

1. **Devices cannot sign in.** Ekin has people (Identity) and API keys, but an API key belongs to a
   person: it dies with their account, acts with their rights and can be made by anyone signed in.
   A device needs a credential of its own that can only write its own readings. A `Device`
   authentication scheme was written: `dk_<lookup>_<secret>` keys stored hashed, a cached lookup,
   a constant-time check, rotation and revocation. Ekin's readings endpoint took a signed-in
   person instead. Suggest machine credentials in `--timeseries`, or API keys that can belong to
   a thing rather than a user.
2. **One rate limit for everyone behind an address.** The global limiter partitions by user or IP,
   so a site with 50 devices behind one router would share one budget, and the readings endpoint
   had no limit of its own. A per-device token bucket was added and devices skip the global limit.
   Suggest a per-credential partition in the rate-limit setup.
3. **No summaries for long ranges.** `time_bucket` over raw readings is fine for a day; a year at
   one reading every 5 seconds is six million rows per metric. Continuous aggregates would solve it
   but are Timescale License. A minute and an hour table, a rollup job with a late-arrival window
   and a progress row, retention per table, and `SeriesPlan` to choose the table for a range were
   written. Suggest shipping this tiering with `--timeseries`, since `-oss` users all meet it.
4. **Realtime has no audience between "one user" and "everyone".** **(repeat, support desk)** With
   a null user an event reaches every connection on the server, including users who should not see
   it. Here the connect policy was made to require `monitoring.read`, and a `RealtimeAudience`
   seam was added so the demo can keep visitors apart. Suggest audiences by permission and by
   organization.
5. **An API key could do more than its owner.** Ekin's API key handler gives a key its scopes but
   not its owner's roles, while monitoring reads are guarded by a permission. So either keys fail
   every permission check, or (as first written here) a user with no role at all could make a
   `monitoring:read` key and read everything. The key handler now adds the owner's role claims and
   the policy needs both the scope and the permission. Suggest Ekin do this in the key handler: a
   key should never exceed its owner. **This is a security finding worth fixing in Ekin itself.**
6. **No way to add people when sign-up is closed.** **(repeat, booking and support desk)** Booking
   closed sign-up by hand; the support desk had invitations only through organizations, with a
   code. Without `--tenancy` there is no invitation at all, so `POST /v1/admin/team` makes the
   account with a role and emails a password-reset code. Suggest a sign-up setting
   (open, closed, invite-only) and invitations that do not need organizations.
7. **Email layout.** **(repeat, both)** `EmailTemplates` renders one paragraph per line; the alert
   email (device, value, threshold, a button to the dashboard) needed its own layout class again.
8. **Front-end hosting.** **(repeat, both)** Static files, the SPA fallback, a CSP for app pages
   and the Node stage in the Dockerfile were copied over from the support desk a second time.
9. **CI's container job fails on a fresh `--email smtp` project.** **(repeat, both)** `ci.yml`
   does not write `EMAIL_FROM` and `SMTP_HOST` to `.env`. Fixed before the first push.

Alert rules and their evaluator are the product itself, not a gap in a general template, so they
are not counted as missing.

## Excess: what came along and was not needed

1. **The notes example is woven through everything.** **(repeat, both; the biggest cost every
   time)** Removing it changed or deleted 29 test files: idempotency, audit, caching, jobs, job
   restarts, real-time, localization, sessions, passkeys, API keys, feature flags, API versions,
   permissions, and the k6 load test. Ten docs keep notes as their example and got an "in this app"
   note on top. Suggest `--example none`, or infrastructure tests that bring a tiny test-only
   endpoint of their own.
2. **A second API version only for notes.** **(repeat, both)**
3. **The readings example is keyed by a free-text sensor id.** Real devices need a registered
   device, a key and metric names, so the table was dropped and recreated with a new key in the
   first migration. A device table in the example would have been kept.
4. **Open sign-up.** **(repeat, booking)** Right for SaaS, wrong for an internal tool. Closed here.

## Confusing: what cost time

1. **"Never set `CreatedAt` by hand" vs sample data.** **(repeat, both)** The sample alert rules and
   alerts need past times. The alerts keep their own `OpenedAt`; for devices and rules the sample
   data sets `CreatedAt` a month back itself, the one place that breaks the rule.
2. **A hypertable migration is hand-edited.** `create_hypertable` must be added to each generated
   migration by hand, and EF Core does not know the table is special. `docs/time-series.md` says
   so, which helped; a helper (`migrationBuilder.CreateHypertable(...)`) would make it hard to forget.
3. **Background work and multiple databases.** Loops and jobs open the configured database. Running
   them in every visitor's database (demo) needed a seam, `MonitoringScopes`. Only the demo needs
   it, but `--tenancy database` apps meet the same question.
4. **Dependabot opens failing PRs on day one.** **(repeat, both)** Turned off before the first push
   again (`open-pull-requests-limit: 0`, `dotnet-ef` majors ignored).

## What a real monitoring product still needs that this app does not do

Device provisioning in bulk, MQTT or LoRaWAN gateways, maps and floor plans, escalation (SMS, a
phone call, on-call rotas), maintenance windows that mute rules, and per-site access. They were left
out on purpose ([needs.md](needs.md)).

## Demo-only (not counted for or against Ekin)

So that every visitor can change anything without others seeing it:

- `Demo:Enabled` turns it on. Each browser tab gets its own PostgreSQL database with TimescaleDB,
  made with `CREATE DATABASE … TEMPLATE` from a template that holds the accounts, devices and rules
  (marked `IS_TEMPLATE` so TimescaleDB's workers leave it alone), then given a fresh day of
  readings and its summaries. The id is kept in the tab's `sessionStorage` and sent as
  `X-Demo-Session` (or `?demo=` on the event stream). Idle copies are dropped after 45 minutes.
- Rollups, retention and alert evaluation run in every live copy (`DemoMonitoringScopes`).
- Copies share ids, so events, cache keys and device rate limits are keyed by copy too.
- The page plays the six devices: every 5 seconds each posts to `POST /v1/ingest` with its own key.
  The **Devices** panel pushes one out of range or silences it.
- Emails go to an in-memory inbox per visitor (the **Emails** button), not out.
- The sign-in page offers both sample accounts in one click.
- The Ekin bar on top and its "How it's built" panel.

All of it lives in `src/Sensors.Api/Demo/` and `web/src/demo/`, and a real deployment leaves it off.
