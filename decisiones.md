# Decisions

This file records every product and design decision that is already accepted, and why. `SPEC.md` is the normative behavior. This file does not add behavior. If they disagree, `SPEC.md` wins and this file must be corrected.

Dates are the day the decision was accepted. "User" is a choice the owner stated. "Spec" is a choice made to close the brief and later approved with `SPEC.md`. "Architecture" is the implementation shape approved on 2026-12-05.

## 1. Product rules (user)

| Decision | Why |
| --- | --- |
| `Idempotency-Key` is required on create. Scope is the authenticated customer. The record lives 24 hours and does not slide. | Network retries must not create a second ticket. A key with no customer scope would collide across customers. A window with no expiry would block a legitimate later ticket forever. |
| The record is live while `now < expiresAt`. At the exact `expiresAt` it is expired. The old ticket stays. | The boundary has to be testable with a fake clock. One inclusive edge avoids two agents picking opposite comparisons. |
| Same key and same parsed body returns the current ticket (`200` after the first `201`). Same key and a different body returns `409` and does not call the classifier again. | The retry must observe the ticket that exists now, including a status an agent already changed. A frozen copy of the first response would diverge from `GET`. |
| Body equality uses `subject`, `description`, and `categoryHint` after parsing. Omitted hint and JSON `null` match. `customerId` is not part of the fingerprint. | Raw JSON would treat property order as a different ticket. The customer id is identity, not payload. |
| `customerId` is the authenticated `X-Customer-Id`. A different value in the body is `403` and does not consume the key. | Trusting the body would let a client write into another customer's list. |
| Local auth is `X-Role` (`customer` or `agent`) and `X-Customer-Id`. It is not acceptable in production. | The brief allows a simplified mechanism if production auth is documented. The headers make role and ownership testable without an identity provider. |
| A customer who reads another customer's ticket gets `404`, the same code as a missing id. | A `403` would confirm that the ticket exists. |
| Classification waits at most 1.5 seconds, once, with no later reclassification. Failure, an unrecognized result, or the internal timeout stores `GENERAL`. | The create call must answer within 2 seconds when the classifier is down. A second attempt would spend that budget. Changing the queue later contradicts the immutable queue. |
| Caller cancellation before commit stores nothing and is not `fallback_timeout`. Waiters on that key are not cancelled; one is promoted. | A disconnected client must not leave a ticket. The other in-flight caller still wants a result. |
| A store failure rolls back. Waiters already blocked on that attempt receive the same `500` and do not call the classifier. A later request may try once. | A second classification inside the same wave can push a waiter past 2 seconds. Sharing the error keeps one call and a clean retry. |
| If a promoted leader has no time left, it stores `GENERAL` with `fallback_timeout` and does not call the port. | This branch is in the approved spec. It avoids a new status code. Two creates that start together do not hit it when the leader releases the key at 1.5 seconds. |
| Status moves only one step: `OPEN` → `IN_PROGRESS` → `RESOLVED`. Any of those three values is a valid body. `OPEN` as a target is `409`. A value outside the enum is `400`. A lost race is `409`. | The chain was fixed by the brief. Treating `OPEN` as a malformed body contradicted the conflict rule. |
| List order is `createdAt` descending, then canonical id ascending (ordinal). `page` is 1-based. `pageSize` defaults to 20, maximum 100. Above 100 is `400`, not clamped. | The brief fixed the default, the maximum, and the primary order. It did not fix the id direction or the overflow behavior. Ascending id is a total order. Rejecting an oversized page makes the client's mistake visible. |
| Persistence is in memory, behind an interface, one process. | The brief allows memory or a local database. One store and in-process locks make the idempotency and status races testable. A database would not change the HTTP contract. Restart may duplicate a retried key. That limitation is accepted. |
| Text length is `string.Length` (UTF-16 code units). Limits: subject 1–200, description 1–4000, hint 1–100, customer id 1–100, idempotency key 1–128. The key matches `^[A-Za-z0-9._~-]+$`. | The brief did not define bounds. Unbounded strings and keys make the in-memory store and the tests unbounded. |
| `POST` and `PATCH` bodies larger than 65536 bytes are `413`. `Content-Type` must be `application/json` (optional `charset=utf-8`), or the response is `415`. | The size closes an in-memory abuse path. The media type is specified here because framework defaults differ between hosts. |
| `GET /health` does not require authentication and returns only `status: healthy`. | The process must be diagnosable without exposing tickets. A probe cannot depend on the local role headers. |
| Clocks and timeouts use `TimeProvider`. "Within 2 seconds" is asserted with virtual time, not the wall clock. `createdAt` and `storedAt` are one reading taken at commit. | Wall-clock assertions flake. The timeout and the timestamps have to move together under test. |
| Precedence is per route: authentication, then header shape, then syntax (id, content type, body size, JSON, enums), then existence and authorization. | A single "authorize, then validate" order cannot decide `403` versus `404` on `PATCH` without reading the id, and it cannot decide `400` versus `404` for an invalid body. |

