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

## 4. Classifier adapter (agent C, 2026-12-05)

These choices close the simulator. They do not add product behavior. `SPEC.md` sections 8 and 9 and the ownership table in section 2 still win.

| Decision | Why |
| --- | --- |
| `SimulatedTicketClassifier` does not choose the timeout, the `GENERAL` fallback, or the histogram. | `ITicketClassifier` returns only `ClassifierReply`. A timeout mapped to `Recognized(General)` would be stored as `assigned`. `TicketService` records which cancellation source fired and writes `support_tickets.classification.latency`. |
| There is no failure-rate setting. `Fail` always throws after the configured latency. | The spec modes are `ReturnQueue`, `Fail`, and `Hang`. A probability would be a new setting and would make AC-05 nondeterministic. |
| Invalid `Mode`, invalid `Queue`, or negative `SimulatedLatencyMilliseconds` fails construction and startup. | The spec requires invalid classification configuration to fail startup. `Queue` is checked in every mode. `ClassificationOptionsValidator` is registered from `AddTicketClassification` and `ValidateOnStart` runs it. `Program.cs` was not edited. |
| Accepted spellings are exact: modes `ReturnQueue`, `Fail`, `Hang`; queues `PAYMENTS`, `SHIPPING`, `ACCOUNT`, `GENERAL`. | Those are the spec spellings. Other text is invalid configuration, not `ClassifierReply.Unrecognized`. |
| Latency and `Hang` wait with `Task.Delay(TimeSpan, TimeProvider, CancellationToken)`. `Hang` uses `Timeout.InfiniteTimeSpan` until the token fires. | The call must leave the thread while distinct keys classify together. The service's linked token is what ends a hang and what wins when latency is at least the internal timeout. |
| Token cancellation leaves `ClassifyAsync` as `OperationCanceledException`. It is not converted to a queue or to `SimulatedClassificationException`. | Caller cancellation is not a fallback. The adapter cannot tell an internal timeout from caller cancellation on one shared token. |
| `Fail` throws `SimulatedClassificationException` with the fixed message `Simulated classification failed.` | A throw is a classification failure. The message carries no ticket text. Any non-cancellation throw is still `fallback_error` for the service. |
| If the hang delay completes without cancellation, the method throws `InvalidOperationException`. | That completion must not fall through and return a queue. |
| The simulator never returns `ClassifierReply.Unrecognized`. | An invalid queue never starts. An unrecognized result remains a behavior of the test port. |
| Mode, queue, and latency are copied in the constructor. | Each call uses the values accepted at startup. |
| A missing `Classification` section keeps `ReturnQueue`, `GENERAL`, and `0`. | The spec assumption is that default configuration assigns `GENERAL` immediately. The reply is `Recognized(General)`, so the outcome is `assigned`, not a fallback. |
| No new package, meter, or log was added under `Classification`. | The histogram and the request logs have other owners. A second sample on the same histogram would double-count. |

## 5. HTTP API (agent B, 2026-12-05)

These choices close the HTTP adapter. They do not add product behavior. `SPEC.md` sections 4, 6, and 9 still win. Section 4 of this file recorded that `Program.cs` had not been edited yet; the rows below are the later API wiring.

