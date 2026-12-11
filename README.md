# Event Booking System

A ticketing platform for concerts, conferences and shows - built with **.NET 10, ASP.NET Core, EF Core, PostgreSQL and Blazor**.
The hard part of ticketing isn't selling a ticket; it's selling the **last** ticket correctly when hundreds of people click at once.

## Live demo

**Website:** https://bash-event.netlify.app (first load can take up to a minute - free hosting wakes up)

| Try it as | Email | Password |
|---|---|---|
| Organizer (dashboard, check-in) | `demo.organizer@bashevent.app` | *see below* |
| Attendee (tickets with QR codes) | `demo.fan@bashevent.app` | *see below* |

Payments run in simulated mode - no real money. Hosting guide: [DEPLOY.md](DEPLOY.md).

## Features

| | |
|---|---|
| **Two kinds of events** | *Tiered* (Regular / VIP / VVIP with fixed quantities) and *Reserved* (pick seats like `C-7` on a seat map) |
| **No overselling** | Tickets and seats are claimed with a single conditional SQL `UPDATE`; PostgreSQL decides who gets the last one. A check constraint (`Sold + Held <= Capacity`) backs it up. |
| **10-minute holds** | Checkout holds tickets; a background job releases unpaid holds |
| **Payments** | Behind an `IPaymentGateway` interface: **Simulated** (no account needed) or **Paystack test mode** - one setting switches |
| **Payment safety** | The API verifies every payment with the provider (amount + currency), never trusting the browser. Webhooks are checked with HMAC-SHA512. A payment that arrives after its hold expired is refunded automatically - exactly once. |
| **QR tickets** | Each ticket has an unguessable 80-bit code rendered as a QR image |
| **Check-in** | `Valid -> CheckedIn` in one SQL statement: the same ticket scanned at two doors admits once |
| **Waitlist** | Sold out? Join the queue. Refunded or expired tickets are offered to the next person first, with a time-limited hold |
| **Refunds** | Attendees can refund up to 24 hours before the event; cancelling an event refunds everyone |
| **Organizer dashboard** | Sales and revenue per tier, holds, waitlist size, check-ins, attendee list |

## Architecture

```
src/
  EventBooking.Domain          Rules only: Event, TicketTier, Seat, Order (state machine), Ticket, WaitlistEntry
  EventBooking.Application     Use cases: OrderService, OrganizerService, InventoryReleaser, ... + interfaces
  EventBooking.Infrastructure  EF Core/PostgreSQL, atomic inventory SQL, Paystack + Simulated gateways, QR codes
  EventBooking.Api             Controllers, JWT auth, Paystack webhook, hold-expiry background job
tests/
  EventBooking.UnitTests        Domain rules, money, webhook signatures
  EventBooking.IntegrationTests Real API + real PostgreSQL (Testcontainers), incl. "20 buyers race for 5 tickets"
```

## Run it locally

Prerequisites: .NET 10 SDK, PostgreSQL.

```powershell
dotnet user-secrets set "Jwt:Key" "<at least 32 random characters>" --project src/EventBooking.Api
dotnet user-secrets set "ConnectionStrings:Default" "Host=localhost;Port=5432;Database=eventbooking;Username=postgres;Password=<yours>" --project src/EventBooking.Api
dotnet run --project src/EventBooking.Api --launch-profile https
```

The database is created on first start (Development). Try the API with `src/EventBooking.Api/EventBooking.Api.http`.

Then start the website in a second terminal and open https://localhost:7290:

```powershell
dotnet run --project src/EventBooking.Web --launch-profile https
```

| Page | What it does |
|---|---|
| `/` | Search upcoming events |
| `/events/{id}` | Pick tier quantities, or seats on the seat map; join the waitlist when sold out |
| `/orders/{id}` | Checkout with a live 10-minute countdown, pay, refund |
| `/tickets` | Your tickets with QR codes |
| `/waitlist` | Your place in line, and offers to pay for |
| `/organizer` | Create events, add tiers or seat sections, publish, live sales dashboard, attendees, cancel |
| `/organizer/events/{id}/check-in` | Door scanner: camera QR scanning or typed codes, big green / red verdict |

### Switch to Paystack (test mode)

```powershell
dotnet user-secrets set "Payments:Provider" "Paystack" --project src/EventBooking.Api
dotnet user-secrets set "Payments:PaystackSecretKey" "sk_test_..." --project src/EventBooking.Api
```

Pay with Paystack's test cards. For webhooks, point Paystack at `https://<your-public-url>/api/payments/paystack/webhook`.

## Tests

```powershell
dotnet test tests/EventBooking.UnitTests
dotnet test tests/EventBooking.IntegrationTests   # needs Docker
```
