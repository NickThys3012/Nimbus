# Nimbus – Architecture

This document describes the current architecture of Nimbus: a .NET API
following Clean Architecture, paired with an Angular single-page app.

## High-level overview

```
┌─────────────────────────┐        HTTP (JSON)        ┌──────────────────────────┐
│      Nimbus.Web          │ ───────────────────────▶ │       Nimbus.API          │
│  Angular 21 (standalone) │ ◀─────────────────────── │  ASP.NET Core (.NET 10)   │
└─────────────────────────┘                            └──────────────────────────┘
                                                                   │
                                                                   ▼
                                                        ┌──────────────────────┐
                                                        │   SQL Server (EF Core)│
                                                        └──────────────────────┘
```

- **Nimbus.Web** — Angular frontend, consumes the API over HTTP.
- **Nimbus.API** — ASP.NET Core Web API, structured as a set of Clean
  Architecture layers (see below), backed by SQL Server via EF Core.
- In **Development**, the API also serves the Angular app's built output
  directly (see [Dev hosting](#dev-hosting-angular--api)), so the two can run
  as a single process if desired — but they are normally run/iterated on
  separately (`ng build --watch` + API from Rider).

## Backend: Nimbus.API solution

The backend is split into layers, each its own project, following a
Clean Architecture / Onion Architecture style with dependencies pointing
inward toward `Nimbus.Domain`:

```
Nimbus.API (host)
 ├─ depends on → Nimbus.Application
 ├─ depends on → Nimbus.Infrastructure
 ├─ depends on → Nimbus.Logging
 └─ depends on → Nimbus.Observability

Nimbus.Infrastructure
 ├─ depends on → Nimbus.Application
 └─ depends on → Nimbus.Domain

Nimbus.Application
 ├─ depends on → Nimbus.Contracts
 └─ depends on → Nimbus.Domain

Nimbus.Contracts
 └─ depends on → Nimbus.Domain

Nimbus.Domain            (no dependencies — innermost layer)
```

### Nimbus.Domain
The innermost layer — plain entities, enums, exceptions, and repository
interfaces. No framework or infrastructure dependencies.

- `Entities/` — e.g. `User` (a domain entity deliberately kept separate from
  ASP.NET Core Identity's user model — see `Infrastructure/Identity`).
- `Entities/Base/BaseEntity` — common entity base.
- `Enums/` — e.g. `UserRole`.
- `Interfaces/` — repository abstractions, e.g. `IUserRepository`.
- `Exceptions/` — domain-specific exception types.

### Nimbus.Contracts
DTOs and mappers shared between `Nimbus.Application` and `Nimbus.API`
(and consumed indirectly by the Angular client via the generated OpenAPI
client — see [Frontend](#frontend-nimbusweb)).

- `DTOs/Features/Auth/` — `LoginRequestDto`, `LoginResponseDto`, `UserDto`.
- `Mappers/AuthMappers.cs` — mapping between domain entities and DTOs.

### Nimbus.Application
Application/business logic layer, using the **CQRS** pattern via **MediatR**,
with **FluentValidation** for request validation.

- `Features/<Feature>/Queries|Commands/<Name>/` — each use case is a folder
  containing its `Query`/`Command`, `Handler`, and `Validator`
  (e.g. `Features/Auth/Queries/GetUserByEmail/`).
- `Common/Behaviours/ValidationBehaviour` — a MediatR pipeline behaviour that
  runs FluentValidation validators automatically before every
  request/handler executes.
- `DependencyInjection.cs` (`AddApplication`) registers MediatR handlers
  (scanned from this assembly) and FluentValidation validators (scanned from
  `Nimbus.Contracts`), plus the validation pipeline behaviour.
- `Common/Ownership/` — the owner-scoping foundation for user-owned entities
  (see [owner-scoping.md](owner-scoping.md)).
- `Features/Balloons/` — a user-owned reference-data feature (see [balloons.md](balloons.md)).
- `Features/Pilots/` — a user-owned reference-data feature (see [pilots.md](pilots.md)).
- `Features/GoNoGoThresholds/` — per-user Go/No-Go limits with a read-only global default (see [go-no-go-thresholds.md](go-no-go-thresholds.md)).
- `Features/Profile/` — per-user profile: operator name and PIC weight (see [profile.md](profile.md)).
- `Features/LaunchLocations/` — a user-owned reference-data feature (see [launch-locations.md](launch-locations.md)).

### Nimbus.Infrastructure
Implements interfaces defined in `Nimbus.Application`/`Nimbus.Domain` using
concrete technology: EF Core, ASP.NET Core Identity, health checks.

- `Persistence/AppDbContext` — EF Core `DbContext` (SQL Server).
- `Persistence/Repositories/UserRepository` — `IUserRepository` implementation.
- `Persistence/DatabaseMigrator` — applies EF Core migrations at startup.
- `Persistence/IdentitySeed` — seeds initial Identity users/roles.
- `Identity/ApplicationUser`, `Identity/RefreshToken` — ASP.NET Core Identity
  user model and refresh-token storage (kept separate from the `Domain.User`
  entity by design).
- `Identity/TokenService` — issues/validates JWT access tokens and refresh
  tokens.
- `Services/CurrentUserService` — exposes the current authenticated user to
  the application layer.
- `DependencyInjection.cs` (`AddInfrastructure`) wires up EF Core, Identity,
  health checks, and infrastructure services.

### Nimbus.Logging
Centralizes Serilog configuration.

- `DependencyInjection.cs` (`AddLogging`, on `IHostBuilder`) configures
  Serilog: console + rolling file sinks always, plus an optional Grafana
  Loki sink when `Loki:Url` is configured. Enriches logs with machine name,
  thread id, and log context.

### Nimbus.Observability
Application-specific metrics for Prometheus.

- `Services/PrometheusBusinessMetrics` — implements `IBusinessMetrics`
  (defined in `Nimbus.Application`) to record custom business metrics.
- `DependencyInjection.cs` (`AddObservabilityMetrics`) registers the metrics
  service. HTTP-level metrics (`http_requests_received_total`,
  `http_request_duration_seconds`, etc.) are wired separately via
  `prometheus-net`'s `UseHttpMetrics()`/`MapMetrics()` in `Program.cs`.

### Nimbus.API (host)
The ASP.NET Core entry point (`Program.cs`) that composes everything above:

- **Auth**: JWT bearer authentication (`Jwt:*` config), role/claim mapping,
  `[Authorize]`-ready.
- **API docs**: `Microsoft.AspNetCore.OpenApi` (`AddOpenApi`/`MapOpenApi`,
  spec served at `/openapi/v1.json`) with **Scalar** as the interactive
  docs UI (`MapScalarApiReference`, served at `/scalar`).
- **Health checks**: `/health` and `/health/ready` (same SQL Server +
  `AppDbContext` checks today; `/health/ready` is the deploy-gate endpoint
  polled by `cd.yml` after a container swap), formatted via
  `AspNetCore.HealthChecks.UI.Client`.
- **Metrics**: Prometheus scraping endpoint at `/metrics`.
- **Middleware pipeline** (in order): custom `ExceptionHandlingMiddleware` →
  Serilog request logging → HTTPS redirection/HSTS → static files → HTTP
  metrics → authentication → authorization → health checks → OpenAPI/Scalar
  → controllers → metrics → SPA fallback (`index.html`).
- **Startup tasks**: applies EF Core migrations and seeds Identity users on
  boot.
- **Controllers**: thin controllers (`Controllers/AuthenticationController`)
  that delegate to MediatR (`ISender`) for queries/commands, and directly use
  Identity's `UserManager`/`TokenService` for login/refresh/logout (auth
  itself isn't yet routed through the CQRS pipeline).

#### Dev hosting (Angular + API)
In `Development`, `Program.cs` points the API's `WebRootPath` (and
`WebRootFileProvider`) at `Nimbus.Web/dist/Nimbus.Web/browser` if that folder
exists, and falls back unmatched routes to `index.html`
(`MapFallbackToFile`). This lets the API serve the Angular build directly —
run `ng build --watch` in `Nimbus.Web` and hit the API's own port
(`http://localhost:5214`) to see the SPA. In production, the API's `.csproj`
has an MSBuild target (`PublishAngular`) that runs `npm ci` + `ng build` and
copies the output into `wwwroot` as part of `dotnet publish`.

## Frontend: Nimbus.Web

Angular 21, **standalone components** (no `NgModule`s in application code),
built with the modern `@angular/build` (esbuild-based) builder.

- `src/app/Nimbus.ts` / `.html` / `.css` — root component
  (`<Nimbus-root>`), hosts `<router-outlet>`.
- `src/app/Nimbus.config.ts` — the `ApplicationConfig` (`nimbusConfig`)
  bootstrapped in `main.ts`. Registers router, HTTP client, and the
  generated API client's DI requirements (see below).
- `src/app/Nimbus.routes.ts` — route table; feature pages are lazy-loaded
  via `loadComponent`.
- `src/app/pages/<feature>/` — routed, standalone page components
  (e.g. `pages/user-by-mail/`).

### Generated API client
Rather than hand-writing HTTP calls and DTOs, the Angular app generates a
typed client from the API's OpenAPI spec using
[`openapi-typescript-codegen`](https://github.com/ferdikoomen/openapi-typescript-codegen)
(`--client angular`), producing **RxJS Observable–based** services and
models.

- **Location**: `src/app/core/api-client/` — models, services
  (`AuthenticationService`, etc.), and core request plumbing
  (`BaseHttpRequest`, `AngularHttpRequest`, `OpenAPI` config, `ApiError`).
  This directory is generated (marked "do not edit") but **committed to
  git**, not gitignored.
- **Regeneration**: `npm run generate:api` downloads the live spec from the
  running dev API (`http://localhost:5214/openapi/v1.json`) and re-runs the
  generator. The API must be running locally to regenerate. See
  `Nimbus.Web/README.md` for the full workflow.
- **DI wiring**: the generated client's `NgModule` (`NimbusApiClient`) isn't
  imported (the app is standalone), so `Nimbus.config.ts` explicitly
  provides what the generated services need: `provideHttpClient()`, the
  `OpenAPI` config token, and `BaseHttpRequest → AngularHttpRequest`.

### Signals layer over the generated client
Since the generator only produces Observable-based services, a thin
hand-written layer converts them to Angular **signals** for the rest of the
app to consume, without ever editing generated files:

- `src/app/core/auth/auth.store.ts` (`AuthStore`) — example/current pattern:
  - **Mutations** (`login`, `logout`, `refresh`) — one-off actions: call the
    generated Observable method, `.subscribe()`, push results into writable
    `signal()`s (`accessToken`, `email`, `role`, `isLoading`, `error`), with
    `isAuthenticated` as a `computed()`.
  - **Reactive queries** (`userLookup`) — use `rxResource()` from
    `@angular/core/rxjs-interop`, wrapping the generated
    `getApiAuthentication` call. Driven by a `lookupEmail` signal; exposes
    `.value()`, `.isLoading()`, `.error()`, `.hasValue()` as signals that
    automatically refetch when `lookupEmail` changes.

This is the pattern to extend for any future generated service that needs
to be consumed reactively via signals.

## Cross-cutting concerns

- **Validation**: FluentValidation validators live alongside their
  request/query/command in `Nimbus.Application`, and run automatically via
  the MediatR `ValidationBehaviour` pipeline.
- **Logging**: Serilog (console + rolling file, optional Loki sink),
  configured centrally in `Nimbus.Logging` and applied via
  `builder.Host.AddLogging()` in `Program.cs`.
- **Metrics**: Prometheus (`prometheus-net`) for HTTP metrics, plus custom
  business metrics via `IBusinessMetrics`/`PrometheusBusinessMetrics`
  (`Nimbus.Observability`), exposed at `/metrics`.
- **Health checks**: SQL Server + EF Core `DbContext` checks at `/health`
  and `/health/ready`.
- **Auth**: JWT bearer tokens (access + refresh), issued/validated by
  `TokenService`, backed by ASP.NET Core Identity (`ApplicationUser`,
  roles). Refresh tokens are set as an HTTP-only, secure, `SameSite=Strict`
  cookie.
- **Object storage**: `IObjectStorageService` (Domain) /
  `S3ObjectStorageService` (Infrastructure, over `AWSSDK.S3`) abstracts the
  self-hosted MinIO store used for flight images/tracks/exports and map
  tiles — see [`docs/object-storage.md`](object-storage.md).

## Snapshot, not join (flight reference values)

A flight preparation **copies** the reference values it was planned with instead of reading them through a foreign key at
display time (issue #60):

| Copied onto the flight | From | When |
|---|---|---|
| `OfpOperatorName`, `OfpPicWeightKg` | the owner's profile (`UserProfile`) | on create |
| `EnvelopeWeightKg`, `BasketWeightKg`, `BurnerWeightKg`, `CylindersWeightKg` | the picked balloon | on create, and whenever the balloon is picked on a not-yet-saved flight |
| `OfpEquipmentWeightPerPassengerKg` | the owner's OFP settings (or the 7 kg default) | on create only (server-owned) |

**Why not join?** A flight's paperwork (load calculation, OFP, PDF) is a historical record. Pilots routinely change their
reference data: a burner is replaced, a basket swapped, a new operator name, a different equipment allowance. With a join,
every such edit would silently rewrite the figures of every past flight, so a flown flight's paperwork would no longer show
what was actually planned and assessed. Copying freezes the values at the moment of planning; `BalloonId` is kept only to
name the balloon. The trade-off (a deliberate one) is that a correction to a balloon is not propagated to existing flights;
the pilot re-picks the balloon on that flight and confirms the replacement.

How it is enforced:

- **Server.** `CreateFlightPreparationCommandHandler` takes the snapshot: values the request leaves empty are filled from the
  caller's own profile and own balloon (read through `IBalloonService` as a non-admin caller, so another user's balloon id
  snapshots nothing), and the equipment weight always comes from the caller's own OFP settings. Updates never re-read the
  balloon, profile or settings, and `FlightPreparationRepository.UpdateAsync` preserves the equipment-weight snapshot.
- **Form.** A new flight is pre-filled from the profile ("From your profile · editable for this flight") and re-snapshots the
  balloon weights on every pick. On a saved flight, changing the balloon opens **Replace the weights?** (saved vs. new
  weights); the weights change only on "Replace weights", "Keep saved weights" keeps the snapshot.
- **OFP total.** `FlightAssessmentDto.OfpTotalWeightKg` = basic total + passengers x the flight's snapshotted equipment weight
  (`OfpWeightCalculator`, the only home of that formula). The basic total, lift margin and verdict never include it.
- **Tests.** `FlightPreparationSaveTests` (Application), `FlightSnapshotTests` (API, real database: editing the balloon,
  profile and OFP setting afterwards leaves a stored flight untouched; user A never snapshots user B's data),
  `FlightPreparationRepositoryTests` and `FlightDetailReaderTests` (Infrastructure).
- **Existing rows.** Migration `FlightOfpEquipmentWeightSnapshot` back-fills each flight with its own owner's current OFP
  setting, else 7 kg. Older rows without a balloon-weight snapshot keep falling back to the balloon's current weights.

## Deleting users (admin console)

`DELETE /api/admin/users/{id}` (Admin only) hard-deletes an account. Rules:

- An admin cannot delete their own account (rejected server-side with 400, and the
  SPA control is disabled), and the last active Admin can never be deleted.
- **Personal data cascades**: the account, its roles, refresh tokens/sessions and
  any per-user settings are removed in one transaction. Access tokens stop
  validating because the account no longer exists.
- **Flights and shared data**: all Nimbus data is owned by exactly one user and is
  never visible to other users, so deleting an owner removes only that owner's
  own flights and their `{ownerId}/...` objects (see object-storage.md). Flights
  are never silently re-assigned to, or destroyed on behalf of, another user:
  once flights are persisted, a flight another user can still see (e.g. a future
  share) must make the delete fail with a conflict until it is unshared or
  transferred. The flight entity does not exist yet, so that guard is to be added
  with it; the current test covers the real cascade (personal data removed,
  other users' data and the login/email audit rows kept).
- Login-audit and email-send rows hold no foreign key to the user (masked IP and
  email snapshot only) and are intentionally retained for security review.

## Deployment

- **Pipeline**: `ci.yml` builds/tests on every PR and push to `main`; `cd.yml`
  triggers via `workflow_run` once CI succeeds on `main`, builds the `api`
  and `migrator` images on a GitHub-hosted runner (never on the VPS), pushes
  both to GHCR tagged `latest` and the commit SHA, then deploys over SSH
  gated by the `production` environment's required reviewer. See
  [`infra/VPS-SETUP.md`](../infra/VPS-SETUP.md#part-f-github-actions-cd-setup)
  for the one-time VPS/GitHub setup and the rollback procedure.
- **Deploy sequence**: pull the new images, run the `migrator` to
  completion, then replace only the `api` container — `sqlserver`, `minio`
  and the observability services are never restarted by a routine deploy. A
  failing migrator aborts the deploy with the previous `api` container still
  serving traffic. The swap is gated on `/health/ready` returning healthy;
  a failed check fails the workflow.
- **Rollback is image-only, not schema**: rolling back means setting
  `IMAGE_TAG` on the VPS back to the previous commit SHA and re-running
  `docker compose up -d` — the database is never rolled back with it.
  Because of that, **every EF Core migration must be additive and
  backward-compatible with the immediately previous release**: e.g. add a
  column in one release, drop it only in a later one — never both in the
  same release. A migration that isn't safe for the *previous* version of
  the code to run against is not a migration this pipeline can safely roll
  back from.

## Known gaps / not yet in place

- Authentication endpoints call `UserManager`/`TokenService` directly from
  the controller rather than going through MediatR commands/queries like
  the rest of the application layer.
- The Angular app's generated API client and signals wrapper currently only
  cover the `Authentication` feature (login/refresh/logout/get-by-email);
  the pattern will need to be repeated as more API features are added.
- No automated regeneration of the Angular API client (it's a manual,
  on-demand `npm run generate:api` step) — no build-time or CI enforcement
  that it's in sync with the API.