| Decision | Why |
| --- | --- |
| Stored identity is only `X-Customer-Id`. A body `customerId` that differs, compared ordinal and case-sensitive, is `403` before `ITicketService.CreateAsync`. | The mismatch must not call the classifier or consume the idempotency key. The service still receives `BodyCustomerId` when the values match, and `null` when the field was omitted or JSON `null`. |
| An agent `POST /tickets` is `403` before `Content-Type` and the body are read. `X-Customer-Id` is not read for an agent. | Spec precedence. A long or missing customer header must not turn an agent create into `400` or `401`. |
| `X-Role` must be one header whose value is exactly `customer` or `agent`. `X-Customer-Id` for a customer must be one header. Empty or whitespace-only is `401` before the length check, so 101 spaces are `401`. Longer than 100 code units is `400`. | Multiple values are not a role or an identity. The whitespace check is the earlier precedence row. |
| `X-Request-Id` is a new lowercase GUID (`D` format) per request. A client-supplied value is ignored. The same value is the log `requestId`. | The spec requires a new unique value. Echoing the client header could put a sentinel in the log. |
| Kestrel `MaxRequestBodySize` is unlimited. The API counts body bytes and returns `413` `payload_too_large` above 65536, before JSON parsing. A `Content-Length` above that limit is rejected without reading the rest. | The host's default 413 has no spec error body. The size check has to win over `400`. |
| `Content-Type` must be one `application/json` value, compared case-insensitively, with at most one `charset=utf-8` parameter. Any other parameter or charset is `415`. | The spec allows that charset and no other media type. Extra parameters are not the allowed form. |
| Request JSON uses case-sensitive camelCase names. Duplicate properties and unknown fields are `400`. `categoryHint` null is written on output. Timestamps are UTC, truncated to milliseconds, `yyyy-MM-dd'T'HH:mm:ss.fff'Z'`. Ticket ids in JSON and `Location` are lowercase GUID `D`. `Location` is the relative path `/tickets/{id}`. | Framework defaults differ on case, unknown fields, and timestamp precision. Tests compare the wire shape. |
| `Idempotency-Key` must be one header, length 1–128, matching `^[A-Za-z0-9._~-]+$`, checked after a parseable JSON body and before the body `customerId` mismatch. | Missing and illegal keys are both `400`. The mismatch is the later precedence row, so a bad key stays `400`. |
| Any repeated query key is `400`. A single unknown query key is ignored. `page` and `pageSize` use `NumberStyles.None` (no sign, no whitespace). `page` is an integer ≥ 1 with no smaller cap than `int`. `pageSize` is 1–100. Omitted values default to 1 and 20. Enum text is exact uppercase. | The spec rejects repeats and out-of-range values. It does not reject an unknown key that appears once. Clamping `pageSize` would hide the client's error. |
| `GET` and `PATCH` ids use `Guid.TryParse`. The service is called with that `Guid`. The response id is the canonical lowercase form. | The spec accepts any parseable UUID and returns the canonical value. An unparseable id is `400` after authentication. |
| Customer `PATCH` calls `ChangeStatus` only after the body is a status enum. `Hidden` is `404`, `Forbidden` is `403`, `Conflict` is `409`, agent `Updated` is `200`. If the service returns `Updated` for a customer, the HTTP response is `403` when the ticket customer matches and `404` otherwise. The API cannot undo a write that already happened. A customer response never serializes a ticket whose `customerId` differs. A list that contains one throws, which becomes `500`. | The contract already splits visibility and transition. The extra HTTP guard stops a foreign ticket from leaving the process. Remapping every customer `Conflict` to `403` would confirm a ticket the service had marked as a lost update. |
| On a successful status change, log `previousStatus` is the only legal predecessor: `IN_PROGRESS` came from `OPEN`, `RESOLVED` came from `IN_PROGRESS`. | `StatusResult.Updated` carries the new ticket, not the previous status. |
| Log category is `TicketApi.Tickets`. `route` is `METHOD` plus the route template, such as `POST /tickets`. `resultCount` is the number of items on the page. Replay logs `classificationResult` `replay` and `classificationLatencyMs` `0`. A create whose `Classification` is null logs `missing`. Success and `RequestRejected` are `Information`. `RequestFailed` is `Error` and does not pass the exception object. `401` omits `role`. `GET /health` writes no event. | The spec names the fields and forbids ticket text, customer id, the idempotency key, `Exception.Message`, and `Exception.ToString()`. Health must stay out of the success log. |
| `CreateOutcome.StoreFailed` logs the service's `ExceptionType` and `StackTrace` strings and returns `500` `internal_error` with no ticket. Any other exception becomes the same HTTP body. `OperationCanceledException` while the request is aborted is rethrown and is not `RequestFailed`. | Store failure is a result, not a thrown exception. Caller cancellation must not be stored or reported as `fallback_timeout`. |
| Startup reads `IOptions<ClassificationOptions>.Value` before `Run`. `Program.cs` also registers `ValidateOnStart` for mode `ReturnQueue`/`Fail`/`Hang`, queue `PAYMENTS`/`SHIPPING`/`ACCOUNT`/`GENERAL`, and latency ≥ 0. | Invalid classification must fail startup. `AddTicketClassification` already registers `ClassificationOptionsValidator` with the same three rules, so a bad value currently fails with both messages. The failure text does not include the configured value. |
| No new NuGet package. Production token authentication is not implemented. The only API note is a comment on `RoleHeaders`: a signed token must supply role and customer id. `README.md` was not edited. | The spec puts the production replacement in the README, and that file is outside the API folder. |

## 6. Domain service and in-memory store (agent A, 2026-12-05)

These choices close `TicketService`, `BodyFingerprint`, and `InMemoryTicketStore`. They do not add product behavior. `SPEC.md` sections 5, 7, 8, and 9 still win. Contracts and the DI extension methods were not edited.

