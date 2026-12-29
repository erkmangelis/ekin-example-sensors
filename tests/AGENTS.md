# AGENTS.md: tests

Rules for the test projects. The root `AGENTS.md` still applies.

## Projects

- `tests/Sensors.Api.UnitTests`: logic without HTTP or a database. Fast; no Docker.
- `tests/Sensors.Api.IntegrationTests`: the real API through `ApiFactory` (one running API per
  test run) and HTTP calls, as a client would make them.
  Needs Docker: Testcontainers starts PostgreSQL.
- `tests/Sensors.Analyzers.Tests`: the project's own analyzers (EK0001 and on), each with code that
  must and must not trigger it. See `docs/analyzers.md`.

## Writing tests

- Test behaviour through the public surface: HTTP calls in integration tests, public methods in
  unit tests. Do not test private methods or EF Core itself.
- Tests share one API and one database, so make every name, email and title unique
  (`Guid.NewGuid()`) and never assume a table is empty.
- Wait for background work with `Eventually.HoldsAsync`, never with `Task.Delay`.
- Control time through `TimeProvider` (`FakeTimeProvider` in unit tests), never through the clock.
- Every feature that touches monitoring data gets a test proving a caller without the permission
  (or a device key, or an API key without the scope) is refused (`DeviceTests` is the example).
  Sign users in with `TestUsers`; make devices with `Monitoring.CreateDeviceAsync`.
- A bug fix starts with a test that fails without the fix.
- Never skip, disable or delete a failing test to get a green build. Fix the cause, or stop and say
  what is failing.
