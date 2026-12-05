# Support Tickets API — Specification

Normative contract for a single-process HTTP API on **C# / .NET 10** (`net10.0`). An implementer should not need to ask about behavior that this document defines. If this document and `enunciado.md` disagree, this document wins on the points listed in [Resolved choices](#3-resolved-choices).

Words: **must** is mandatory, **must not** is forbidden.

Time and timeouts use `TimeProvider`. Classification metrics use `System.Diagnostics.Metrics`.

## 1. Purpose

Client applications submit support tickets. The API stores each ticket, assigns one queue, and lets agents move the status forward. Network retries must not create a second ticket. A slow or failed classifier must not keep the create call open past the time budget. An abandoned create must not leave a ticket behind.

## 2. Scope

In scope:

- Create, get, list, and advance status of a ticket.
- Idempotent create, classification with a hard timeout and `GENERAL` fallback, role-based visibility, offset pagination.
- In-memory storage behind a storage boundary, structured logs, `GET /health`, and in-process classification metrics.

Out of scope:

- A real classifier, a real identity provider, JWT, cookies, or HTTPS termination.
- More than one process, a durable database, or a distributed lock.
- Editing text fields, deleting tickets, comments, attachments, search, or a `customerId` filter.
- Reopening, skipping a status, assigning a human owner, or per-queue agent permissions.
- Reclassification, classifier retries, webhooks, rate limits, and cursor pagination.
- Shipping logs or metrics to an external collector. Tests capture the in-process log sink and meter.

## 3. Resolved choices

These close gaps in the brief. They are normative. `User` means a decision stated in the brief review. `Assumption` means a choice made in this specification.

| Topic | Source | Rule |
| --- | --- | --- |
| Create caller | Assumption | Only `customer` may create. An `agent` receives `403` before the body is read. |
| `customerId` in the body | User | Optional. The stored value is always `X-Customer-Id`. A present value that differs is `403` and does not consume the idempotency key. |
| Replay representation | Assumption | First successful create returns `201`. A later same-key, same-body request returns `200` and the ticket's **current** representation (the same id; status may already have moved). |
| Same body | Assumption | Compared after parsing, not as raw JSON. Fields: `subject`, `description`, `categoryHint`. Omitted hint and JSON `null` match. `customerId` is not part of the comparison. |
| Unknown JSON fields | Assumption | `400` on create and on status change. |
| Status route | Assumption | `PATCH /tickets/{id}` with `{ "status": "<target>" }`. |
| Status body | User | Any of `OPEN`, `IN_PROGRESS`, `RESOLVED` is a valid body. A value outside that enum is `400`. `OPEN` as the target is `409`, not `400`. |
| Hidden ticket | User | After the request passes syntax checks, a customer who gets or patches a ticket they do not own receives `404`, including when the id does not exist. An agent who gets or patches a missing id receives `404`. A customer who patches their own ticket with a valid body receives `403`. |
| Tie-break | Assumption | `createdAt` descending, then canonical id ascending (ordinal string sort). The brief required `createdAt` descending and then `id`, without a direction for `id`. |
| Page | User | Query `page`, 1-based, default `1`. Default `pageSize` is `20`. Maximum `pageSize` is `100`. |
| `pageSize` over max | Assumption | Above `100` is `400`, not clamped. |
| Length limits | Assumption | `subject` 1–200, `description` 1–4000, `categoryHint` 1–100 when present, `X-Customer-Id` and body `customerId` 1–100, `Idempotency-Key` 1–128. |
| Length unit | Assumption | Text limits use `string.Length` (UTF-16 code units), not bytes and not grapheme clusters. |
| Body size | User | A `POST` or `PATCH` body larger than 65536 bytes is `413`. |
| Whitespace | Assumption | No trimming. A whitespace-only required string is `400`. `"ab"` and `"ab "` differ for idempotency. A whitespace-only `X-Customer-Id` is `401`, not a length error. |
| Key charset | Assumption | `Idempotency-Key` matches `^[A-Za-z0-9._~-]+$`. Comparison is case-sensitive. |
| Identifiers | Assumption | Ticket id is a generated UUID, stored and returned as 36 lowercase hex characters with hyphens. A GET or PATCH accepts any parseable UUID and looks up the canonical value. An unparseable id is `400`. |
| Error body | Assumption | `{ "code": "<code>", "message": "<fixed English phrase>" }`. Messages must not include request content. Tests assert `code` and the HTTP status, not the sentence. |
| Idempotency lifetime | User | Scoped to the authenticated customer. Valid while `now < storedAt + 24 hours`. The window does not slide. At `now == expiresAt` the record is expired. |
| Clock | User | `TimeProvider` supplies UTC instants and both the classification timeout and the request deadline. |
| Classifier default | Assumption | With no test double and default configuration, create assigns `GENERAL` immediately. |
| Content-Type | User | Defined here, not left to the host. `POST` and `PATCH` require media type `application/json`, optionally with `charset=utf-8`. Comparison is case-insensitive. Anything else, including a missing header, is `415`. |
| Negative classification latency | User | `Classification:SimulatedLatencyMilliseconds` below `0` is invalid and must fail startup. A value greater than or equal to the internal timeout stays valid; the timeout wins. |
| Request id | User | The server generates `X-Request-Id` for every response and ignores a client-supplied value. |