| Decision | Why |
| --- | --- |
| One in-flight create exists per (`customerId`, idempotency key), compared ordinal and case-sensitive. The leader is the only caller of `ClassifyAsync`. Waiters block on that attempt. A request that arrives after the attempt is `Completed` starts a new attempt. | Same-key concurrency must classify once. A later retry after `500` must be allowed to classify again. Distinct keys, and the same key for another customer, do not share the flight. |
| Caller cancellation throws `OperationCanceledException` and releases leadership once, in that catch. Waiters are not cancelled. One parked waiter can become the next leader. The flight dictionary entry is removed when the last participant leaves. | The spec promotes one waiter and stores nothing for the cancelled leader. Releasing twice could let two leaders classify. |
| The create deadline is `GetUtcNow()` taken after the forbidden checks, plus 2 seconds. The classifier budget is `min(1500 ms, time left)` and is computed when that request becomes leader. Waiting for the leader counts. At zero time left the port is not called; the leader commits `GENERAL` with `fallback_timeout` and records a `0` ms sample. | The spec starts the budget at arrival and still requires a commit when the promoted leader has no time left. |
| The wait is `Task.WhenAny` of the port task and `Task.Delay(budget, TimeProvider)`, with a `CancellationTokenSource(budget, TimeProvider)` linked to the caller token. The delay is started before `ClassifyAsync`. Caller cancellation wins when both fire. A successful port result wins when that task is the one `WhenAny` returns. A fault before the timeout is `fallback_error`. Every other non-success is `fallback_timeout`, and the timeout source is cancelled so the port is signalled. | A port that ignores its token must still unblock, release the flight, and discard a late result. One shared token cannot name the source. |
| `createdAt`, `updatedAt`, and `storedAt` are one `GetUtcNow()` taken immediately before `CommitCreate`. `expiresAt` is that value plus 24 hours. The sweep instant is an earlier `GetUtcNow()`, used for both `SweepExpired` and `FindIdempotency`. | The spec makes those three commit timestamps equal, and expiry is `now >= expiresAt`. Sweep does not run on `Forbidden`, so a body mismatch does not delete expired rows. |
| The fingerprint is hex of length-prefixed UTF-8 for `subject`, `description`, and `categoryHint`. A null hint writes the marker `-1` instead of a field. Tests must not assert the hex text. | The spec requires a stable boundary-safe encoding and forbids tests from depending on the hash text. |
| `CommitCreate` writes both rows under the store mutex or leaves neither. `FailNextCommit` makes the next commit throw `TicketCommitFailedException` before any write. Its message is the constant `The ticket commit failed.` A second unexpired row for the same pair throws `InvalidOperationException` and does not keep the new ticket. An expired row is replaced. The ticket is not deleted. | Idempotency cannot be check-then-insert. The test seam must roll back, and its message is the AC-10 sentinel. |
| Store failure publishes one settlement. The leader and every waiter already parked return `CreateOutcome.StoreFailed` with `ExceptionType` = `GetType().FullName`, `StackTrace` only, `Ticket` null, and `Classification` null. The histogram sample for that leader was already recorded. A missing ticket for a live idempotency hit is the same outcome with `typeof(InvalidOperationException).FullName` and a null stack. | Waiters must not classify again. `Exception.Message` is not on `CreateResult`. |
| Replay re-reads the ticket by id and returns `ClassificationOutcome.Replay` with latency zero. A different fingerprint returns `IdempotencyConflict` with `Ticket` null. Neither records a metric. | The replay must show a status moved after create. The conflict body must not contain the ticket. |
| `Get` and `ChangeStatus` compare `customerId` ordinal. A customer list with a null or empty id returns an empty page and does not call the store. An agent list passes `customerId: null`. | Null must not mean "every customer". Hidden and missing stay the same result. |
| The legal graph lives in the service: `Open` → `InProgress`, then `InProgress` → `Resolved`. Anything else, including a repeated status, is `Conflict` and does not call `TryAdvanceStatus`. A customer owner is `Forbidden` and is not written. A customer who is missing or not the owner is `Hidden`. The store writes only when the stored status is still `expected`, and only `status` and `updatedAt` change. The returned ticket is the pre-write snapshot plus that new status and timestamp. | The lost update must not change `updatedAt`. A second read could observe a later legal step and report the winner as a conflict. |
| List order is `createdAt` descending, then `Id.ToString("D")` with `StringComparer.Ordinal`. `page` below 1 or `pageSize` below 1 yields no items and the filtered total. A page past the end does the same. The service does not default `page` or `pageSize`. | Canonical text order is not `Guid` numeric order. Defaults and the echoed page fields belong to HTTP. |
| The meter and histogram are static: meter `SupportTickets`, instrument `support_tickets.classification.latency`, unit `ms`, one tag `result`. Recorded for a leader's assigned, fallback, or caller-cancelled decision. Not recorded for replay, conflict, forbidden, or a waiter that did not classify. | A second `Meter` with the same name would duplicate instruments. Replay must not add a sample. |
| Null `IdempotencyKey`, `Subject`, or `Description` throws `ArgumentNullException` before the flight. No NuGet package was added. | Those nulls are programmer errors. HTTP validation owns empty and whitespace strings. |

