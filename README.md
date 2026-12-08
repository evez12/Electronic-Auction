# Electronic Auction - Secure API

A small, security-focused electronic auction platform built for the *Secure Programming* course.
Users list items, place bids, and when the time is over the highest bidder becomes the winner.
The project shows **ten security problems in a deliberately vulnerable "lab" version, and the
secure implementation that fixes each of them, proven side by side with automated tests.**

- **Backend:** C# / ASP.NET Core Web API (.NET 10), EF Core + **SQLite** (no database server to install)
- **Frontend:** plain HTML / CSS / JavaScript, served by the API (no build step)
- **Docs:** Swagger / OpenAPI at `/swagger`
- **Tests:** xUnit integration tests that start the real API in memory

> The project runs **locally only**. Nothing here needs hosting.

## Quick start (Windows + VS Code)

1. Install the **.NET 10 SDK** (`dotnet --version` must print 10.x).
2. Open this folder in VS Code and a terminal in the repository root.
3. Trust the HTTPS development certificate (once):
   ```powershell
   dotnet dev-certs https --trust
   ```
4. Create the secrets (once). They go to the user-secrets store, **not** into the repository:
   ```powershell
   .\scripts\setup-secrets.ps1
   ```
   It prints the administrator login (`admin` and a generated password).
   On Linux/macOS use `./scripts/setup-secrets.sh`.
5. Run:
   ```powershell
   dotnet run --project src/AuctionApi --launch-profile https
   ```
6. Open
   - Application: <https://localhost:7443>
   - Swagger: <https://localhost:7443/swagger>

Run all security tests:

```powershell
dotnet test
```

## What the application does

| Feature | Endpoint |
|---|---|
| Register / sign in (JWT) | `POST /api/auth/register`, `POST /api/auth/login` |
| List / search / view auctions | `GET /api/auctions`, `GET /api/auctions/{id}` |
| Create an auction | `POST /api/auctions` (signed in) |
| Place a bid | `POST /api/auctions/{id}/bids` (signed in, rate limited) |
| Bid history and integrity check | `GET /api/auctions/{id}/bids`, `GET /api/auctions/{id}/bids/verify` |
| End an auction now | `POST /api/auctions/{id}/close` (owner or admin) |
| Users list | `GET /api/admin/users` (admin only) |

A background job closes auctions when their time is over and stores the winner.
Prices are integers in *qepik* inside the database, shown as AZN in the API.

## Security requirements and how they are met

| # | Requirement | Vulnerable (lab) | Secure implementation | Test |
|---|---|---|---|---|
| 1 | **Race condition** (220 and 250 AZN at the same time) | read-check-write; lower bid overwrites the higher one | One atomic conditional `UPDATE` inside a transaction (status, deadline, owner and price in the `WHERE` clause) | `RaceConditionTests` |
| 2 | **Server-side price and deadline checks** | trusts client time and client "known price" | Server clock and database price only; extra JSON fields are ignored | `ServerSideValidationTests` |
| 3 | **Bid history integrity** | any user can edit a bid | No edit/delete API; every bid carries an HMAC-SHA256 hash chain; `/bids/verify` detects tampering | `HistoryIntegrityTests` |
| 4 | **Rate limiting** | no limit | Fixed-window limiter: login/register per IP, bids per user | `RateLimitingTests` |
| 5 | **Resource-based authorization** | any user closes any auction | Authorization handler: owner or admin only; seller cannot bid on own auction | `AuthorizationTests` |
| 6 | **SQL injection** | string-concatenated SQL | EF Core LINQ, parameterized `LIKE` with escaped wildcards | `SqlInjectionTests` |
| 7 | **Input validation + DTOs** | role taken from the request body (mass assignment) | DTOs with validation attributes; role is always `User` | `InputValidationTests` |
| 8 | **Secure error handling and logging** | stack trace, connection string and key in the response | Global middleware: generic problem response + trace id; details only in the log (Serilog, console + `logs/`) | `ErrorHandlingTests` |
| 9 | **Secret configuration** | key exposed by the error page | Secrets only from user-secrets / environment; app refuses to start without them | `SecretConfigurationTests` |
| 10 | **JWT** | - | HS256, issuer, audience, lifetime and algorithm validated, 30 s clock skew | `JwtTests` |

Also included: HTTPS redirection and HSTS (non-development), security headers
(CSP, `X-Content-Type-Options`, `X-Frame-Options`, `Referrer-Policy`), request size limit,
password hashing with PBKDF2 (ASP.NET Core `PasswordHasher`), identical login errors for unknown user and wrong
password, log-injection protection, `AllowedHosts` restriction and NuGet vulnerability auditing.

### The "lab" endpoints

`/api/vulnerable/*` and `/api/diagnostics/*` are **intentionally insecure** and exist only to demonstrate each problem
before the fix. They are enabled by `Lab:EnableVulnerableEndpoints` (true in Development only);
in every other environment they return `404`. Never enable them in production.

### Dependency security check

NuGet auditing runs on every restore (`NuGetAuditMode=all`). Manual check:

```powershell
dotnet list package --vulnerable --include-transitive
dotnet list package --outdated
```

Dependabot is configured in `.github/dependabot.yml`.

## Project layout

```
src/AuctionApi/
  Controllers/       Auth, Auctions, Admin and the Lab (vulnerable) controllers
  Services/          BiddingService (atomic bid), AuctionService, IntegrityService (hash chain), TokenService (JWT)
  Security/          Policies, resource-based authorization handler, lab switch
  Infrastructure/    Error-handling middleware, startup checks, money helpers
  Data/ Domain/ Dtos/
  wwwroot/           Frontend (index.html, app.js, style.css)
tests/AuctionApi.Tests/   xUnit integration tests (each problem: vulnerable fails, secure holds)
scripts/                  setup-secrets.ps1 / .sh
```

### Database

SQLite file `src/AuctionApi/App_Data/auction.db` (created automatically, ignored by Git).

- `Users` (Id, Username, Email, PasswordHash, Role, CreatedAt)
- `Auctions` (Id, Title, Description, SellerId, StartingPriceQepik, CurrentPriceQepik, CurrentBidderId, BidCount, CreatedAt, EndsAt, Status, ClosedAt, WinnerId, WinningPriceQepik)
- `Bids` (Id, AuctionId, BidderId, Sequence, AmountQepik, PlacedAt, PreviousHash, Hash) with a unique index on (AuctionId, Sequence)

To use PostgreSQL or SQL Server instead, add the matching EF Core provider package and change `UseSqlite(...)` in `Program.cs`;
the atomic `ExecuteUpdate` bid logic is database-agnostic.

## Configuration

| Setting | Where | Notes |
|---|---|---|
| `Jwt:Key`, `Integrity:Key` | user-secrets / env (`Jwt__Key`) | required, at least 32 characters |
| `Seed:AdminUsername`, `Seed:AdminPassword` | user-secrets / env | optional admin account |
| `RateLimiting:*`, `Auction:*`, `Jwt:Issuer/Audience` | `appsettings.json` | non-secret |

## Pushing to GitHub

```powershell
git init
git branch -M main
git remote add origin https://github.com/evez12/Electronic-Auction.git
git add .
git commit -m "Secure electronic auction API"
git push -u origin main
```
