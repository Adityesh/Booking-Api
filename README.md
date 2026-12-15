<div align="center">

# 📅 BookingApi

### A booking system you can't overbook, even when 800 people click "Book" at the same time.

[![CI](https://github.com/Adityesh/Booking-Api/actions/workflows/ci.yml/badge.svg)](https://github.com/Adityesh/Booking-Api/actions/workflows/ci.yml)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
![PostgreSQL](https://img.shields.io/badge/PostgreSQL-17-4169E1?logo=postgresql&logoColor=white)
![RabbitMQ](https://img.shields.io/badge/RabbitMQ-4-FF6600?logo=rabbitmq&logoColor=white)
![React 19](https://img.shields.io/badge/React-19-61DAFB?logo=react&logoColor=black)
![TypeScript](https://img.shields.io/badge/TypeScript-strict-3178C6?logo=typescript&logoColor=white)
![Docker](https://img.shields.io/badge/Docker-compose-2496ED?logo=docker&logoColor=white)

**ASP.NET Core API · React SPA · event-driven worker · live updates over SignalR · one `docker compose up`**

</div>

---

## ⚡ The 30-second version

Book rooms, equipment, anything with a capacity. When it's full, you join a waitlist and get booked
automatically when a place frees up. When something changes that you didn't do yourself, a bell lights up in the
open app, without a reload, and an email lands in your inbox.

The interesting part isn't the CRUD. It's the stuff that usually breaks in production:

| 🧨 The hard problem | 🛠️ How it's solved here |
|---|---|
| **Overbooking under concurrent load.** The first version accepted **290 bookings for 3 seats.** | `SELECT … FOR UPDATE` row lock. Now **exactly 3**, proven with an NBomber stress test and guarded by concurrency tests. [Read the story ↓](#-the-bug-that-made-this-project-290--3) |
| **Sending a message *and* saving to the DB, atomically.** A crash in between loses one of them. | **Transactional outbox** (Wolverine + Postgres): the event is written in the same transaction as the booking change. [See the pipeline ↓](#-notifications-outbox--rabbitmq--worker) |
| **Messages delivered twice.** RabbitMQ is at-least-once. | **Idempotent consumers**: `INSERT … ON CONFLICT DO NOTHING` on the message id, and an `email_sent_at` check before sending. |
| **Live updates when the API runs as several instances.** The one that hears about an event may not be the one holding your connection. | **One RabbitMQ queue per API instance**: each instance gets every event and pushes to the users connected to it over SignalR. [Follow a push ↓](#-live-updates-worker--signalr--browser) |
| **"Is this yours?" leaking which ids exist.** | **404, never 403**, for anything that isn't yours. |
| **Tokens in `localStorage`**, readable by any injected script. | Access token **in memory**; refresh token in an **HttpOnly cookie**, rotated on every use, with reuse detection. |
| **Tests that pass on a fake database.** | **Real PostgreSQL in Docker** (Testcontainers) for every test that touches transactions or locks. ~510 backend + ~125 frontend tests, green in CI. |

---

## 📚 Contents

- [The big picture](#-the-big-picture)
- [Try it in 2 minutes](#-try-it-in-2-minutes)
- [What you can do with it](#-what-you-can-do-with-it)
- [How a booking works](#-how-a-booking-works)
- [The bug that made this project: 290 → 3](#-the-bug-that-made-this-project-290--3)
- [Waitlist: promotion and expiration](#-waitlist-promotion-and-expiration)
- [Notifications: outbox → RabbitMQ → worker](#-notifications-outbox--rabbitmq--worker)
- [Live updates: worker → SignalR → browser](#-live-updates-worker--signalr--browser)
- [Authentication: short tokens, rotating cookies](#-authentication-short-tokens-rotating-cookies)
- [The web app](#-the-web-app)
- [API reference](#-api-reference)
- [Design decisions](#-design-decisions)
- [Testing](#-testing)
- [Running it locally (without Docker)](#-running-it-locally-without-docker)
- [Deployment and CI](#-deployment-and-ci)
- [Known trade-offs](#-known-trade-offs)
- [Roadmap](#-roadmap)

---

## 🧭 The big picture

Seven containers, one command. The browser only ever talks to **nginx**; everything behind it is private.

```mermaid
flowchart LR
    user(["👤 Browser"])

    subgraph compose["docker compose"]
        direction LR
        web["🌐 web<br/>nginx + React build<br/>:3000"]
        api["⚙️ api<br/>ASP.NET Core<br/>:8080"]
        db[("🐘 db<br/>PostgreSQL 17")]
        mq[["🐇 rabbitmq<br/>fanout exchanges"]]
        worker["📨 worker<br/>notifications"]
        mail["📬 mailpit<br/>test inbox :8025"]
        migrate["🧱 migrate<br/>runs once"]
    end

    user -- "pages + /api/*" --> web
    web -- "proxy /api" --> api
    api -- "bookings, audit,<br/>outbox rows" --> db
    api -- "publish events<br/>(from the outbox)" --> mq
    mq -- "deliver" --> worker
    worker -- "notifications,<br/>inbox rows" --> db
    worker -- "SMTP" --> mail
    worker -- "NotificationCreated" --> mq
    mq -- "one queue per<br/>API instance" --> api
    api -. "SignalR push 🔔<br/>(WebSocket, through nginx)" .-> user
    migrate -. "schema first" .-> db
```

| Project | What it is |
|---|---|
| [`BookingApi`](BookingApi/) | The REST API: controllers, services, EF Core, the waitlist expiration job, the outbox, the SignalR hub |
| [`BookingApi.Contracts`](BookingApi.Contracts/) | The events shared by the API and the worker, and the exchange names |
| [`BookingApi.Notifications`](BookingApi.Notifications/) | The worker: consumes events, writes the in-app inbox, sends email, tells the API to push |
| [`BookingApi.Notifications.Data`](BookingApi.Notifications.Data/) | The notifications `DbContext` and migrations (`notifications` schema), shared by the worker and the API |
| [`BookingApi.Tests`](BookingApi.Tests/) | Unit, service, concurrency, worker and full-pipeline integration tests |
| [`BookingApi.LoadTests`](BookingApi.LoadTests/) | NBomber stress test, the one that found the overbooking bug |
| [`web/`](web/) | React + TypeScript single-page app, its Dockerfile and nginx config |

---

## 🚀 Try it in 2 minutes

All you need is Docker.

```bash
git clone https://github.com/Adityesh/Booking-Api.git
cd Booking-Api
cp .env.example .env              # change the passwords and the JWT key
docker compose up --build -d
```

Create the first admin (there is deliberately no way to sign up as one):

```bash
docker compose run --rm \
  -e CreateAdmin__Username=boss_01 \
  -e CreateAdmin__Password='a-strong_password' \
  -e CreateAdmin__Email=boss@example.com \
  api create-admin
```

Then open:

| URL | What's there |
|---|---|
| **http://localhost:3000** | 🌐 The web app: register a normal user, sign in as the admin in another browser |
| http://localhost:8025 | 📬 Mailpit: every email the system sends |
| http://localhost:15672 | 🐇 RabbitMQ management UI (credentials from `.env`) |
| http://localhost:8080 | ⚙️ The API directly, for tools like curl |

> 💡 **See the whole pipeline in action:** book a slot as a user, then cancel it as the admin in another
> browser. The user's 🔔 bell changes to **1** without a reload, and the email is waiting in Mailpit.

<details>
<summary><b>What happens on <code>docker compose up</code></b> (startup order)</summary>

```mermaid
flowchart TD
    db[("db<br/>healthcheck: pg_isready")]
    mq[["rabbitmq<br/>healthcheck: ping"]]
    migrate["migrate<br/>EF Core bundles: app schema,<br/>then notifications schema"]
    api["api"]
    worker["worker"]
    web["web (nginx)"]
    mail["mailpit"]

    db -- "healthy" --> migrate
    migrate -- "exited 0" --> api
    migrate -- "exited 0" --> worker
    mq -- "healthy" --> api
    mq -- "healthy" --> worker
    api -- "healthy:<br/>/health/ready" --> web
    mail -. "SMTP target" .-> worker
```

- **`migrate`** is a one-shot container that runs two EF Core **migration bundles** and exits. Nothing that needs the
  schema starts until it exits with `0`, so migrations never race between instances.
- **nginx waits for a ready API**, not just a started one. `/health/live` says the process is up; `/health/ready` also
  checks the database. RabbitMQ is left out on purpose: the outbox holds events while the broker is down, so the API
  can still serve.
- Every image is **multi-stage**: the SDK/Node image builds, and only the output is copied into a small runtime image
  that runs as a **non-root** user.
- **No secret is baked into an image.** Everything arrives as environment variables from `.env` (git-ignored;
  [`.env.example`](.env.example) shows the shape).
- `docker compose down -v` wipes the database and broker volumes for a clean start.

</details>

---

## 🎯 What you can do with it

**As a user** 👤
- Browse resources and book a time slot
- Land on the **waitlist** if it's full, and get **booked automatically** if a place frees up
- See upcoming and past bookings; cancel up to **2 hours** before the start
- Withdraw from the waitlist
- Get notified 🔔 live in the app and 📧 by email when an admin cancels your booking, your waitlist request is promoted,
  or it expires

**As an admin** 🛡️
- Create, edit and deactivate resources (soft delete: history is never lost)
- See and cancel **any** booking, with no 2-hour limit
- Read the **audit log**: every state change, who did it, and when
- Reports: **most-booked resources**, **average booking duration**, **bookings per day**

> Resources are one entity with a `Capacity`. A meeting room with 10 seats and a projector with 1 unit are the same
> thing to the booking logic; `Type` (Room / Equipment) is only a label.

---

## 📥 How a booking works

Every booking request goes through the same path, and the decision happens **while holding a lock** on the resource row.

```mermaid
flowchart TD
    req(["POST /api/booking"]) --> validate{"Valid input?<br/>(FluentValidation)"}
    validate -- no --> r400["400 ProblemDetails<br/>with field errors"]
    validate -- yes --> tx["BEGIN transaction"]
    tx --> lock["🔒 SELECT … FROM resources<br/>WHERE id = ? FOR UPDATE"]
    lock --> exists{"Resource exists<br/>and is active?"}
    exists -- no --> r404["404"]
    exists -- yes --> count["Count confirmed bookings<br/>that overlap the window"]
    count --> room{"count < capacity?"}
    room -- yes --> book["Insert booking<br/>+ audit entry"] --> c201["COMMIT → 201 Created"]
    room -- no --> already{"Already waiting<br/>for this slot?"}
    already -- yes --> r409["409 Conflict"]
    already -- no --> wl["Insert waitlist entry<br/>+ audit entry"] --> c202["COMMIT → 202 Accepted<br/>(you're on the waitlist)"]
```

**The overlap rule**, derived rather than memorised. Two ranges `[S1,E1)` and `[S2,E2)` *don't* overlap when one ends
before the other starts, so they **do** overlap when:

```
S1 < E2  AND  S2 < E1
```

The strict `<` is on purpose: a booking ending at 10:00 and another starting at 10:00 don't conflict. Capacity is
recomputed on every request instead of kept as a counter, so it can never drift, and a finished booking simply never
overlaps a future window.

---

## 💥 The bug that made this project: 290 → 3

The first version did three correct steps: **count** overlapping bookings, **compare** with capacity, **insert**.
Every functional test passed. Then I pointed a load test at it.

```mermaid
sequenceDiagram
    autonumber
    participant A as Request A
    participant B as Request B
    participant DB as PostgreSQL
    Note over A,DB: Capacity 3, two seats taken
    A->>DB: COUNT overlapping bookings
    B->>DB: COUNT overlapping bookings
    DB-->>A: 2 (room left)
    DB-->>B: 2 (room left)
    A->>DB: INSERT booking
    B->>DB: INSERT booking
    Note over A,DB: 4 bookings for 3 seats 💥
```

With **~800 concurrent requests** for one resource with **capacity 3**:

| | ✅ Created (capacity 3) | Everything else |
|---|---:|---|
| **Before** | **290** 💥 | the rest rejected, plus 91 failed with Postgres `53300 too many clients already` |
| **After** | **3** ✅ | 797 rejected with `409`, no errors |

The "after" numbers were checked twice: in the NBomber report **and** with `SELECT COUNT(*)` on the database.

**The fix:** lock the contested resource row for the whole check-and-insert.

```csharp
await using var transaction = await context.Database.BeginTransactionAsync(token);

var resource = await context.Resources
    .FromSqlInterpolated($"SELECT * FROM resources WHERE id = {dto.ResourceId} FOR UPDATE")
    .FirstOrDefaultAsync(token);

// ... exists, active, overlap count, capacity ...

context.Bookings.Add(booking);
await context.SaveChangesAsync(token);
await transaction.CommitAsync(token);
```

```mermaid
sequenceDiagram
    autonumber
    participant A as Request A
    participant B as Request B
    participant DB as PostgreSQL
    A->>DB: SELECT resource FOR UPDATE 🔒
    B->>DB: SELECT resource FOR UPDATE
    Note right of B: ⏳ waits for A's lock
    A->>DB: COUNT → 2, INSERT, COMMIT 🔓
    DB-->>B: lock granted
    B->>DB: COUNT → 3 (full)
    Note over B,DB: → waitlist, never overbooked ✅
```

- 🔒 **Per row:** requests for *different* resources never wait for each other.
- 🎯 **Why not `Serializable` isolation?** It aborts a loser at commit (`40001`) and makes the app own a correct retry
  loop. A row lock gives a deterministic answer on the first try. The price is throughput on one very hot resource,
  which is the right price for a capacity-limited thing.
- 🎁 **Bonus:** the `53300` connection errors vanished too. Waiting on one lock stopped hundreds of requests from all
  holding connections at once.

**The same rule everywhere: lock the resource row first, then decide.** Cancellation had its own race: two
simultaneous cancels both saw `Confirmed`, both "succeeded", and both wrote an audit entry. Taking the lock before
reading the status fixed it, and concurrency tests now assert that audit counts match.

---

## ⏳ Waitlist: promotion and expiration

```mermaid
stateDiagram-v2
    [*] --> Waiting: resource full (202)
    Waiting --> Promoted: a booking is cancelled<br/>and this request now fits
    Waiting --> Withdrawn: the user withdraws
    Waiting --> Expired: start time passes<br/>(background sweep)
    Promoted --> [*]
    Withdrawn --> [*]
    Expired --> [*]
```

**Promotion happens inside the cancellation**: same transaction, same lock. The cancelled seat can't be grabbed by
someone else in between.

```mermaid
flowchart LR
    cancel(["Cancel booking"]) --> lock["🔒 Lock resource"]
    lock --> mark["Booking → Cancelled<br/>+ audit"]
    mark --> loop{"Oldest waiting entry<br/>that now fits?"}
    loop -- yes --> promote["Create booking<br/>entry → Promoted<br/>+ audit + 📨 event"]
    promote --> loop
    loop -- no --> commit["COMMIT 🔓"]
```

- It's a **loop**: one cancellation can free room for several waiting entries.
- **Expiration**: a background service runs every 20 minutes and expires stale entries with a single
  `UPDATE … RETURNING id`, then writes one audit entry and one event per row. `now` is a parameter, so tests control
  time.
- **Idempotent**: withdrawing twice, or cancelling twice, succeeds with no further effect. A client retrying after a
  network blip always ends in the same state.

---

## 📨 Notifications: outbox → RabbitMQ → worker

Three events notify a user, **only when someone (or something) else acted**:

| Event | Trigger | Example message |
|---|---|---|
| `BookingCancelledByAdmin` | an admin cancels *your* booking | "Your booking of Room A on 1 Dec 2026, 10:00–11:00 UTC was cancelled by an administrator." |
| `WaitlistEntryPromoted` | a place freed up and you were booked | "A place became free on Room A: your waitlist request for … is now confirmed as booking #42." |
| `WaitlistEntryExpired` | the start time passed while you waited | "Your waitlist request for Room A on … expired: no place became free before it started." |

Cancelling your own booking sends nothing: you already know.

### The whole pipeline

```mermaid
flowchart LR
    subgraph API["⚙️ API: one database transaction"]
        direction TB
        change["Booking change<br/>+ audit entry"]
        outbox[("wolverine.outgoing<br/>(outbox)")]
        change --- outbox
    end

    subgraph Broker["🐇 RabbitMQ"]
        direction TB
        ex1{{"exchange<br/>booking-cancelled-by-admin"}}
        ex2{{"exchange<br/>waitlist-entry-promoted"}}
        ex3{{"exchange<br/>waitlist-entry-expired"}}
        q["queues<br/>notifications.&lt;exchange&gt;"]
        ex1 & ex2 & ex3 --> q
    end

    subgraph Worker["📨 Worker"]
        direction TB
        inbox[("durable inbox<br/>wolverine_notifications")]
        h1["Event handler<br/>INSERT notification<br/>ON CONFLICT DO NOTHING"]
        local[["local durable queue<br/>notification-emails"]]
        h2["Email handler<br/>skip if already sent →<br/>send → set email_sent_at"]
        outbox2[("outbox<br/>wolverine_notifications")]
        inbox --> h1 -- "new row only" --> local --> h2
        h1 -- "new row only" --> outbox2
    end

    outbox -- "relay after commit" --> ex1
    q --> inbox
    h1 -- "🔔 row" --> nt[("notifications.notifications")]
    h2 -- "SMTP" --> mp["📬 Mailpit"]
    outbox2 -- "NotificationCreated" --> live["📡 live push<br/>(next section)"]
    live -. "refetch!" .-> ui["🌐 Web app"]
    nt -- "GET /api/notification/me" --> ui
```

### Why an outbox? The dual-write problem

Writing to the database **and** publishing to a broker are two separate systems. Whatever order you pick, a crash in
between leaves them disagreeing:

| Order | Crash in between means… |
|---|---|
| Commit DB, then publish | Booking cancelled, **user never told** |
| Publish, then commit DB | User told about a cancellation that **never happened** (rolled back) |
| **Outbox** ✅ | The event is a **row in the same transaction**. Both happen or neither does. A relay publishes it afterwards and retries until RabbitMQ accepts it. |

### Delivery is at-least-once, so every consumer is idempotent

```mermaid
sequenceDiagram
    autonumber
    participant MQ as RabbitMQ
    participant W as Worker
    participant DB as PostgreSQL
    participant SMTP as Mailpit
    MQ->>W: BookingCancelledByAdmin (message id 7f3…)
    W->>DB: store in durable inbox, then ack
    W->>DB: INSERT … ON CONFLICT (message_id) DO NOTHING RETURNING id
    alt new message
        DB-->>W: id 42
        W->>W: enqueue SendNotificationEmail(42)
        W->>MQ: NotificationCreated(42), for the live push
        W->>DB: load notification 42 (email_sent_at is null?)
        W->>SMTP: send email
        W->>DB: email_sent_at = now
    else duplicate delivery
        DB-->>W: no row
        Note over W: nothing to do ✅
    end
```

- **In-app inbox**: the unique `message_id` (the envelope id) makes a redelivery a no-op. It's done in SQL, not with a
  try/catch, because Wolverine saves changes *after* the handler returns.
- **Email**: the email handler is retried on its own (1 s, 5 s, 30 s) on network/SMTP errors, then **dead-lettered**.
  A failed SMTP server never blocks or duplicates the in-app notification.
- **Dead letters** live in `wolverine_notifications.wolverine_dead_letters` and are replayed with
  `UPDATE … SET replayable = true`; Wolverine picks them up within seconds. (The RabbitMQ UI can't do this: the
  durable inbox already acked the message once it was safely in Postgres.)
- **Where do email addresses come from?** Not from the event. A Postgres **view** (`notifications.user_contacts`)
  reads the current address from `users`, so no personal data travels through the broker and an address change
  applies immediately.

> 🧭 **Why audit logging *doesn't* use the queue:** an audit entry must commit with the action or not at all, so it is
> written synchronously in the same transaction. Notifications can be a few seconds late; audit can't be missing.

---

## 📡 Live updates: worker → SignalR → browser

The notification is already safe in the database. The push only tells an open page to go and look.

```mermaid
sequenceDiagram
    autonumber
    participant B as Browser
    participant A as API (NotificationHub)
    participant MQ as RabbitMQ
    participant W as Worker
    B->>A: open WebSocket /api/hubs/notifications
    Note over A: connection belongs to user 7<br/>(id from the JWT)
    W->>W: commit notification 42 for user 7
    W->>MQ: NotificationCreated(user 7, id 42)
    MQ->>A: a copy to every API instance
    A-->>B: "notificationCreated" { notificationId: 42 }
    Note over A: an instance without a connection<br/>for user 7 sends nothing
    B->>A: GET unread count, plus the bookings / waitlist on screen
    A-->>B: fresh data 🔔
```

- 🪶 **The push is a hint, not the data.** It carries only an id, and the page refetches through the normal API. One
  code path reads notifications, ownership checks stay in one place, and a lost push can't leave wrong data on screen.
- 🐇 **One queue per API instance**, all bound to the same fanout exchange. With a single shared queue, RabbitMQ would
  give each event to *one* instance, often not the one holding the user's connection. It also means no Redis backplane
  is needed for this. The queues delete themselves when their instance goes away.
- 🧾 **Reliable up to the API, best effort after it.** The worker sends through its outbox, so a broker outage only
  delays the push. The API stores nothing: if you're offline, the push is gone.
- 🔄 **So the browser makes up for gaps.** It reconnects for as long as you're signed in and refetches after every gap.
  If the connection stays down, the bell still polls every 2 minutes.
- 🔑 **Auth on a WebSocket.** Browsers can't set an `Authorization` header there, so the JWT travels as
  `?access_token=`. The API accepts that **only** under `/api/hubs`, and nginx keeps those URLs out of its access log.
- ⏱️ **A connection doesn't outlive its token.** The server closes it when the JWT expires, and the client reconnects
  with a fresh one. Signing out closes it at once.

---

## 🔐 Authentication: short tokens, rotating cookies

```mermaid
sequenceDiagram
    autonumber
    participant B as Browser (React)
    participant A as API
    participant DB as PostgreSQL
    B->>A: POST /api/auth/login
    A->>DB: store SHA-256 hash of refresh token
    A-->>B: access JWT (15 min) in JSON<br/>+ refresh token in HttpOnly cookie
    Note over B: JWT kept in memory only
    B->>A: GET /api/booking/me (Bearer JWT)
    A-->>B: 401 (expired)
    B->>A: POST /api/auth/refresh (cookie)
    A->>DB: atomically revoke old token, issue new one
    A-->>B: new JWT + new cookie
    B->>A: retry GET /api/booking/me ✅
```

- 🍪 **Refresh cookie:** `HttpOnly`, `Secure`, `SameSite=Strict`, scoped to `/api/Auth`. JavaScript can't read it, and
  it never appears in a JSON body.
- 🔁 **Rotation with reuse detection:** every refresh replaces the token. Presenting an already-rotated token revokes
  its whole family (except within a ~10 s grace window, so two tabs refreshing together aren't punished).
- ⏱️ **Lifetimes:** access 15 min · refresh 14 days, sliding · absolute cap 30 days from login.
- 🧵 **One refresh at a time:** the web app de-duplicates refreshes in one tab *and* across tabs (Web Locks), and
  reloading the page restores the session from the cookie.
- 👮 **Roles + ownership together:** `Admin` vs `User` via `[Authorize(Roles = …)]`, plus per-object checks in the
  services. The user id always comes from the JWT, **never** from a request body.
- 🚪 **No way to become admin from outside.** Registration has no role field (an early version did, which allowed
  self-registering as admin; that's now covered by a test). The first admin comes from the `create-admin` command,
  which reads credentials from the environment, never from CLI arguments (they'd end up in shell history).

---

## 🌐 The web app

React 19 + TypeScript + Vite in [`web/`](web/), covering every endpoint, with light, dark and system themes.

```mermaid
flowchart LR
    page["Page / component"] --> tq["TanStack Query<br/>(cache, keys, invalidation)"]
    tq --> client["openapi-fetch client<br/>types generated from<br/>the API's OpenAPI doc"]
    client --> mw["Middleware<br/>• attach JWT<br/>• 401 → refresh → retry<br/>• errors → typed ApiError"]
    mw --> proxy["/api → Vite proxy (dev)<br/>/api → nginx (prod)"]
```

- 📜 **The API contract is the source of truth.** Types are generated from the OpenAPI document (`npm run api:sync`),
  never hand-written. A backend change that breaks the UI fails `tsc`.
- 🧯 **One place handles every error shape:** plain-text `401`/`409`, `ProblemDetails` `400` with field errors shown
  under the right input, and the `201` booked vs `202` waitlisted outcomes. Components never parse response bodies.
- 🔑 **Hierarchical query keys** in one file: one cancel refreshes the booking page *and* every list it appears in.
- 🔗 **Filters and paging live in the URL** (`/admin/bookings?userId=7&page=2`): shareable, and the back button works.
- 🔔 **Notification bell:** an unread badge updated live over [SignalR](#-live-updates-worker--signalr--browser), a
  dropdown that loads only when opened, mark one / mark all as read, and a full `/notifications` page. A new
  notification also refetches bookings and waitlist, because it means they changed.
- 🕐 **Time:** the API speaks UTC with half-open windows; the UI shows local time and always sends `Z` timestamps.

<details>
<summary><b>Develop the web app</b></summary>

```bash
docker compose up -d db migrate api rabbitmq   # or run the API with dotnet run
cd web
npm ci
npm run dev                                    # http://localhost:5173, proxies /api to :8080
```

Set `API_PROXY_TARGET=http://localhost:5013` in `web/.env` to use an API started with `dotnet run` instead.

| Script | What it does |
|---|---|
| `npm run dev` | Dev server with hot reload |
| `npm run build` | Type check and production build into `dist/` |
| `npm run lint` / `typecheck` | oxlint / `tsc -b` |
| `npm test` | Vitest + React Testing Library + MSW |
| `npm run api:sync` | Fetch the OpenAPI document from the API on `:5013` (Development) and regenerate the types |

**Production serving** ([`web/nginx.conf`](web/nginx.conf)): SPA fallback to `index.html`, real `404`s for missing
assets, a one-year `immutable` cache for hashed `/assets/`, `no-cache` for `index.html`, gzip, and `/api/` proxied to
the API, with WebSocket upgrades for `/api/hubs/`. Same origin, so no CORS.

</details>

---

## 📖 API reference

Interactive docs at **`/scalar/v1`** when the API runs in Development. Everything except register / login / refresh /
logout and the health checks needs `Authorization: Bearer <token>`.

<details open>
<summary><b>Endpoints</b></summary>

| Method | Route | Who | What |
|---|---|---|---|
| POST | `/api/auth/register` | anyone | Create a `User` account (username, email, password) |
| POST | `/api/auth/login` | anyone | JWT + refresh cookie |
| POST | `/api/auth/refresh` | cookie | Rotate the refresh token, new JWT |
| POST | `/api/auth/logout` | cookie | Revoke this device's refresh token |
| GET | `/api/resource` | user | Active resources |
| GET | `/api/resource/all` | admin | All resources, including inactive |
| GET | `/api/resource/{id}` | user | One resource (inactive → 404 for users) |
| POST / PUT / DELETE | `/api/resource[/{id}]` | admin | Create, update, soft-delete |
| POST | `/api/booking` | user | Book: `201` booked, `202` waitlisted |
| GET | `/api/booking/me` | user | My bookings, paged, filter by status and upcoming / past |
| GET | `/api/booking` | admin | All bookings, paged and filterable |
| GET | `/api/booking/{id}` | owner / admin | One booking |
| POST | `/api/booking/{id}/cancel` | owner / admin | Cancel (idempotent; 2-hour rule for users) |
| GET | `/api/waitlist/me` | user | My waitlist entries |
| POST | `/api/waitlist/{id}/withdraw` | owner | Leave the waitlist (idempotent) |
| GET | `/api/notification/me` | user | My notifications, paged, `unreadOnly` filter |
| GET | `/api/notification/me/unread-count` | user | `{ "count": n }` for the bell |
| POST | `/api/notification/{id}/read` | owner | Mark one as read (idempotent) |
| POST | `/api/notification/read-all` | user | Mark all as read |
| GET | `/api/auditlog` | admin | Audit trail: filter by action, user, date range, system-only |
| GET | `/api/reports/most-booked-resources` | admin | Top resources by bookings and hours (`top` 1–50) |
| GET | `/api/reports/average-booking-duration` | admin | Average duration in a window |
| GET | `/api/reports/bookings-per-day` | admin | Per-day counts, zero-filled |
| WebSocket | `/api/hubs/notifications` | user | SignalR hub; sends `notificationCreated` with `{ "notificationId": n }` |
| GET | `/health/live`, `/health/ready` | anyone | Process is up / can also reach the database (on `:8080`, not through nginx) |

</details>

Reports take `from` / `to` (ISO 8601 with offset; half-open on the booking's start time; at most 366 days). URL-encode
a `+` offset as `%2B`.

---

## 🧠 Design decisions

<details>
<summary><b>Expected outcomes are result enums, not exceptions</b></summary>

"The resource is full" is a normal answer in a booking system, not an exceptional one. Services return
`(BookingCreationResult, Dto?)` and controllers map the enum to a status. Exceptions are kept for genuinely unexpected
failures.
</details>

<details>
<summary><b>404, not 403, for "exists but not yours"</b></summary>

A response never reveals whether an id exists if you're not allowed to see it, so ids can't be probed. Applied to
bookings, waitlist entries, notifications and inactive resources.
</details>

<details>
<summary><b>Soft delete + <code>Restrict</code> foreign keys</b></summary>

Users and resources have `IsActive`; "delete" flips it. All foreign keys use `Restrict`, not `Cascade`: cascading a
user delete would let someone erase their own audit trail. History has to outlive the people who made it.
</details>

<details>
<summary><b>Audit log: synchronous, same transaction, acting user</b></summary>

`CreateLog` adds the entry without saving, so the action and its audit row commit together. The **acting** user is
recorded (an admin cancelling your booking is logged as the admin). `UserId = null` means a system action (expiry).
A promotion writes three entries: the cancellation, the promotion and the new booking. Rejected requests log nothing.
</details>

<details>
<summary><b>Unique index as the source of truth for usernames</b></summary>

The "username taken?" pre-check is only a fast path. The unique index decides, and a unique-violation is caught and
turned into `409`. That closes the check-then-insert race, the same family of bug as the overbooking one.
</details>

<details>
<summary><b>Enums stored as text</b></summary>

`'Confirmed'`, not `1`: readable data, and reordering members can't corrupt it. The cost: renaming a member now needs
a data migration.
</details>

<details>
<summary><b>Reports: one definition of "in the window"</b></summary>

Confirmed bookings with `StartTime >= from AND StartTime < to`, in UTC. An empty window returns
`{ bookingCount: 0, averageMinutes: null }`, never an error and never a fake zero. Per-day results are zero-filled in
C#, because SQL only returns days that have rows. A partial covering index
(`start_time WHERE status = 'Confirmed' INCLUDE (resource_id, end_time)`) backs them. It is not benchmarked yet, so no
speed-up is claimed.
</details>

<details>
<summary><b>Notifications live in their own schema, with no FK to users</b></summary>

A separate `DbContext` and schema (`notifications`) in the same database, owned by the worker's data library. No
foreign key to `users`: the two contexts migrate independently, and users are only soft-deleted anyway. The
`user_contacts` view is the one deliberate coupling, and it fails loudly at migration time if `users.email` ever
changes.
</details>

---

## 🧪 Testing

```bash
docker info                     # the backend suite needs Docker
dotnet test                     # ~510 tests, one shared PostgreSQL container
cd web && npm test              # ~125 tests, no Docker needed
```

**Why a real database?** EF Core's InMemory provider has no transactions and no row locks. It would have passed the
290-bookings bug without blinking. So everything transactional runs against **real PostgreSQL** via Testcontainers.

```mermaid
flowchart TB
    subgraph fast["⚡ Fast, no Docker"]
        unit["Controller tests (Moq)<br/>status mapping, validation"]
        val["Validator tests"]
        webt["Web: Vitest + RTL + MSW<br/>bell, live connection, filters,<br/>cancel rules, auth refresh"]
    end
    subgraph pg["🐘 Real PostgreSQL (Testcontainers)"]
        svc["Service tests<br/>overlap, capacity, waitlist, reports, audit"]
        conc["Concurrency tests<br/>racing tasks: exactly capacity succeed"]
        work["Worker tests<br/>idempotent inserts, email sent once,<br/>one push per notification"]
        integ["Integration tests (WebApplicationFactory)<br/>401 / 403 / ownership 404 / tampered tokens /<br/>published events / wire format /<br/>SignalR: who connects, who gets a push"]
    end
    load["🔥 NBomber load test<br/>(manual, against a live API)"]
```

**Techniques worth stealing:**
- 🧍 **Isolation by data, not by database.** One container for the whole run; every test creates its own users and
  resources, and tests that sweep a whole table use their own far-past "era" (calendar year 1001, 1002, …).
- 🏁 **A starting gate for races.** Racing tasks wait on one `TaskCompletionSource`, each with its own `DbContext`,
  so they really do hit the database together.
- ✅ **A control before every negative assertion.** The owner succeeds *first*, so a later `404` can only mean
  "not yours", not "the route is broken".
- 🧬 **Mutation checks.** New tests are verified by deliberately breaking the code and watching them fail.
- 📡 **No broker in tests.** The API's RabbitMQ transport is disabled in the test host; Wolverine's message tracking
  still records what *would* be sent, so tests assert the right event goes to the right exchange (and that an owner
  cancelling their own booking sends nothing).
- 🔌 **Real SignalR clients in tests.** They connect over a WebSocket to the in-memory API. To prove user B did *not*
  get user A's push, B is sent one of their own right after: it must be the first thing B receives. No waiting for a
  timeout.

---

## 💻 Running it locally (without Docker)

<details>
<summary><b>API + worker with <code>dotnet run</code></b></summary>

You need the .NET 10 SDK and PostgreSQL. RabbitMQ and Mailpit are easiest from compose:

```bash
docker compose up -d rabbitmq mailpit
```

**Secrets** go in `dotnet user-secrets`, never in `appsettings.json`:

```bash
# API
cd BookingApi
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Host=localhost;Port=5432;Database=bookingapi;Username=<user>;Password=<password>"
dotnet user-secrets set "ConnectionStrings:RabbitMq" "amqp://<user>:<password>@localhost:5672"
dotnet user-secrets set "JwtSettings:Key"           "<at least 32 random characters>"
dotnet user-secrets set "JwtSettings:Issuer"        "bookingapi"
dotnet user-secrets set "JwtSettings:Audience"      "bookingapi-clients"
dotnet user-secrets set "JwtSettings:ExpiryMinutes" "15"

# Worker (it also reads the notifications schema)
cd ../BookingApi.Notifications
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "<same as above>"
dotnet user-secrets set "ConnectionStrings:RabbitMq" "<same as above>"
cd ..
```

**Schema** (API first: the notifications schema has a view over `users`):

```bash
dotnet tool install --global dotnet-ef
dotnet ef database update --project BookingApi
dotnet ef database update --project BookingApi.Notifications.Data
```

**Run:**

```bash
dotnet run --project BookingApi                  # http://localhost:5013, docs at /scalar/v1
dotnet run --project BookingApi.Notifications    # the worker (SMTP → localhost:1025)

CreateAdmin__Username=boss_01 CreateAdmin__Password='a-strong_password' CreateAdmin__Email=boss@example.com \
  dotnet run --project BookingApi -- create-admin
```

> ⚠️ The local and compose stacks share one RabbitMQ. If the compose `worker` is running too, the two workers compete
> for messages. Stop one of them.

**`create-admin`** is idempotent: if an admin already exists it says so and exits `0`, so it's safe on every deploy.
It never opens a port and never starts the background jobs.

</details>

---

## 🚢 Deployment and CI

```mermaid
flowchart LR
    push(["push / pull request"]) --> test["🧪 test<br/>dotnet build + test<br/>(Testcontainers)"]
    push --> web["🌐 web<br/>lint · typecheck · test · build"]
    test --> docker["🐳 docker<br/>build images:<br/>api · migrate · worker · web"]
    web --> docker
```

- **`test`**: restore, Release build, and the full backend suite. GitHub's Ubuntu runners have Docker, so
  Testcontainers just works.
- **`web`**: `npm ci`, oxlint (warnings fail), type check, Vitest (run with `TZ=Asia/Kolkata`, because UTC runners hide
  local-vs-UTC date bugs), production build.
- **`docker`**: runs only if both pass, and builds every image the compose stack uses, so a broken Dockerfile fails CI
  instead of `docker compose up`.

Hosting is the next step (see the roadmap).

---

## 🤝 Known trade-offs

Known and deliberate, listed so they're visible rather than discovered:

| Trade-off | Why it's acceptable (for now) |
|---|---|
| `FOR UPDATE` serializes writers on one hot resource | That's the point; throughput on a single very popular resource is bounded |
| Email is **at-least-once** | A crash between the SMTP send and `email_sent_at` resends one email. Better than losing it |
| A live push can be **lost** (offline, API restart) | The notification is in the database; the page refetches on reconnect, and polls every 2 minutes as a fallback |
| The hub's JWT is in the **URL** | Browsers offer no header for WebSockets. It lives 15 minutes and is kept out of the access log, but nginx's *error* log can still contain it when the API is unreachable |
| Dead letters are replayed with **SQL** | Wolverine's store is in Postgres; there's no admin UI for it yet |
| `notifications.user_id` has **no FK** to users | Separate contexts migrate independently; users are only soft-deleted |
| Usernames are **case-sensitive** | Matches the case-sensitive unique index |
| Login timing can reveal whether a username exists | BCrypt only runs for real users |
| `401` / `409` bodies are plain strings | Only validation failures use `ProblemDetails` |
| Expiration vs withdraw at the exact start time | The outcome is consistent; which one wins isn't defined |
| Two simultaneous `create-admin` runs with *different* usernames | No row to lock; `pg_advisory_xact_lock` would close it, not worth it for a one-off command |
| Reports group by **UTC** day | Not the viewer's time zone |
| No way to reactivate a resource yet | "Delete" is one-way; the UI says so |

---

## 🔭 Roadmap

**✅ Done:** JWT + rotating refresh cookies · roles + ownership · resources · bookings with proven concurrency
safety · waitlist with promotion and expiration · audit log · admin reports · first-admin bootstrap · transactional
outbox → RabbitMQ → worker · in-app inbox + email (Mailpit) with idempotent consumers and dead letters · live
notification bell over SignalR · health checks · React app for every endpoint · Docker Compose · GitHub Actions CI

**🔜 Next:**
- 📡 **Live availability** over SignalR: free places update while you're looking at a resource
- 🚦 **Redis cache + rate limiting** (`429` with `Retry-After` on login and booking)
- ☁️ **Deploy**: a host, production secrets, an image registry, a CD step
- 📈 **Benchmark** the reporting index with `EXPLAIN (ANALYZE, BUFFERS)`
- 🐇 A RabbitMQ **vhost** per environment, so local and compose stop sharing queues