## 7. Acceptance tests (agent D, 2026-12-05)

These choices close the xUnit suite in `tests/TicketApi.Tests`. They do not add product behavior. `SPEC.md` section 10 still wins. No production file, contract, or project file was edited. No package was added. The suite was re-run after sections 4–6 were present: `dotnet test tests/TicketApi.Tests/TicketApi.Tests.csproj` reported 80 passed, 0 failed, about 1 second.

| Decision | Why |
| --- | --- |
| Every AC is an HTTP test through `WebApplicationFactory<Program>` on the in-memory test server. `ApiFactory` replaces `TimeProvider` with `FakeTimeProvider` at `2026-12-04T15:00:00.000Z`, replaces `ITicketClassifier` with `ScriptedClassifier`, resolves one `InMemoryTicketStore`, and registers `ObservingTicketService` as `ITicketService`. | The plan assigns acceptance to the real pipeline. The wrapper counts `CreateAsync` entries so two creates are released only after both have entered the service and one classification has started. That assumes endpoints resolve `ITicketService` from DI. |
| The assembly disables test parallelization. `HttpClient.Timeout` is 15 seconds. A 20 second `Task.Delay` bounds the in-process handshake. | `SupportTickets` is process-wide, so parallel hosts would share histogram samples. The two limits are hang guards. The passing run finished in about 1 second and did not use them as the assertion. AC-05 advances virtual time only. |
| Log events match `EventId.Name`, the message template, or the formatted message. Property names are compared case-insensitively. `exceptionType` is asserted as `Type.FullName`. Classification tokens are the spec spellings (`assigned`, `fallback_timeout`, `fallback_error`, `fallback_invalid`, `caller_cancelled`). | The spec names the fields and the tokens. It does not name the logger category or the C# property casing. |
| Sentinels are sought in logs and metric tags. A successful ticket body is not scanned. `400` and `500` bodies are scanned. `GET /health` must be exactly one property, `status` = `healthy`, and must add no log entry. | The success JSON is required to contain subject, description, hint, and customer id. Scanning it would fail a correct response. |
| Caller cancellation asserts metric `result=caller_cancelled`, an empty store, and no idempotency hit. It does not require an HTTP status or `TicketCreateCompleted`. | That event is defined for `201` and replay `200`. The aborted call stores nothing. |
| AC-02 store failure calls `InMemoryTicketStore.FailNextCommit()`. AC-10 store failure does not. AC-10 wraps the store and throws `InvalidOperationException` whose message is `EXCEPTIONSENTINEL9F3A`, then expects `exceptionType` `System.InvalidOperationException`. | `FailNextCommit` takes no message. Its production message is the fixed sentence `The ticket commit failed.` A fixed sentence can collide with a legal error phrase. The unique sentinel proves a message is absent. AC-10 therefore does not prove that `TicketCommitFailedException` is the logged type, and it does not prove that the seam sentence is absent. |
| Expired-row cleanup is observed only through `FindIdempotency` returning null, plus the ticket still being present. | The contract returns null whenever `now >= expiresAt`, including when the row is still stored. The test cannot tell a deleted row from a filtered one. |
| Error tests assert the status and `code`, and that the JSON object has only `code` and `message`. They do not assert the English sentence. AC-01 is the only test that requires `yyyy-MM-ddTHH:mm:ss.fffZ` and a lowercase GUID. | The spec says tests assert `code` and status, not the sentence. The wire shape of timestamps is still normative. |
| The concurrent status test starts two `PATCH` calls together and expects one `200` and one `409`. | The same pair is also what a second request sees after the first has committed. The test does not prove the two updates overlapped inside `TryAdvanceStatus`. |