## 4. API contract

Base path is the host root. No `/api` prefix.

Successful ticket:

```json
{
  "id": "3f1c2c2e-7b2a-4e4a-9c1d-6a0b1e8f4d21",
  "customerId": "cust-100",
  "subject": "Card charged twice",
  "description": "The second charge posted today.",
  "categoryHint": "payments",
  "queue": "PAYMENTS",
  "status": "OPEN",
  "createdAt": "2026-12-04T15:00:00.000Z",
  "updatedAt": "2026-12-04T15:00:00.000Z"
}
```

`categoryHint` is JSON `null` when the client omitted it. Timestamps are UTC with a `Z` suffix and millisecond precision.

`createdAt`, `updatedAt` on create, and `storedAt` are the same value: `TimeProvider.GetUtcNow()` taken once at the successful commit, immediately before the ticket and the idempotency record are written. They are not the arrival time. A status change sets `updatedAt` to a new `GetUtcNow()` at the conditional write and changes no other timestamp.

Enums are exact uppercase: queues `PAYMENTS`, `SHIPPING`, `ACCOUNT`, `GENERAL`; statuses `OPEN`, `IN_PROGRESS`, `RESOLVED`. Roles are exact lowercase: `customer`, `agent`.

### 4.1 `POST /tickets`

Headers:

