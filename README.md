# Web Crawler — job-based, event-driven (.NET 8 · RabbitMQ · PostgreSQL · React)

Submit a URL to explore its internal links, inspect each page’s domain link ratio and revisit earlier crawls.
The .NET API records jobs in PostgreSQL. RabbitMQ delivers page tasks to workers that fetch pages in parallel at each depth.
The React app shows live progress and a tree of results.

[Run locally](#run-it) · [Tests](#tests) · [API](#api) · [Crawling rules](#crawling-rules)

```
 ┌──────────┐  POST /api/jobs   ┌───────────────┐  crawl-page.v1   ┌──────────────┐
 │ React UI │ ───────────────▶  │  Crawl API    │ ───────────────▶ │  RabbitMQ    │
 │ (nginx)  │ ◀─── polling ──── │  (Service A)  │                  │ tasks/retry/ │
 └──────────┘   status / tree   └──────┬────────┘                  │     DLQ      │
                                       │ jobs, read models         └──────┬───────┘
                                       ▼                                  │ at-least-once
                                ┌──────────────┐   pages, edges,          ▼
                                │ PostgreSQL   │ ◀──────────────── ┌──────────────┐
                                │              │   claim children  │ Crawl Worker │──▶ the web
                                └──────────────┘                   │ (Service B)  │
                                                                   └──────┬───────┘
                                                    child page tasks      │
                                                    ◀─────────────────────┘ (published back to RabbitMQ)
```

---

## Run it

**Prerequisites:** Docker Desktop (or Docker Engine) with Compose v2, running. Nothing else is needed: the .NET SDK,
Node, PostgreSQL and RabbitMQ all run inside containers. The first build downloads base images and takes a few minutes.

```bash
docker compose up --build
```

Then open http://localhost:3000. The app runs on your own machine only; there is no hosted URL.

**Ports.** PostgreSQL and RabbitMQ are reached over the compose network and are **not** published to your machine, so a
database or broker you already run locally can't clash with this stack. Only these host ports are used (all on `127.0.0.1`):
3000 (UI), 5080 (API), 5081 (worker health) and 15672 (RabbitMQ management UI). If one is taken, override it:

```bash
WEB_PORT=3001 docker compose up --build                 # macOS / Linux
```

```powershell
$env:WEB_PORT=3001; docker compose up --build           # Windows PowerShell
```

Variables: `WEB_PORT`, `API_PORT`, `WORKER_PORT`, `RABBITMQ_UI_PORT`. No other environment variables or `.env` file are required.

**Credentials:** `crawler` / `crawler` for PostgreSQL and RabbitMQ are throwaway values for local use only; the ports are
bound to localhost. Every service has `restart: unless-stopped`.

To stop and remove everything, including the database volume: `docker compose down -v`.

| What | URL |
|---|---|
| React UI | http://localhost:3000 |
| Crawl API | http://localhost:5080 (e.g. `GET /api/jobs`) |
| API health | http://localhost:5080/health (`/health/live` for liveness) |
| Worker health | http://localhost:5081/health |
| RabbitMQ management | http://localhost:15672 (crawler / crawler) |
| PostgreSQL | not published by default (crawler / crawler, db `crawler`); `docker compose exec postgres psql -U crawler crawler` |

The schema is created automatically at start-up (idempotent script, guarded by a Postgres advisory lock).

**Quick demo without internet access:** on the Start Crawl screen click **Use sample site** (`https://sample.crawler.test/`)
and start the crawl. The reserved `.test` host is served from 7 HTML pages and one image bundled with the worker
(`src/Crawler.Infrastructure/Sample`); only the fetch step is replaced, so the job still goes through the API, the outbox,
RabbitMQ, the worker, the parser and PostgreSQL. Expected result at depth 2: **8 pages discovered** (6 crawled, 1 broken
link → Failed with 404, 1 image → Skipped), root ratio **0.80** (4 of 5 unique links internal), `/about.html` 0.50,
`/products/` 1.00, `/team.html` 0 (no http links). Depth 0 crawls just the start page.

![Completed depth-2 sample crawl with six HTML pages, a missing page and a skipped image](docs/sample-crawl.png)

### Run without Docker

Docker is the easiest route, but everything also runs natively. You need:

* **.NET 8 SDK** – https://dotnet.microsoft.com/download/dotnet/8.0
* **Node.js 20.19+ or 22.13+ LTS** (with npm)
* **PostgreSQL 14+** running on `localhost:5432`
* **RabbitMQ 3.x** running on `localhost:5672`

**1. Install and start PostgreSQL and RabbitMQ**

macOS (Homebrew):

```bash
brew install node postgresql@16 rabbitmq
brew services start postgresql@16
brew services start rabbitmq
```

Windows (PowerShell, then start the *postgresql* and *RabbitMQ* services if the installers didn't):

```powershell
winget install Microsoft.DotNet.SDK.8 OpenJS.NodeJS.LTS PostgreSQL.PostgreSQL.16 Erlang.ErlangOTP RabbitMQ.RabbitMQ
```

**2. Create the database user and the RabbitMQ user** (the defaults in `appsettings.json` are `crawler` / `crawler`):

```bash
psql -U postgres -c "CREATE ROLE crawler LOGIN PASSWORD 'crawler';" -c "CREATE DATABASE crawler OWNER crawler;"
rabbitmqctl add_user crawler crawler
rabbitmqctl set_permissions -p / crawler ".*" ".*" ".*"
```

(On a Homebrew install the Postgres superuser is your macOS user, so drop `-U postgres`.) The tables are created
automatically when the API or worker starts.

If you'd rather use existing accounts, skip step 2 and override the settings with environment variables instead, e.g.
`ConnectionStrings__Postgres="Host=localhost;Port=5432;Database=crawler;Username=me;Password=secret"`,
`RabbitMq__UserName=guest`, `RabbitMq__Password=guest` (also `RabbitMq__HostName`, `RabbitMq__Port`).

**3. Start the three processes**, each in its own terminal, from the repository root:

```bash
dotnet run --project src/Crawler.Api        # http://localhost:5080
```

```bash
dotnet run --project src/Crawler.Worker     # http://localhost:5081
```

```bash
cd web && npm install && npm run dev        # http://localhost:5173  (proxies /api to :5080)
```

Open **http://localhost:5173** and use **Use sample site** for an offline demo. Unit tests run without Docker
(`dotnet test tests/Crawler.UnitTests`); the integration tests use Testcontainers and therefore need Docker.

### Local development with Docker for the infrastructure only

```bash
docker compose -f docker-compose.yml -f docker-compose.dev.yml up -d postgres rabbitmq   # publishes 5432 / 5672 on localhost
dotnet run --project src/Crawler.Api                         # http://localhost:5080
dotnet run --project src/Crawler.Worker                      # http://localhost:5081
cd web && npm install && npm run dev                         # http://localhost:5173 (proxies /api to :5080)
```

### Tests

```bash
dotnet test tests/Crawler.UnitTests          # unit tests, no external services
dotnet test tests/Crawler.IntegrationTests   # needs Docker: spins up PostgreSQL with Testcontainers
cd web && npm ci && npm run lint && npm run build
```

[CI](.github/workflows/ci.yml) builds and tests the backend, lints and builds the frontend, then starts the full
Compose stack. The smoke test submits the bundled site through nginx, omits the depth to exercise the default,
and verifies the job, tree, links and ratio. CI also checks PostgreSQL for deadlocks.
Run `python3 scripts/smoke.py` from the repository root with Compose running to repeat the crawl. If using a
custom web port, set `WEB_PORT` for this command too.

### Try the failure paths

* **Poison message → DLQ:** in the RabbitMQ UI publish `not json` to exchange `crawler.tasks` with routing key `page`.
  It lands in `crawler.page-tasks.dlq` with `x-error` / `x-error-type` headers.
* **Broker down → outbox:** `docker compose stop rabbitmq`, start a crawl: the API still answers `202` and the job stays
  Pending. `docker compose start rabbitmq`: within a few seconds the outbox relay publishes it and the job completes.
* **SSRF guard:** crawl `http://postgres:5432/` or `http://169.254.169.254/` – the job fails with `Blocked: …`.
* **Transient failure → retry.** Interrupt PostgreSQL while a worker is processing an existing job and restart it
  before the retry limit. Inspect the worker logs for the attempt number. A new job requires PostgreSQL at submission.

---

## API

| Method | Path | Description |
|---|---|---|
| `POST` | `/api/jobs` | Body `{ "url": "https://example.com", "maxDepth": 2 }` → `202 { "jobId": "…" }` |
| `GET` | `/api/jobs/{jobId}` | Status, timestamps, failure reason, progress counters |
| `GET` | `/api/jobs/{jobId}/tree` | Hierarchical result: each node has URL, status, link counts, `domainLinkRatio`, children |
| `GET` | `/api/jobs/{jobId}/pages/{pageId}/links` | All outgoing links of one page (internal/external) |
| `GET` | `/api/jobs?page=1&pageSize=20` | History, most recent first, paginated (`totalCount` included) |
| `POST` | `/api/jobs/{jobId}/cancel` | Cancel a Pending/Running job (`204`, or `409` if already finished) |
| `GET` | `/health`, `/health/live` | Dependency health (Postgres, RabbitMQ, and on the worker: consumer) / liveness |

Errors are RFC 7807 problem details and include the `correlationId`. `X-Correlation-Id` is accepted on requests and echoed on responses.

---

## Architecture

```
src/
  Crawler.Domain          pure rules, no dependencies: UrlNormalizer, DomainMatcher, DomainLinkRatioCalculator,
                          PageLinkAnalysis, status enums, CrawlPageMessage contract
  Crawler.Application     use cases + ports: JobService (API side), CrawlPageHandler (worker side),
                          PageTreeBuilder, interfaces for store / publisher / fetcher / HTML extractor
  Crawler.Infrastructure  adapters: PostgreSQL (Dapper + explicit SQL), RabbitMQ (topology, publisher, consumer),
                          HttpClient fetcher with resilience pipeline, AngleSharp link extractor, health checks, logging
  Crawler.Api             Service A: minimal API endpoints, correlation-id middleware, problem details
  Crawler.Worker          Service B: hosts the RabbitMQ consumer (+ /health)
web/                      React + TypeScript (Vite), served by nginx which also reverse-proxies /api
tests/
  Crawler.UnitTests       normalisation, ratio, extraction, tree, handler & job-service logic with fakes, messaging
  Crawler.IntegrationTests real pipeline on local HTML fixtures + real PostgreSQL (Testcontainers)
```

### Key choices

* **Parallel work at each depth.** A worker claims links as it saves a page. The last worker to finish a depth
  publishes the next depth as individual page tasks. This lets siblings run concurrently and keeps a fast, longer
  path from claiming a URL before a shorter path. A slow sibling can delay the next level, so each fetch has a deadline.
* **The database is the source of truth; the broker only carries work.** Every task points at a pre-claimed `crawl_pages` row,
  which makes idempotency, progress and completion detection simple SQL.
* **Persistence lives with the worker** (it writes pages and edges directly) – no extra "results" message hop and no
  dual-write from the API. The API only creates jobs and reads.
* **Dapper + hand-written SQL** instead of EF Core: the interesting parts (conditional updates, `ON CONFLICT`, `unnest` bulk
  inserts, row locks) are explicit and reviewable.
* **Crawl scope:** only links inside the starting domain are followed; external links are recorded (edges, ratio) but never fetched.
* **Outbox for job creation.** Creating a job never depends on RabbitMQ being up (see *Publishing* below).
* **Safe by default.** The fetcher only connects to public IP addresses on ports 80/443 (see *Fetch safety*).

### Data model (PostgreSQL)

| Table | Purpose | Keys / indexes |
|---|---|---|
| `crawl_jobs` | job, status, timestamps, failure reason, limits, `page_limit_reached` | PK `id`; `(created_at DESC, id DESC)` for history |
| `crawl_pages` | one row per normalised URL per job: depth, discovered-by parent, status, HTTP status, title, link counts, ratio, error | PK `id`; **UNIQUE `(job_id, url)`**; `(job_id, status)` for progress/completion; `(parent_page_id)` for tree |
| `crawl_edges` | every outgoing link of every crawled page (parent → child URL, internal flag) | **PK `(from_page_id, to_url)`**; `(job_id)` |

Performance notes: progress is a single `count(*) FILTER (…)` over the `(job_id, status)` index; child pages are claimed with
one set-based `INSERT … SELECT FROM unnest(@urls) … ON CONFLICT DO NOTHING`, edges with one `unnest` insert;
the tree is built in memory from one indexed query (bounded by max pages). URLs are capped at 2048 characters so they fit in a B-tree index.

---

## Event-driven design

### Topology (RabbitMQ)

| Exchange (direct) | Queue | Notes |
|---|---|---|
| `crawler.tasks` | `crawler.page-tasks` | work queue, durable, `x-dead-letter-exchange = crawler.dlx` |
| `crawler.retry` | `crawler.page-tasks.retry` | `x-message-ttl = RetryDelayMs` (5 s), dead-letters back into `crawler.tasks` |
| `crawler.dlx` | `crawler.page-tasks.dlq` | poison / exhausted messages, kept for inspection |

All messages are persistent, published with **publisher confirms**, consumed with **manual acks** and a prefetch of 8,
processed with a concurrency of 4 per worker (configurable).

### Message schema — `crawl-page.v1`

```json
{
  "messageId": "1b0f…",                 // unique per publish (diagnostics)
  "jobId": "9c1e…",                     // crawl job
  "pageId": 42,                         // crawl_pages row already claimed for this URL (the idempotency anchor)
  "url": "https://example.com/about",   // normalised absolute URL
  "depth": 1,                           // 0 = start URL
  "correlationId": "c0ffee…",           // from the originating HTTP request, flows into every log line
  "createdAt": "2026-12-16T21:00:00Z"
}
```
AMQP properties: `content_type=application/json`, `type=crawl-page.v1`, `message_id`, `correlation_id`, `delivery_mode=2`.
Headers: `x-attempt` (1-based delivery attempt), plus `x-error` and `x-error-type` on retried / dead-lettered copies.

### Publishing: outbox for job creation

1. One transaction inserts the job (status Pending, `published_at = NULL`) and its root page. The row itself is the outbox entry.
2. The API then tries to publish the root task right away (publisher confirms) and sets `published_at` – the fast path.
3. If the broker is down or slow, the API still returns `202`. `JobOutboxPublisher` (a background service in the API) runs every
   5 s: it selects Pending jobs with `published_at IS NULL` older than 5 s using `FOR UPDATE SKIP LOCKED` (safe with several API
   instances), publishes, waits for the broker confirm, and only then commits `published_at`. A partial index
   (`WHERE published_at IS NULL AND status = 0`) keeps this query cheap.
4. A crash between confirm and commit publishes the task twice – harmless, the worker is idempotent.

Child-page tasks published by the worker use a different recovery path (rule 3 below) instead of an outbox table.

### Idempotency strategy (at-least-once delivery)

1. **Page state.** The worker checks status before fetching, then conditionally updates a queued page inside a
   transaction. A redelivery after commit skips the fetch. Concurrent copies may fetch twice, but only one can save results.
2. **Unique keys.** The database enforces one row per `(job_id, url)` and one edge per `(from_page_id, to_url)`.
3. **Recovery after commit.** The last sibling to finish stamps the next level with its page ID in `released_by`.
   This is separate from the tree parent. If the worker crashes before confirming publication, redelivery
   republishes the unfinished tasks in that batch, including URLs discovered by other siblings.
4. **Concurrent writes.** A load test exposed deadlocks when workers inserted edges before locking the same job.
   The worker now takes a `FOR NO KEY UPDATE` lock on the job before saving results. This serializes page-budget
   checks and the decision to release the next level. The lock is compatible with foreign-key checks.
   Fetching and parsing happen outside the transaction.
5. **Completion.** After commit the worker finishes a running job only when no queued pages remain.

The PostgreSQL integration tests cover duplicate deliveries, a shorter path found late, interrupted publication,
a dead-lettered sibling and eight parallel parents competing for a 37-page budget.

### Retry policy — what is transient

There are two layers on purpose:

| Layer | Handles | Policy |
|---|---|---|
| **HTTP** (`Microsoft.Extensions.Http.Resilience`) | fetching a page: 5xx, 408, 429, network errors, timeouts | 10 s per attempt, 2 retries with exponential back-off + jitter, 30 s total including redirects and streaming the response body, circuit breaker **per host**. If it still fails, the page is stored as **Failed** with the reason – one broken link never fails or blocks the job (only a failing *start URL* fails the job). |
| **Message** (consumer) | infrastructure failures while handling a task: `NpgsqlException` (connection-level or `IsTransient`), `TimeoutException`, socket/IO errors, RabbitMQ connection errors | copy to the retry queue with `x-attempt + 1` (5 s delay), up to **5 attempts**, then DLQ. |

Non-transient = bugs or bad data (e.g. `InvalidOperationException`, constraint/SQL errors with a Postgres error code, malformed
messages) – retrying cannot help, so they go straight to the DLQ.

### DLQ handling

Routed to `crawler.page-tasks.dlq`:
* **poison messages** – not JSON, or missing `jobId` / `pageId` / `url` (never retried);
* **non-transient handler errors** (never retried);
* **transient errors after 5 attempts**.

Each copy keeps the original body and properties and adds `x-error`, `x-error-type`, `x-attempt`; an error log line with
JobId / CorrelationId is written at the same time. The worker then marks the page **Failed** (`Task dead-lettered: …`) and
runs the normal completion check, so one dead-lettered page never leaves its job stuck in Running; a dead-lettered start
page fails the job. This step is best effort: if the database itself is down it can't be recorded, and the page stays
Queued until the message is re-driven. The retry/DLQ copy is confirmed by the broker *before* the original is
acked, so a crash in between can produce a duplicate (handled by idempotency) but never lose a message. Re-driving the DLQ is
a manual operation today (RabbitMQ shovel / management UI "move messages" back to `crawler.tasks`).

---

## Crawling rules

* **HTML only:** responses whose `Content-Type` isn't `text/html` / `application/xhtml+xml` are stored as **Skipped** and not parsed. Bodies are capped at 2 MB.
* **Depth:** start URL = depth 0, default `maxDepth` 2 (max 5). Links found at max depth are stored as edges but not followed.
* **Normalisation** (`UrlNormalizer`): resolve relative to the page (respecting `<base href>` and the final URL after redirects)
  → only `http`/`https` (`mailto:`, `tel:`, `javascript:` … ignored) → reject URLs with credentials (`user:pass@host`)
  → drop `#fragment` → lower-case scheme/host, IDN host to punycode → drop default port → resolve `.`/`..` segments
  → empty path becomes `/`. Path case, trailing slashes and query order are kept. Fragment-only links (`#top`) are ignored.
  URLs over 2,048 characters are ignored. Within one job each normalised URL is processed at most once.
* **Domain Link Ratio** = internal links / total outgoing links of the page, over **unique** normalised http(s) links;
  0 when a page has no links. Internal links must match the normalized starting host exactly, ignoring case.
* **Limits:** max 200 pages per job (configurable `Crawl:MaxPagesPerJob`; `pageLimitReached` is reported), max 5 redirects,
  max 5,000 distinct links kept per page, timeouts and retries as above.

### Fetch safety (SSRF protection)

* The `SocketsHttpHandler.ConnectCallback` resolves the host and connects **only to public IP addresses** – loopback, private
  (10/8, 172.16/12, 192.168/16), CGNAT, link-local incl. cloud metadata `169.254.169.254`, multicast/reserved, IPv6 ULA/link-local
  and IPv4-mapped variants are refused. Because the check runs on the address actually connected to, it also covers
  DNS rebinding tricks and **every redirect hop**.
* Only ports **80 and 443**. No proxy, no cookies.
* HTML bodies are capped at **2 MB after decompression**; larger pages are **Skipped with a reason** instead of being truncated
  (a partial page would report a wrong ratio). The `Content-Length` header is checked first, then the stream while reading.
* For local experiments against private hosts set `Fetcher__AllowPrivateNetworks=true` on the worker.

---

## Observability

* **Structured JSON logs** on stdout (`Microsoft.Extensions.Logging` JSON console). The API adds `CorrelationId` to every request scope;
  the worker adds `JobId`, `PageId`, `CorrelationId`, `MessageId`, `Attempt` to every line written while handling a task –
  `docker compose logs worker | grep <jobId>` shows a whole crawl. Use `Logging__Format=simple` for human-readable dev logs.
* **Health endpoints:** `/health` (JSON; Postgres, RabbitMQ and – on the worker – whether the consumer is running) and `/health/live`.
  Docker `HEALTHCHECK`s use them.

---

## Assumptions

* `example.com` and `www.example.com` are different hosts. Use the final host in the start URL for sites that redirect between them.
* A page's outgoing links are counted once per unique normalised URL (a nav link repeated in the footer counts once). Self-links count.
* Only same-domain links are crawled; external pages are never fetched.
* The tree shows each page once, under the page that discovered it first; the full link graph is in `crawl_edges` (and the "show links" button).
* Redirects must stay on the same host. If an HTTPS page redirects to a same-host HTTP path on the default port,
  the worker tries that path over HTTPS only. It rejects loops and never falls back to plaintext. Relative links use the final URL.
* A job whose start URL can't be fetched is **Failed**; failures of other pages are recorded per page and the job still **Completes**.

## Known limitations

* Fixed retry delay (single TTL queue), not exponential back-off; DLQ re-drive is manual.
* No sweeper for pages left Queued when a dead-letter could not be recorded (database down at that moment).
* If the worker's consumer channel is closed on the client side (e.g. a publisher-confirm timeout), the worker exits on
  purpose and Docker's restart policy brings it back.
* No `robots.txt`, crawl-delay or per-host politeness/rate limiting. Use it only on sites you're allowed to crawl.
* The outbox covers job creation only; child tasks rely on redelivery-based recovery (see idempotency rule 3).
* Cancellation is cooperative. In-flight HTTP calls can finish, but pages still queued when cancellation commits remain queued in the result.
* Progress uses polling (1.5 s); no SSE/SignalR.
* History uses offset pagination (fine for thousands of jobs; keyset pagination on `(created_at, id)` is the next step and the index already supports it).
* No authentication / multi-tenancy, no data retention policy.
* JavaScript-rendered links are not discovered (no headless browser).

---

## What I built first, what I cut, what's next

**Built first (and why):**
1. **Domain rules + tests** (normalisation, ratio): small, pure, and they drive correctness – the biggest rubric weight.
2. **Data model + idempotent worker path** (claim pages, conditional completion, `ON CONFLICT`): the core of the event-driven
   requirement; everything else (progress, tree, completion) falls out of it.
3. **RabbitMQ topology with retry + DLQ**, then the API, then the UI, then compose/CI/docs.
4. An **integration test on local HTML fixtures with real PostgreSQL**, including duplicate and concurrent delivery – the cheapest
   way to prove idempotency for real rather than with mocks.

**Added after a design review:** bundled sample site, SSRF guard and size limits, stricter URL normalisation, outbox for job creation.

**Cut (and why):** SSE/SignalR, robots.txt/politeness, auth, EF migrations, OpenTelemetry tracing/metrics,
DLQ re-drive tooling, frontend tests. Each is valuable but was lower priority than correctness and delivery semantics within the time box.

**Next steps:**
* Extend the outbox to child tasks (replacing the "re-publish on redelivery" recovery).
* Exponential retry tiers (several TTL queues) and a small DLQ re-drive endpoint/CLI.
* OpenTelemetry traces across API → broker → worker (trace context in message headers) + metrics (pages/s, queue depth, failures).
* Per-host politeness (rate limit, robots.txt).
* SSE for live progress; keyset pagination; virtualised tree for large jobs.
* Frontend component tests with Vitest and React Testing Library.

---

## Implementation summary

* **Service A – Crawl API** (`Crawler.Api`): validates input, creates the job and root page in one transaction, publishes the
  first task (with an outbox relay as fallback), serves status/progress, tree, per-page links, paginated history and cancel; problem-details errors; correlation ids.
* **Service B – Crawl Worker** (`Crawler.Worker`): RabbitMQ consumer with manual acks, retry queue and DLQ; fetches with timeouts +
  retries + per-host circuit breaker behind an SSRF guard; parses with AngleSharp; normalises links; computes the ratio; stores pages/edges idempotently;
  claims and publishes child tasks; detects job completion.
* **PostgreSQL** schema with natural unique keys and targeted indexes; **RabbitMQ** topology declared by the services on start-up.
* **React UI**: Start Crawl (with "Use sample site") → Job Details (status, timestamps, live progress bar, cancel, collapsible tree with ratios and per-page link lists) → History (paginated, click-through), with loading and error states.
* **Quality:** 123 unit tests + 14 integration tests (fixtures, bundled sample site, outbox relay – all on real Postgres), JSON structured logs, health checks, Dockerfiles,
  docker-compose, GitHub Actions CI.
