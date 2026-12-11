# TripDesk — flight booking + travel CRM

A full-stack portfolio project: customers search and book flights, pay through a payment gateway, and
travel agents manage bookings in a CRM. The backend talks to an XML airline-supplier API and a
Stripe-style payment gateway; both are simulated inside the API so the project runs on one machine.

| Layer | Tech |
|---|---|
| Frontend | Angular 20 (standalone components, signals, reactive forms, lazy routes, HTTP interceptor, route guards), TypeScript, SCSS |
| Backend | ASP.NET Core 9 Web API, C#, Entity Framework Core 9, LINQ |
| Database | SQLite by default, SQL Server with one setting; optional MongoDB for supplier logs; optional Redis cache |
| Security | JWT bearer auth, role-based access (Customer / Agent / Admin), password hashing, HMAC-signed webhooks |
| Integrations | XML supplier API (search, price, book, cancel) with timeouts and retries; payment gateway with webhooks and refunds |
| Quality | xUnit tests for the booking/payment flow, ProblemDetails errors, correlation ids, Swagger |

## What it does

**Customer:** search flights (cached 5 min) → pick a fare → enter passengers → pay by card → get an airline PNR.
Cancel a confirmed booking and get a refund.

**Agent (CRM):** dashboard, booking search with status filter and paging, booking detail with payments,
activity timeline, internal notes, the raw supplier XML requests/responses, cancel & refund, and
"retry supplier confirmation" for bookings stuck after a supplier timeout. Customer list with totals.

**Admin:** everything above plus changing user roles.

## Hard parts it handles

- **Idempotent booking creation** — `POST /api/bookings` needs an `Idempotency-Key` header; a double-click or
  retry returns the same booking instead of a second one.
- **Price changes** — the fare is re-checked with the supplier before booking; if it moved, the API returns
  `409 PRICE_CHANGED` with old and new fares and the UI asks the customer to accept.
- **Webhooks** — payment results arrive by webhook, verified with an HMAC-SHA256 signature and a 5-minute
  timestamp window. Duplicate deliveries are ignored (the gateway simulator deliberately sends some twice).
  Amount/currency mismatches are flagged instead of trusted.
- **Supplier failures** — rejected bookings are refunded automatically. A timeout is *not* retried blindly
  (the ticket may have been issued); the booking goes to **Needs attention** and an agent retries it, which is
  safe because the supplier de-duplicates on our booking reference.
- **Concurrency** — optimistic concurrency stamp on bookings; failures return `409`.

## Run it

Needs the .NET 9 SDK and Node.js 20+.

```powershell
cd TripDesk.Api
dotnet run
```
API on http://localhost:5080, Swagger at http://localhost:5080/swagger. The database is created and seeded on first run.

```powershell
cd tripdesk-web
npm install
npx ng serve
```
App on http://localhost:4200 (proxies `/api` to the backend).

```powershell
dotnet test
```

> **Windows note:** if `dotnet run` fails with `e_sqlite3 ... filename too long`, the project folder path is
> too long. Move the project to a short path such as `C:\dev\TripDesk`.

### Demo accounts (local test data only)

| Role | Email | Password |
|---|---|---|
| Customer | customer@tripdesk.test | Customer@123 |
| Agent | agent@tripdesk.test | Agent@123 |
| Admin | admin@tripdesk.test | Admin@123 |

### Test hooks

| Card | Result |
|---|---|
| 4242 4242 4242 4242 | success |
| 4000 0000 0000 0002 | declined |
| 4000 0000 0000 9995 | insufficient funds |

Passenger last name **FAIL** → supplier rejects the booking (payment is refunded).
Last name **SLOW** → supplier times out (booking goes to Needs attention; retry it from the CRM).

## Configuration (`TripDesk.Api/appsettings.json`)

- `Database:Provider` — `Sqlite` (default) or `SqlServer` (uses `ConnectionStrings:SqlServer`).
- `ConnectionStrings:Redis` — set (e.g. `localhost:6379`) to cache searches in Redis instead of memory.
- `Mongo:ConnectionString` — set to store supplier logs in MongoDB instead of the SQL database.
- `Jwt:Key` and `PayGate:WebhookSecret` — the values in `appsettings.Development.json` are for local use
  only. In any real deployment, set them with `dotnet user-secrets` or environment variables.

## Project layout

```
TripDesk.Api/
  Controllers/     REST endpoints (auth, flights, bookings, webhooks, CRM, admin)
  Services/        search, booking, payment and CRM business logic
  Integrations/    SkyLink XML supplier client, PayGate payment client + webhook signatures
  Data/            EF Core DbContext and seed data
  Domain/          entities and enums
  Simulators/      mock supplier and mock payment gateway
TripDesk.Tests/    xUnit tests for the booking and payment flow
tripdesk-web/      Angular app (core/ services, pages/, shared/)
```

## Known trade-offs

- The JWT is kept in `localStorage` for simplicity; an HttpOnly cookie is safer against XSS.
- `EnsureCreated` is used instead of EF migrations to keep setup to one command.
- The supplier and gateway are simulators; swapping in real providers means replacing `SkyLinkClient` / `PayGateClient`.
