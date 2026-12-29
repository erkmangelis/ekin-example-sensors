# Sensor monitoring: an Ekin example

Monitoring for a site full of sensors, built with [Ekin](https://getekin.dev) 1.5.0 as an example
and a lab test of the template. Devices (cold room probes, a freezer, a server room climate sensor,
an air quality sensor, a power meter) send readings every few seconds with keys of their own. People
watch the values move live, read charts of any range from an hour to a year, and get alert emails
when a value stays out of range or a device goes silent. Operators acknowledge alerts; admins add
devices, set rules and add people. The site and its devices are made up.

What it had to do: [docs/needs.md](docs/needs.md). What fit in Ekin and what did not:
[docs/findings.md](docs/findings.md).

![The live dashboard](docs/screenshots/dashboard.png)

## Try it

With [Docker Desktop](https://www.docker.com/products/docker-desktop/) running, from this folder:

```bash
docker compose -f compose.demo.yaml up --build
```

Open <http://localhost:8080>. The first build takes a few minutes. Every browser tab gets its own
copy of the sample site (its own PostgreSQL database with TimescaleDB) with a fresh day of readings,
and the page plays the six devices: each sends its readings to the real ingest endpoint with its own
key every five seconds. Sign in as the admin or the operator in one click, then open **Devices** in
the top bar and push Cold room 1 out of range: two minutes later its rule opens an alert, the
dashboard turns red and an email lands under **Emails**. Close the tab to start fresh; nobody sees
what anyone else did. Stop with `Ctrl+C`; nothing is kept. Port 8080 taken?
`DEMO_PORT=8090 docker compose -f compose.demo.yaml up --build`.

| | |
| --- | --- |
| ![A device's chart and rules](docs/screenshots/device.png) | ![Alerts, open and closed](docs/screenshots/alerts.png) |
| ![The simulated devices](docs/screenshots/simulator.png) | ![The alert email, caught by the demo](docs/screenshots/emails.png) |

## How it was made

```bash
ek new Sensors --auth identity --db postgres --email smtp --jobs hangfire --realtime \
  --timeseries --cache memory --agents claude
```

The first commit is that output, untouched, so `git diff` from it shows everything added for
monitoring. Why each option: [docs/findings.md](docs/findings.md#the-command-and-why). Devices and
their keys live in `src/Sensors.Api/Features/Devices/`, readings, summaries and charts in
`src/Sensors.Api/Features/Readings/`, alerts in `src/Sensors.Api/Features/Alerts/`, the web app in
`web/` and the demo-only parts in `src/Sensors.Api/Demo/` and `web/src/demo/`. The slim bar on top
of the app is demo-only; it tells the same story inside the app and can be hidden.

## Develop

The rest of this file is Ekin's own guide to the generated API, kept as it came, with monitoring in
place of Ekin's notes example. Build the web app once with `cd web && npm ci && npm run build`
(or run `npm run dev` beside the API for hot reload).

### Run it

```bash
cp .env.example .env                 # set POSTGRES_PASSWORD
docker compose up -d db
dotnet user-secrets set ConnectionStrings:Default "Host=localhost;Database=app;Username=app;Password=<the same password>" --project src/Sensors.Api
dotnet run --project src/Sensors.Api
```

Open <http://localhost:5080/scalar> for the API reference. Health: `/health/live` and `/health/ready`.
[docs/api.md](docs/api.md) covers paging, filtering, concurrent edits and safe retries, and
[docs/background-work.md](docs/background-work.md) covers work that runs outside requests.
[docs/time-series.md](docs/time-series.md) covers devices, ingestion, the minute and hour summaries,
charts, retention and alerts.
[docs/realtime.md](docs/realtime.md) covers SignalR, server-sent events and WebSockets.
[docs/outbound-http.md](docs/outbound-http.md) covers calling other services safely.
[docs/caching.md](docs/caching.md) covers HybridCache, output caching and how fresh cached data is.
[docs/analyzers.md](docs/analyzers.md) covers the project's own code rules (EK0001 and on).
[docs/localization.md](docs/localization.md) covers answering in English, Turkish or another language,
and [docs/feature-flags.md](docs/feature-flags.md) turning features on and off without a deploy.

### Sign in

Sign-up is closed (`Identity:AllowRegistration` is false): an admin adds people with
`POST /v1/admin/team` `{ "email": "...", "role": "operator" }`, and they get an email with a code to
set their password through `POST /v1/auth/resetPassword`. The first admin comes from the
development seed or the SQL below.

1. `POST /v1/auth/login` returns an access token and a refresh token. Send `Authorization: Bearer <accessToken>`.
2. `POST /v1/auth/refresh` with the refresh token when the access token expires (after 60 minutes).

Two-factor sign-in with an authenticator app is built in: `POST /v1/auth/manage/2fa` returns a
shared key for the app, and the same endpoint with `{ "enable": true, "twoFactorCode": "..." }`
turns it on and returns recovery codes. After that, `/login` needs `twoFactorCode` or
`twoFactorRecoveryCode` as well.

Passkeys: a signed-in user calls `POST /v1/auth/passkeys/creation-options`, passes the result to
`navigator.credentials.create()`, and posts the credential to `POST /v1/auth/passkeys`. To sign in,
`POST /v1/auth/passkeys/request-options`, `navigator.credentials.get()`, then
`POST /v1/auth/passkeys/login`. Send cookies on both calls of each pair. If the frontend and the API
are on different hosts of one site, set `Passkeys:ServerDomain` to the site (for example `example.com`).

Browser frontends on the same site (for example a Next.js app on `app.example.com` calling
`api.example.com`) should use a cookie session instead of tokens:

1. `POST /v1/auth/login?useCookies=true`. The session cookie is HttpOnly, Secure, SameSite=Strict.
2. `GET /v1/auth/antiforgery`, then send its `token` in the `X-CSRF-TOKEN` header on every
   POST, PUT, PATCH and DELETE. Requests made with the cookie and without the token get 400.
3. `POST /v1/auth/logout` ends the session.

If the frontend calls the API from another origin, list it in `Cors:AllowedOrigins` and set
`Cors:AllowCredentials` to `true`. A frontend that proxies the API under its own origin needs neither.

Account security: passwords found in data breaches are refused; `GET /v1/auth/sessions` lists the
signed-in devices and `DELETE /v1/auth/sessions/{id}` ends one; changing the email, two-factor
settings, passkeys or API keys more than five minutes after signing in answers 403
`reauthentication_required` until the client posts the password to `POST /v1/auth/reauthenticate`.
Outside Development the app needs `DataProtection:Certificate`
(`bash scripts/dataprotection-certificate.sh`). Security events go to the `Sensors.Security` log
category. All of it: [docs/account-security.md](docs/account-security.md).

To get the sample accounts (`admin@example.com`, `operator@example.com`), six devices with a day of
readings and their alert rules, set a password in user secrets before the first run: `dotnet user-secrets set DevelopmentSeed:UserPassword "<password>" --project src/Sensors.Api`.


### Email

In Development, email is written to the console log (`Email:Transport` is `Log`). To see real
messages, start Mailpit and point the app at it, then open <http://localhost:8025>:

```bash
docker compose --profile mail up -d mailpit
dotnet user-secrets set Email:Transport Smtp --project src/Sensors.Api
dotnet user-secrets set Email:Smtp:Host localhost --project src/Sensors.Api
dotnet user-secrets set Email:Smtp:Port 1025 --project src/Sensors.Api
dotnet user-secrets set Email:Smtp:Security None --project src/Sensors.Api
```

In production, set `EMAIL_FROM` and the `SMTP_*` values in `.env`. The messages themselves live in
`src/Sensors.Api/Infrastructure/Email/EmailTemplates.cs`.

### Roles and permissions

Endpoints check permissions; roles grant them. `src/Sensors.Api/Features/Auth/Permissions.cs`
lists both: `admin` can do everything, `operator` watches and acknowledges alerts, `auditor` can
read everything. Admin endpoints live under `/v1/admin`, for example `GET /v1/admin/users`.
The roles are seeded by the migrations. Admins change a user's roles with
`PUT /v1/admin/users/{id}/roles`; the change applies from the user's next sign-in. To make the first
admin, add the role in the database:

```sql
INSERT INTO "AspNetUserRoles" ("UserId", "RoleId")
SELECT u."Id", r."Id" FROM "AspNetUsers" u, "AspNetRoles" r
WHERE u."NormalizedEmail" = upper('you@example.com') AND r."Name" = 'admin';
```

The development seed user `admin@example.com` is an admin.

### API keys

Scripts and other services call the API with a key instead of a user session. A signed-in user
creates one, and the response shows the key once:

```http
POST /v1/api-keys
{ "name": "Nightly report", "scopes": ["monitoring:read"], "expiresInDays": 90 }
```

Send it as the `X-Api-Key` header. A key acts as its owner, with no more than the owner's own
permissions, and only within its scopes (`monitoring:read`: devices, charts, exports and alerts). It
never writes, and it never reaches `/v1/api-keys` or `/v1/admin`. Only a SHA-256
hash is stored. `POST /v1/api-keys/{id}/rotate` issues a replacement and keeps the old key working
for `overlapHours` (default 0), and `DELETE /v1/api-keys/{id}` revokes it.

### Profile and preferences

`GET /v1/me` returns the signed-in user's id, email, roles, permissions and profile, so a frontend
can shape its UI in one call. `PUT /v1/me/profile` replaces the profile: `displayName`, `timeZone`
(IANA, such as `Europe/Istanbul`), `locale` (such as `tr-TR`) and `theme` (`system`, `light` or
`dark`). Users without a saved profile get UTC, `en` and `system`.

## Test it

```bash
dotnet build
dotnet format --verify-no-changes
dotnet test
```

Integration tests start a throwaway PostgreSQL container with Testcontainers, so Docker must be running.
CI (`.github/workflows/ci.yml`) runs the same commands with warnings as errors, then starts the
container and runs the k6 load test in `loadtest/` against it ([docs/load-testing.md](docs/load-testing.md)).
`.github/workflows/security.yml` and `codeql.yml` check for vulnerable packages, leaked secrets
and code flaws ([docs/security-scanning.md](docs/security-scanning.md)).

## Layout

```text
src/Sensors.Api/
  Program.cs              composition root
  Infrastructure/         options, ProblemDetails, OpenAPI, rate limits, CORS, security headers, telemetry,
                          health, languages, feature flags
  Infrastructure/Idempotency/  Idempotency-Key handling for retried writes
  Infrastructure/Http/    clients for other services: timeouts, retries, allowed hosts
  Infrastructure/Jobs/    background work: the scoped background loop and Hangfire jobs
  Infrastructure/Caching/ HybridCache and output caching setup
  Infrastructure/Email/   email transports (SMTP, development log) and message templates
  Common/                 shared types: paging, sorting, record metadata, soft delete
  Resources/              messages in English (Messages.resx) and Turkish (Messages.tr.resx)
  Features/Devices/       devices, their keys (the Device sign-in scheme) and their endpoints
  Features/Readings/      ingestion, readings in a TimescaleDB hypertable, minute and hour summaries, charts, retention
  Features/Alerts/        alert rules, the evaluator, alert emails and acknowledgement
  Features/Realtime/      SignalR hub, server-sent events and the WebSocket protocol
  Features/Auth/          ASP.NET Core Identity setup, email senders, closed sign-up and adding team members
  Data/                   AppDbContext, entity configuration, audit interceptor, migrations, development seed
  Features/Audit/         audit history endpoints
  Demo/                   demo-only: a database per visitor (off unless Demo:Enabled)
src/Sensors.Analyzers/  the project's own code rules, with code fixes in Sensors.Analyzers.CodeFixes
tests/Sensors.Api.UnitTests/
tests/Sensors.Api.IntegrationTests/
tests/Sensors.Analyzers.Tests/
loadtest/                 k6 load test
web/                      the web app (React, Vite), built into src/Sensors.Api/wwwroot
```

Add a feature as a new folder under `Features/` with its own endpoints, contracts and storage, and
register it in `Program.cs` the way Devices is.

## Ship it

`docker compose up -d --build` runs the production image locally. [docs/deployment.md](docs/deployment.md)
covers the Raspberry Pi or VPS setup with HTTPS through a Cloudflare Tunnel.
[docs/database.md](docs/database.md) covers migrations, the migration bundle and backups, and
[docs/dapper.md](docs/dapper.md) hand-written SQL for a hot read path.

## Secrets

Nothing secret lives in the repository. Development uses user secrets; containers read environment
variables from `.env`, which git ignores. The app refuses to start when a required setting is
missing or invalid.

## Update from the template

`template-origin.json` records the template version and options this project was generated with.
With the [`ek` tool](https://github.com/erkmangelis/dotNET-Template/blob/main/docs/cli.md), run
`ek update` on a clean git working tree to take a newer template version's changes: it merges them
into your files, marks conflicts for review and never overwrites what you changed.