Syntax checks that follow from those rules: unknown JSON fields are `400`; whitespace-only required strings are `400` and are not trimmed; a whitespace-only `X-Customer-Id` is `401`; only a customer may create; an agent receives `403` before the body is read.

Production authentication, documented and not implemented: a signed token from an identity provider, role and customer id taken from verified claims, no caller-supplied role, least privilege, short lifetime, and revocation.

## 2. Architecture (approved 2026-12-05)

**Decision.** Classification is synchronous inside the create request. The request waits for the port up to `min(1.5s, time left until 2s)`, then commits the ticket and the idempotency record together.

**Why this and not a worker.** The response must contain the final queue, and the queue must never change. A worker that responds first would either publish a provisional queue (forbidden to correct later) or make the client wait anyway. A worker that the request awaits is the same wait plus a channel. The 2 second bound comes from cancelling the wait, not from removing the worker.

**Condition.** `ITicketClassifier.ClassifyAsync` must be asynchronous and must stop when its token fires. A blocking sleep would hold thread-pool threads for every distinct key, because distinct keys classify in parallel. Virtual-time tests do not detect that. No bulkhead semaphore is added: the spec does not require one, and the exercise clock is short.

**Where the rules live.**

| Rule | Owner | Why |
| --- | --- | --- |
| Idempotency, single-flight, timeout reason, fallback, commit | `TicketService` in the domain | One place for the leader/waiter table. The store must not call the classifier. |
| Tickets, idempotency rows, conditional status, expiry sweep | `InMemoryTicketStore` | The HTTP contract depends only on `ITicketStore`. |
| Simulated latency, failure, and hang | `SimulatedTicketClassifier` | The adapter does not decide fallback. It returns a queue, throws, or waits on the token. |
| Status codes, headers, health, request logs | API project | Route precedence is HTTP. The domain does not know `Content-Type` or `X-Request-Id`. |
| Histogram `support_tickets.classification.latency` | `TicketService`, with the BCL `Meter` | The sample exists when the leader finishes or the caller cancels, including when the HTTP response is aborted. |
| Acceptance tests | `tests/TicketApi.Tests` only | Keeps parallel agents off the same files. |

**Logging split.** The service does not log. It returns the classification outcome, the virtual latency, and, on store failure, the exception type and `StackTrace` only. The API writes the single spec event. `Exception.Message` and `Exception.ToString()` are not logged.

**Dependencies.** No application package beyond the shared framework. The test project may add `Microsoft.NET.Test.Sdk`, xUnit, and `Microsoft.AspNetCore.Mvc.Testing` so the real pipeline can be hosted. It may add `Microsoft.Extensions.TimeProvider.Testing` because `CancellationTokenSource(delay, timeProvider)` fires only if the fake clock completes timers. A clock that only changes `GetUtcNow` would leave AC-05 hanging.

**Not adopted.** A concurrency cap in front of the classifier. Repeated query keys stay `400`. Invalid classification settings still fail startup. The extra AC-07 cases stay in the spec.

## 3. Work split

Agents run in parallel only after the contracts in `PLAN.md` are frozen.

| Agent | Owns | Must not edit |
| --- | --- | --- |
| A | Domain service, in-memory store, solution skeleton, contracts | API, classifier, tests |
| B | HTTP endpoints, `Program.cs` | Domain service, store, classifier, tests |
| C | Simulated classifier | Domain service, store, API, tests |
| D | Tests | Production projects, except to fix a seam the plan already names |

Contract files are frozen after step P1. A behavior change requires a spec change first, not a quiet edit during parallel work.