| Header | Required | Rule |
| --- | --- | --- |
| `X-Role` | yes | `customer` to proceed. `agent` is `403`. Anything else, or a missing header, is `401`. |
| `X-Customer-Id` | yes for `customer` | Identity. Missing, empty, or whitespace-only is `401`. Longer than 100 code units is `400`. |
| `Idempotency-Key` | yes | See [section 7](#7-idempotency-and-concurrency). Missing or illegal is `400`. |

Body fields, and no others: `subject` (required string), `description` (required string), `customerId` (optional string), `categoryHint` (optional string or `null`).

Success: `201` the first time that key is stored for that customer. Body is the ticket. `Location` is `/tickets/{id}`. Status is `OPEN`. Queue is the classification result. `customerId` equals `X-Customer-Id`.

Replay: `200`, current ticket, same `Location`.

### 4.2 `GET /tickets/{id}`

Allowed for the owning customer and for any agent. Response `200` with the ticket.

After syntax checks: a missing id, or a customer asking for someone else's id, is `404` and `{ "code": "not_found" }`. Those two cases must use the same status and the same `code`.

### 4.3 `GET /tickets`

Query parameters, each optional and at most one occurrence:

| Parameter | Rule |
| --- | --- |
| `queue` | Exact queue enum, or omit. |
| `status` | Exact status enum, or omit. |
| `page` | Integer ≥ 1. Default `1`. |
| `pageSize` | Integer from 1 to 100. Default `20`. |

Filters are AND. A customer is always additionally restricted to their own `customerId`. An agent sees every customer. There is no sort parameter.

`200`:

```json
{
  "items": [],
  "page": 1,
  "pageSize": 20,
  "totalCount": 0
}
```

`items` is the page after filtering, ordered by `createdAt` descending and then by canonical `id` ascending. `totalCount` is the filtered total before paging. A page past the end is `200` with `items: []` and the real `totalCount`.

A repeated query key, a non-integer, an out-of-range page or page size, or an unknown enum is `400`.

### 4.4 `PATCH /tickets/{id}`

Body: `{ "status": "<target>" }` and no other fields. `<target>` may be any status enum value.

The only legal changes are `OPEN` → `IN_PROGRESS` and `IN_PROGRESS` → `RESOLVED`. Sending the current status, `OPEN` as the target, a backward move, or a skip is `409` `{ "code": "status_conflict" }`. A target outside the enum is `400`, not `409`.

Success: `200` with the updated ticket. `updatedAt` is the clock at the write.

Customer and own ticket, valid body: `403`. Customer and a ticket that is missing or owned by someone else, valid body: `404`. Agent and missing id, valid body: `404`.

### 4.5 `GET /health`

No authentication. Missing role headers are not an error. The handler must not read tickets, customer ids, or the classifier.

`200`:

```json
{ "status": "healthy" }
```

The body must not contain ticket text, ids, queue, or customer data.

### 4.6 Status codes

| HTTP | `code` | When |
| --- | --- | --- |
| 200 | — | Replay, get, list, health, successful status change |
| 201 | — | Ticket stored for the first time |
| 400 | `validation_error` | Schema, text bounds, query, bad UUID, bad idempotency key, `X-Customer-Id` longer than 100 |
| 401 | `unauthorized` | Missing or unknown `X-Role`, or customer without a usable `X-Customer-Id` |
| 403 | `forbidden` | Agent create; body `customerId` mismatch; customer patches own ticket with a valid body |
| 404 | `not_found` | Hidden or missing ticket after syntax checks |
| 409 | `idempotency_conflict` | Same customer and key, different body, `now < expiresAt` |
| 409 | `status_conflict` | Target is in the enum but is not the next step, or the conditional write lost |
| 413 | `payload_too_large` | `POST` or `PATCH` body larger than 65536 bytes |
| 415 | `unsupported_media_type` | `POST` or `PATCH` without `application/json` |
| 500 | `internal_error` | Store failure. No ticket and no idempotency row are left behind |

Every response includes `X-Request-Id` and `Content-Type: application/json` when there is a body. The server generates a new unique `X-Request-Id` for each request and ignores any `X-Request-Id` sent by the client. `401` / `403` / `404` / `409` / `413` / `415` / `500` bodies must not contain the ticket. Error messages are fixed phrases and must not interpolate request content or exception messages.

### 4.7 Precedence by route

The first matching row wins. A failed row must not write a ticket or an idempotency record and must not call the classifier. `X-Customer-Id` on an agent is ignored, including when it is missing or longer than 100.

| Step | `POST /tickets` | `GET /tickets/{id}` | `GET /tickets` | `PATCH /tickets/{id}` | `GET /health` |
| --- | --- | --- | --- | --- | --- |
| 1 | `X-Role` missing or unknown → `401` | same | same | same | no auth |
| 2 | Customer id missing or whitespace-only → `401`. Customer id longer than 100 → `400` | same | same | same | — |
| 3 | Agent → `403` | Id not a UUID → `400` | Bad or repeated query → `400` | Id not a UUID → `400` | `200` |
| 4 | Bad or missing `Content-Type` → `415` | Load ticket | Execute the list | Bad or missing `Content-Type` → `415` | — |
| 5 | Body larger than 65536 bytes → `413` | Customer, missing or not owner → `404`. Else `200` | — | Body larger than 65536 bytes → `413` | — |
| 6 | Bad JSON, unknown field, text bounds, bad idempotency key → `400` | — | — | Bad JSON, unknown field, or status outside the enum → `400` | — |
| 7 | Body `customerId` present and different → `403` | — | — | Load ticket | — |
| 8 | Idempotency and create ([section 7](#7-idempotency-and-concurrency)) | — | — | Customer, missing or not owner → `404`. Customer and owner → `403`. Agent and missing → `404`. Agent and present → transition | — |

Consequences locked by this order:

- A customer sending an unparseable id receives `400`, even if the body is also invalid.
- An agent patching a well-formed id that does not exist, with a body that is not in the status enum, receives `400`, not `404`.
- A customer patching their own ticket with a body outside the enum receives `400`, not `403`.
- A customer whose `X-Customer-Id` is longer than 100 receives `400` on every authenticated route, before the id is loaded.
- An agent `POST` receives `403` even when `Content-Type` is missing or the body is invalid.

## 5. Data model and invariants

**Ticket:** `id`, `customerId`, `subject`, `description`, `categoryHint` (nullable), `queue`, `status`, `createdAt`, `updatedAt`.

**Idempotency record:** `customerId`, `key`, `bodyFingerprint`, `ticketId`, `storedAt`, `expiresAt`. `expiresAt = storedAt + 24 hours`. Both are `DateTimeOffset` from `TimeProvider`.

Fingerprint: UTF-8 of the three comparison fields with a length prefix so the boundaries cannot collide. `categoryHint` uses an empty marker when absent. The algorithm may be any stable encoding that implements [section 3](#3-resolved-choices); tests must not depend on the hash text.

Invariants:

1. `id` is unique. `customerId`, `subject`, `description`, `categoryHint`, `queue`, and `createdAt` never change after insert.
2. `queue` is one of the four queues. `status` starts at `OPEN` and changes only by one legal step.
3. At most one unexpired idempotency record exists for a pair (`customerId`, `key`).
4. That record's `ticketId` refers to a stored ticket. The ticket and the record commit or roll back together.
5. A request never returns a ticket whose `customerId` is not the caller's when the role is `customer`.
6. Two customers may use the same key string. Their records and locks do not interact.

Persistence is in memory, behind an interface that owns tickets, idempotency records, and the conditional status update. The HTTP contract depends only on that interface.

Why memory: the brief allows memory or a local database and asks for one correct process, not durability. One in-memory store plus in-process locks is enough to make idempotency and lost status updates testable inside the exercise. A database would not change the HTTP contract. The accepted limitation is that a restart deletes tickets and idempotency records, so a retry after restart can create a second ticket. Replacing the memory class later must not require an HTTP change.

The status update is conditional: it writes only if the stored status is still the required source status. A failed condition returns `409` and does not change `updatedAt`.

Resource bounds:

- On every create that reaches the storage boundary, and before classification, delete every idempotency record with `now >= expiresAt`. Do not delete the tickets those records point at.
- Store mutations (sweep, commit, rollback, and status update) share one mutual exclusion. That exclusion is not held while the classifier runs, so two different keys can classify together.
- The per-key lock is taken only for the in-flight create and released on every path, including success, caller cancellation, timeout, and store failure. When the last waiter leaves, the lock entry is removed.
- Distinct keys, and the same key for distinct customers, do not share a per-key lock. A status update must not take a create lock.

## 6. Authentication and authorization

Local stand-in, **not acceptable in production**:

| Header | Meaning |
| --- | --- |
| `X-Role` | `customer` or `agent`, supplied by the caller |
| `X-Customer-Id` | Customer identity. Required for `customer`. Ignored for `agent`. |

The server must not accept the body as identity. It must not invent a customer id. Route precedence is [section 4.7](#47-precedence-by-route), not a single global order.

Production replacement, to be repeated in the README: a signed token from an identity provider; role and customer id taken from verified claims; no client-asserted role header; least privilege per route; short-lived credentials and a way to revoke them. Do not implement that replacement in this exercise.

| Operation | customer | agent |
| --- | --- | --- |
| `POST /tickets` | Own id only | `403` |
| `GET /tickets/{id}` | Own ticket, else `404` | Any existing ticket, else `404` |
| `GET /tickets` | Own tickets only | All tickets |
| `PATCH /tickets/{id}` | `400` if the body is not a status enum; else `403` if own, `404` if not visible | `400` if the body is not a status enum; else legal transition, or `404` / `409` |
| `GET /health` | Not required | Not required |

## 7. Idempotency and concurrency

Scope is the authenticated customer id plus `Idempotency-Key`. The record is live while `now < expiresAt`. Expiry uses `TimeProvider`. An expired record is deleted by the sweep in [section 5](#5-data-model-and-invariants) and must not cause `409` or a replay. The next create stores a new record and a new ticket. The old ticket remains.

Same key, same fingerprint, still live: do not call the classifier; return the current ticket with `200`.

Same key, different fingerprint, still live: `409` `idempotency_conflict`. Do not call the classifier. Do not change the stored ticket.

One leader calls the classifier for a given (`customerId`, `key`) at a time. Waiters block on that attempt and do not call the classifier while the leader is in flight.

| Leader outcome | Waiters already blocked on that attempt |
| --- | --- |
| Commit | Same fingerprint → `200` and that ticket. Different fingerprint → `409`. No further classifier call. |
| Store throws | Every waiter receives `500` `internal_error`. No waiter calls the classifier. Nothing is stored. |
| Caller cancels before commit | Nothing is stored. Waiters are not cancelled. One waiter is promoted and becomes the leader. |

A request that arrives after the attempt has finished is a new attempt. A retry after a `500` may therefore call the classifier once and commit.

The leader's call is the only call for a commit or for a store failure. A promoted waiter after caller cancellation may call once. That second start is allowed only because the cancelled call did not commit.

Each create has a deadline of its arrival instant plus 2 seconds, both read from `TimeProvider`. Time spent waiting for the lock counts. The timeout passed to the classifier is `min(1500 ms, time remaining until the deadline)`. The API must stop waiting when that timeout fires even if the port ignores the token, and must then release the lock. It must not start or continue a classifier call past the deadline. If the remaining time is already 0 when a request becomes leader, it does not call the port; it commits `GENERAL` with result `fallback_timeout`.

Two status patches that both require `OPEN` result in one `200` and one `409`.

## 8. Timeouts and failure behavior

### 8.1 Classifier contract

The port receives `subject`, `description`, `categoryHint` (`null` when omitted), and a `CancellationToken`. It must not receive `customerId`.

It returns one of the four queues. A throw is a failure. Any other value is unrecognized. The port's token is linked to two independent sources: the internal timeout from [section 7](#7-idempotency-and-concurrency), and the HTTP caller. The API records which source fired. A shared token with no recorded source is not enough to choose the row below:

| Observation | Commit | `classificationResult` | HTTP |
| --- | --- | --- | --- |
| One of the four queues before the internal timeout | that queue | `assigned` | `201` |
| Throw before the internal timeout | `GENERAL` | `fallback_error` | `201` |
| Internal timeout, caller still connected | `GENERAL` | `fallback_timeout` | `201` |
| Unrecognized value | `GENERAL` | `fallback_invalid` | `201` |
| Caller cancellation before commit | nothing | `caller_cancelled` | the call aborts; tests must not require an HTTP status |

Caller cancellation is not a classifier failure and must not use `fallback_timeout`. If the caller token and the internal timeout fire together, caller cancellation wins and nothing is stored. A result that arrives after the decision is discarded and must not change the ticket. There is no second call for the same leader and no background reclassification.

Cancellation after a successful commit does not roll back. A later retry with the same key and body is a normal `200` replay.

Default in-process simulator (configuration, not a remote service):

| Setting | Default | Meaning |
| --- | --- | --- |
| `Classification:Mode` | `ReturnQueue` | `ReturnQueue`, `Fail`, or `Hang` |
| `Classification:Queue` | `GENERAL` | Used only by `ReturnQueue` when the call finishes in time |
| `Classification:SimulatedLatencyMilliseconds` | `0` | Wait before `ReturnQueue` or `Fail`. `Hang` waits until the token fires |

`Mode` must be `ReturnQueue`, `Fail`, or `Hang`. `Queue` must be `PAYMENTS`, `SHIPPING`, `ACCOUNT`, or `GENERAL`. `SimulatedLatencyMilliseconds` must be greater than or equal to `0`. Any other value is invalid configuration and must fail startup. If a valid latency is greater than or equal to the internal timeout, the timeout wins. Tests must be able to replace the port so they can return a queue, fail, hang until cancel, return an unrecognized value, record the arguments, and count calls.

### 8.2 Store failure

If the commit throws, the store rolls back: no ticket and no idempotency record for that attempt. The leader and every waiter already blocked on it receive `500` `internal_error`. The classifier is not called again for those requests. Virtual elapsed time for each of those responses stays within 2 seconds because they do not start another classification.

A later request, after that attempt has released the lock, is a new attempt and may call the classifier once.

### 8.3 How tests judge "within 2 seconds"

Tests must not assert wall-clock elapsed time. They use a `TimeProvider` they control.

- A hanging port completes only when virtual time reaches that request's internal timeout (1.5 seconds when the request has not already spent part of its budget).
- Advancing less than that timeout must not complete the hanging call.
- The assertion is that the response is available once virtual time has reached the timeout, and that the virtual elapsed time is at most 2 seconds.
- Store-failure waiters are asserted by outcome and call count, not by a stopwatch.

## 9. Observability

Log one structured event for each of these outcomes. Do not log successful `GET /health`.

| Event | When | Required fields |
| --- | --- | --- |
| `TicketCreateCompleted` | Create `201` or replay `200` | `requestId`, `ticketId`, `queue`, `classificationResult`, `classificationLatencyMs`, `httpStatus`, `durationMs`, `role` |
| `TicketGetCompleted` | Get `200` | `requestId`, `ticketId`, `httpStatus`, `durationMs`, `role` |
| `TicketListCompleted` | List `200` | `requestId`, `httpStatus`, `durationMs`, `role`, `resultCount` |
| `TicketStatusChanged` | Status `200` | `requestId`, `ticketId`, `previousStatus`, `newStatus`, `httpStatus`, `durationMs`, `role` |
| `RequestRejected` | `400`, `401`, `403`, `404`, `409`, `413`, `415` | `requestId`, `route`, `httpStatus`, `errorCode`, `durationMs`, `role` when authentication succeeded |
| `RequestFailed` | `500` | `requestId`, `route`, `httpStatus`, `errorCode`, `exceptionType`, `stackTrace`, `durationMs` |

`requestId` equals `X-Request-Id`. `classificationLatencyMs` is the virtual wait of that classification, or `0` when the classifier was not called. Replay uses `classificationResult` `replay` and does not record a metric. `exceptionType` is the full type name. `stackTrace` is the frame text only.

Logs, metrics, and error messages must not contain, even inside a longer string: `subject`, `description`, `categoryHint`, `customerId`, the raw `X-Customer-Id`, `Idempotency-Key`, the raw body, the fingerprint input, or `Exception.Message`. `RequestFailed` must not use `Exception.ToString()`.

Meter name: `SupportTickets`. Histogram name: `support_tickets.classification.latency`, unit `ms`. The only tag is `result`, with values `assigned`, `fallback_timeout`, `fallback_error`, `fallback_invalid`, and `caller_cancelled`. Record one sample when a leader's classification attempt finishes or is abandoned by the caller. Do not record a sample for a waiter that did not call, a replay, a validation failure, or a conflict that did not call. No tag may carry customer data, ticket text, or the idempotency key.

## 10. Acceptance criteria

Tests are automated and run in one process. Time-sensitive cases use a controllable `TimeProvider`. Classifier cases use the test port unless a criterion says otherwise. Virtual time is the only clock those tests read.

### AC-01 Create

- **Given** a frozen `TimeProvider`, a customer, a valid `Idempotency-Key`, and a classifier that returns `PAYMENTS` immediately
- **When** the customer posts `subject`, `description`, a matching `customerId`, and `categoryHint`
- **Then** the response is `201`, `Location` ends with the returned id, `status` is `OPEN`, `queue` is `PAYMENTS`, `customerId` equals `X-Customer-Id`, `categoryHint` is stored, and `createdAt` equals `updatedAt` equals the frozen instant
- **Given** the same customer omits `customerId` and `categoryHint`
- **When** they post `subject` and `description` with a new key
- **Then** the response is `201`, `customerId` equals the header, and `categoryHint` is `null`

### AC-02 Repeated and concurrent create yields one ticket

- **Given** a ticket was created for key `K` and fingerprint `F` at instant `T`
- **When** the same customer repeats the request at `T + 24 hours - 1 ms`, after an agent has moved the status to `IN_PROGRESS`
- **Then** the response is `200`, the id is unchanged, the status is `IN_PROGRESS`, one ticket remains for that key, and the classifier was not called again
- **Given** the same stored ticket and no later write to that key
- **When** the same request is sent at exactly `T + 24 hours`, in a separate case from the row above
- **Then** the response is `201`, the id is new, the original ticket still exists, and the classifier is called once
- **Given** the same stored ticket and no later write to that key
- **When** the same request is sent at `T + 24 hours + 1 ms`, in a separate case
- **Then** the response is `201`, the id is new, and the original ticket still exists
- **Given** customer `A` stored key `K`
- **When** customer `B` posts the same key and the same body
- **Then** `B` receives `201` with a different id, `A`'s ticket is unchanged, and the classifier is called for `B`
- **Given** no record for key `K`
- **When** two creates for the same customer, key `K`, and same fingerprint run together
- **Then** the store has one ticket, the classifier was called once, one response is `201`, the other is `200`, and both bodies have that id
- **Given** the store throws on commit
- **When** two creates for the same customer, key, and body are in flight together
- **Then** both responses are `500` `internal_error`, the classifier was called once, and no ticket or idempotency record remains
- **When** the store then accepts commits and the same customer retries that key and body
- **Then** the response is `201`, the classifier is called once for the retry, and exactly one ticket is stored
- **Given** an expired idempotency record for customer `A` and a live record for customer `B`, observed through the storage boundary
- **When** a create for a third key reaches that boundary
- **Then** `A`'s expired record is gone, `A`'s ticket remains, `B`'s live record remains, and the third key has its own new record

### AC-03 Same key, different body

- **Given** a ticket exists for key `K` and subject `A`, and `now < expiresAt`
- **When** the same customer sends key `K` with subject `B`
- **Then** the response is `409` `idempotency_conflict`, the body does not contain the ticket, the stored subject is still `A`, and the classifier is not called again
- **Given** no record yet for key `K`
- **When** two creates for the same customer and key use different subjects at the same time
- **Then** one response is `201`, the other is `409` `idempotency_conflict`, one ticket is stored, and the classifier was called once

### AC-04 Queue assigned by classification

- **Given** the classifier returns a queue before the internal timeout
- **When** a customer creates a ticket
- **Then** the stored and returned `queue` equals that result
- **And** the port received that ticket's `subject`, `description`, and `categoryHint`, and did not receive `customerId`
- **And** this holds for each of `PAYMENTS`, `SHIPPING`, `ACCOUNT`, and `GENERAL`

### AC-05 Fallback and response within 2 seconds

- **Given** a controllable `TimeProvider` and a classifier that returns only when its token is cancelled
- **When** a customer creates a ticket and the test advances virtual time by 1.5 seconds
- **Then** the response is `201`, `queue` is `GENERAL`, the recorded result is `fallback_timeout`, the classifier was started once, virtual elapsed time is at most 2 seconds, and a result delivered after that decision does not change the queue
- **And** advancing virtual time by less than 1.5 seconds does not complete that call
- **And** the test does not read wall-clock time
- **Given** the classifier throws, or returns a value outside the four queues
- **When** a customer creates a ticket
- **Then** the response is `201`, `queue` is `GENERAL`, the recorded result is `fallback_error` or `fallback_invalid` respectively, and the call count is one
- **Given** the classifier would return `PAYMENTS` if allowed to finish
- **When** the caller cancels before the port returns
- **Then** no ticket and no idempotency record are stored, the recorded result is `caller_cancelled`, the test does not require an HTTP status for the aborted call, and a later create with the same key and body returns `201`
- **Given** two in-flight creates for the same customer, key, and body, and the leader's caller cancels before commit
- **When** the other request stays active
- **Then** the cancelled request leaves no record, exactly one ticket is stored, and the request that commits started the classifier at most once
- **Given** a fallback ticket was stored
- **When** the owner gets it, and when the owner replays the same key and body
- **Then** the queue is still `GENERAL` and the replay does not call the classifier

### AC-06 Get by id

- **Given** a ticket owned by customer `A`, and an agent
- **When** `A` or the agent gets that id, including an uppercase form of the UUID
- **Then** the response is `200` and the body matches the stored ticket
- **Given** a well-formed UUID that was never issued
- **When** `A` or the agent gets it
- **Then** the response is `404` `not_found`

### AC-07 Paginated and filtered list

- **Given** an agent and 21 tickets whose `createdAt` values increase with each insert
- **When** the agent lists tickets without `page` or `pageSize`
- **Then** the response is `200`, `page` is `1`, `pageSize` is `20`, `totalCount` is `21`, `items` has 20 tickets, and each `createdAt` is greater than or equal to the next
- **When** the agent requests `page=2`
- **Then** `items` has the one remaining ticket and `totalCount` is still `21`
- **Given** two tickets with the same `createdAt` and different ids, using a frozen clock
- **When** the agent lists a page that contains both
- **Then** the id that comes first in ordinal ascending order of the canonical form is returned first
- **Given** tickets in different queues and statuses
- **When** the agent filters by `queue` and `status` together
- **Then** every item matches both values, and `totalCount` counts only matches
- **Given** fewer tickets than one page
- **When** the agent requests `pageSize=100`
- **Then** the response is `200` and `pageSize` is `100`
- **Given** no ticket matches the filter
- **When** the agent lists with that filter
- **Then** the response is `200`, `items` is empty, and `totalCount` is `0`
- **Given** a filtered total of 21 and `pageSize` 20
- **When** the agent requests `page=3`
- **Then** the response is `200`, `items` is empty, and `totalCount` is `21`

### AC-08 Status transitions

- **Given** an `OPEN` ticket and a controllable clock
- **When** an agent patches `IN_PROGRESS`, the clock advances by 1 ms, and the agent patches `RESOLVED`
- **Then** both responses are `200`, the final status is `RESOLVED`, and the second `updatedAt` equals the advanced instant and is greater than the first `updatedAt`
- **Given** an `OPEN` ticket
- **When** an agent patches `RESOLVED`, or patches `OPEN`
- **Then** the response is `409` `status_conflict` and the stored status stays `OPEN`
- **Given** an `IN_PROGRESS` ticket
- **When** an agent patches `OPEN`
- **Then** the response is `409` `status_conflict` and the status stays `IN_PROGRESS`
- **Given** a `RESOLVED` ticket
- **When** an agent patches `IN_PROGRESS`
- **Then** the response is `409` and the status stays `RESOLVED`
- **Given** an `OPEN` ticket
- **When** two agents patch `IN_PROGRESS` at the same time
- **Then** one response is `200`, the other is `409` `status_conflict`, and the stored status is `IN_PROGRESS`

### AC-09 Authorization

- **Given** customer `A` owns a ticket and customer `B` owns another
- **When** `A` gets `B`'s id, or `A` lists tickets
- **Then** the get is `404` `not_found` with the same `code` as an unknown id, and the list contains only `A`'s tickets
- **Given** `A` sends a body `customerId` of `B`
- **When** `A` creates
- **Then** the response is `403` `forbidden`, nothing is stored, and the same key can still create for `A` afterward
- **Given** a valid agent
- **When** the agent creates, or patches `A`'s ticket with the legal next status
- **Then** create is `403`, and the patch is `200`
- **Given** customer `A` and a valid next status
- **When** `A` patches their own ticket, or patches `B`'s id
- **Then** the own patch is `403` and `B`'s id is `404`

### AC-10 Observability without sensitive data in logs

- **Given** a capturing log sink, a meter listener, and a create whose `subject`, `description`, `categoryHint`, `X-Customer-Id`, and `Idempotency-Key` are distinct sentinels
- **When** the create succeeds
- **Then** `X-Request-Id` equals `requestId` on `TicketCreateCompleted`, that event includes `ticketId`, `queue`, `classificationResult`, and `classificationLatencyMs`, and the histogram `support_tickets.classification.latency` has one sample whose only tag is `result=assigned`
- **And** no log line, error message, or metric tag contains a sentinel
- **Given** the same sentinels and a request rejected as `400`
- **When** the error is returned
- **Then** the error `message` and the logs do not contain a sentinel
- **Given** a stored ticket whose text fields are sentinels
- **When** the owner gets it and an agent lists it
- **Then** `TicketGetCompleted` and `TicketListCompleted` are written and neither contains a sentinel
- **Given** a store failure whose `Exception.Message` is a sentinel
- **When** the create returns `500`
- **Then** `RequestFailed` includes `exceptionType` and `stackTrace`, and neither the log nor the response contains the sentinel
- **Given** no auth headers
- **When** the caller requests `GET /health`
- **Then** the response is `200`, the JSON object has only `status` equal to `healthy`, and it contains none of the sentinels

### AC-11 Input validation

Each row is **Given** a customer with valid auth unless the row says otherwise, **When** the request is sent, **Then** the response matches. No row persists a ticket or changes a status.

| Request | Result |
| --- | --- |
| Missing `subject`, missing `description`, whitespace-only `subject` or `description`, `subject` longer than 200, `description` longer than 4000 | `400` `validation_error` |
| `categoryHint` `""` or longer than 100, or body `customerId` longer than 100 | `400` `validation_error` |
| Create or patch body with an unknown property, or patch `status` outside the enum | `400` `validation_error` |
| Missing `Idempotency-Key`, key longer than 128, or key with a space | `400` `validation_error` |
| Customer `GET` or `PATCH` with an unparseable id | `400` `validation_error` |
| Agent `PATCH` of a well-formed unknown id whose `status` is outside the enum | `400` `validation_error` |
| Customer `PATCH` of their own ticket whose `status` is outside the enum | `400` `validation_error` |
| Customer `X-Customer-Id` of 101 code units | `400` `validation_error` |
| `page=0`, `pageSize=0`, `pageSize=101`, `queue=payments`, repeated `queue` | `400` `validation_error` |
| Body is not JSON, with `Content-Type: application/json` | `400` `validation_error` |
| `POST` or `PATCH` with no `Content-Type`, or with `text/plain` | `415` `unsupported_media_type` |
| `POST` body of 65537 bytes | `413` `payload_too_large` |
| Agent `POST` with no `Content-Type` | `403` `forbidden` |
| Missing `X-Role`, `X-Role: admin`, customer missing `X-Customer-Id` | `401` `unauthorized` |

`OPEN` as a patch target is not a validation failure. AC-08 covers it.

## 11. Limitations

- Restart clears tickets and idempotency records. A retry after restart can create a second ticket for the same key.
- Two API processes would not share the store or the locks, so the single-ticket guarantee would not hold.
- The caller chooses `X-Role`. That is enough for local tests and unsafe on a network.
- Offset pages can shift if a ticket is inserted between page requests. Each response is ordered, but it is not a stable cursor.
- A stack trace on `500` can include file paths. It must not include the exception message. Call sites must not embed ticket text in exception messages.

### Proposed cuts (not applied)

These rules stay in force. They are the first cuts if implementation time runs out:

1. Rejecting a repeated query parameter. Accepting the first value would drop that AC-11 row and the "at most one occurrence" rule.
2. Failing startup when classification configuration is invalid. Acceptance tests replace the port, so this check is off the acceptance path.
3. The AC-07 cases beyond the default page, the second page, and the combined filter: equal `createdAt`, `pageSize=100`, an empty filter, and a page past the end.

## 12. Brief to acceptance criteria

| Brief requirement | Where it is tested |
| --- | --- |
| Create with `subject`, `description`, `customerId`, optional category hint | AC-01 |
| Repeated create does not duplicate; same key and body, including under concurrency | AC-02 |
| Same key and different body | AC-03 |
| Key scope is the customer; lifetime is 24 hours, including the exact `expiresAt` | AC-02 |
| Queue comes from the classifier; all four queues; port input excludes `customerId` | AC-04 |
| Failure, invalid result, or internal timeout stores `GENERAL`; one call; no reclassification | AC-05 |
| Create responds within 2 seconds when classification does not return | AC-05 |
| Caller cancellation before commit stores nothing; a waiter can still complete | AC-05 |
| Store failure leaves no residual row and a later retry can succeed | AC-02 |
| Get by id | AC-06 |
| Paginated list filtered by queue and status | AC-07 |
| Status moves one step; invalid or lost update is `409` | AC-08 |
| Customer sees only own tickets; agent sees all; another customer's id is `404` | AC-09 |
| Body `customerId` that differs from the caller is `403` | AC-09 |
| Local `X-Role` and `X-Customer-Id` authentication | AC-09, AC-11 |
| Precedence, bounds, media type, and body size | AC-11 |
| Diagnose production behavior without logging sensitive data | AC-10 |
| Simulate a slow or failing classifier | AC-04, AC-05, through the test port |
| In-memory store, single process, production-auth note, .NET 10 | Sections 1, 5, and 6. No behavioral criterion |
