# Implementation plan

Approved shape: synchronous classification inside the create request. Reasons are in `decisiones.md`. Behavior is in `SPEC.md`. This plan assigns files and checks. It does not change the spec.

Stack: C# / .NET 10 (`net10.0`). One solution. No application NuGet packages.

## 1. Projects

| Project | Path | References |
| --- | --- | --- |
| Domain | `src/TicketApi.Domain` | None |
| Infrastructure | `src/TicketApi.Infrastructure` | Domain |
| API | `src/TicketApi.Api` | Domain, Infrastructure |
| Tests | `tests/TicketApi.Tests` | API |

`Directory.Build.props` sets `net10.0`, nullable enable, and implicit usings. The API uses the web SDK. Tests use the test packages named in `decisiones.md`.

SDK-style projects include `**/*.cs` automatically. After P0, agents add classes by creating files. They do not edit a project file to list those files.

## 2. Contracts

Frozen at the end of P1. Later steps program against these names.

### Types (`src/TicketApi.Domain/Tickets`)

- `TicketQueue`: `Payments`, `Shipping`, `Account`, `General`.
- `TicketStatus`: `Open`, `InProgress`, `Resolved`.
- `CallerRole`: `Customer`, `Agent`.
- `ClassificationOutcome`: `Assigned`, `FallbackTimeout`, `FallbackError`, `FallbackInvalid`, `CallerCancelled`, `Replay`.
- `Ticket`: `Id`, `CustomerId`, `Subject`, `Description`, `CategoryHint`, `Queue`, `Status`, `CreatedAt`, `UpdatedAt`.
- `Caller`: `Role`, `CustomerId` (null for an agent).
- `ClassifierReply`: either a `TicketQueue` or `Unrecognized`.

The API maps enums to the spec's uppercase JSON and accepts only those spellings.

### `ITicketClassifier`

```csharp
Task<ClassifierReply> ClassifyAsync(
    string subject,
    string description,
    string? categoryHint,
    CancellationToken cancellationToken);
```

The method does not take `customerId`. A throw is a failure. `Unrecognized` is the invalid result. The token is linked by `TicketService` to the internal timeout and to the caller. The service records which source fired. The adapter does not choose `fallback_timeout`.

### `ITicketStore`

```csharp
void SweepExpired(DateTimeOffset now);
Ticket? Find(Guid id);
ListPage List(string? customerId, TicketQueue? queue, TicketStatus? status, int page, int pageSize);
IdempotencyHit? FindIdempotency(string customerId, string key, DateTimeOffset now);
void CommitCreate(Ticket ticket, IdempotencyEntry idempotency);
bool TryAdvanceStatus(Guid id, TicketStatus expected, TicketStatus next, DateTimeOffset updatedAt);
```

`List` returns items already ordered by `createdAt` descending and canonical id ascending, plus the filtered total. `FindIdempotency` returns a hit only while `now < expiresAt`. `CommitCreate` writes the ticket and the record together, or throws and leaves neither. `TryAdvanceStatus` returns false without writing when the current status is not `expected`.

`InMemoryTicketStore.FailNextCommit()` is the only test seam. It is not on the interface. The next `CommitCreate` throws and still leaves no row.

Store mutations share one mutual exclusion. That lock is not held while `ClassifyAsync` runs.

### `ITicketService`

```csharp
Task<CreateResult> CreateAsync(CreateCommand command, CancellationToken cancellationToken);
GetResult Get(Guid id, Caller caller);
ListPage List(ListQuery query, Caller caller);
StatusResult ChangeStatus(Guid id, TicketStatus target, Caller caller);
```

`CreateCommand` carries the caller, the idempotency key, `subject`, `description`, the optional body `customerId`, and the optional hint. `CreateResult` carries a kind (`Created`, `Replay`, `IdempotencyConflict`, `Forbidden`, `StoreFailed`), the ticket when one exists, `ClassificationOutcome`, virtual classification latency, and for `StoreFailed` the exception type name plus `StackTrace` only.

`GetResult` is `Visible(Ticket)` or `Hidden`. `StatusResult` is `Updated(Ticket)`, `Hidden`, `Forbidden`, or `Conflict`.

`TicketService` implements `SPEC.md` sections 5, 7, 8, and the metric rules in section 9. One leader calls the classifier per customer and key. Waiters block on that attempt. Commit, shared `500`, and promotion after caller cancellation stay as specified. The service creates the histogram `support_tickets.classification.latency` on meter `SupportTickets`, with the single tag `result`. A replay does not record a sample. The service does not log.

## 3. Steps

P0, P1, and P4b are gates. P2, P3, and P4a may run together. The AC steps may run together after P5.

| Step | Agent | Depends on | Parallel with | Files | AC this step is responsible for | Verify |
| --- | --- | --- | --- | --- | --- | --- |
| P0 | A | — | none | `Directory.Build.props`, `TicketApi.sln`, the four `csproj` files, placeholder `src/TicketApi.Api/Program.cs` | none | `dotnet build TicketApi.sln` |
| P1 | A | P0 | none | `src/TicketApi.Domain/Tickets/*`, `src/TicketApi.Domain/Contracts/*` | none; freezes section 2 | `dotnet build src/TicketApi.Domain` |
| P2 | A | P1 | P3, P4a | `src/TicketApi.Domain/Tickets/TicketService.cs`, `src/TicketApi.Infrastructure/Persistence/InMemoryTicketStore.cs` | implements the rules asserted by AC-01, AC-02, AC-03, AC-06, AC-07, AC-08, AC-09 | `dotnet build src/TicketApi.Infrastructure` |
| P3 | C | P1 | P2, P4a | `src/TicketApi.Infrastructure/Classification/SimulatedTicketClassifier.cs`, `ClassificationOptions.cs` | port behavior used by AC-04 and AC-05. Invalid options fail startup. No separate AC. | `dotnet build src/TicketApi.Infrastructure` |
| P4a | B | P1 | P2, P3 | `src/TicketApi.Api/Tickets/TicketEndpoints.cs`, `TicketHttp.cs`, `Auth/RoleHeaders.cs`, `Errors/ErrorBody.cs` | HTTP side of AC-01 and AC-06 through AC-11. Does not edit `Program.cs`. | `dotnet build src/TicketApi.Api` fails until P4b; review is file ownership |
| P4b | B | P2, P3, P4a | none | `src/TicketApi.Api/Program.cs` only | wires health, endpoints, `TimeProvider.System`, store, classifier, service | `dotnet build TicketApi.sln` |
| P5 | D | P4b | none | `tests/TicketApi.Tests/ApiFactory.cs` | none; test host, fake clock, log capture, meter listener, `FailNextCommit` | `dotnet test tests/TicketApi.Tests --filter FullyQualifiedName~ApiFactory` |
| P6 | D | P5 | P7–P16 | `tests/TicketApi.Tests/Ac01CreateTests.cs` | AC-01 | `dotnet test tests/TicketApi.Tests --filter FullyQualifiedName~Ac01CreateTests` |
| P7 | D | P5 | P6, P8–P16 | `tests/TicketApi.Tests/Ac02IdempotencyTests.cs` | AC-02 | `dotnet test tests/TicketApi.Tests --filter FullyQualifiedName~Ac02IdempotencyTests` |
| P8 | D | P5 | P6, P7, P9–P16 | `tests/TicketApi.Tests/Ac03IdempotencyConflictTests.cs` | AC-03 | `dotnet test tests/TicketApi.Tests --filter FullyQualifiedName~Ac03IdempotencyConflictTests` |
| P9 | D | P5 | P6–P8, P10–P16 | `tests/TicketApi.Tests/Ac04ClassificationTests.cs` | AC-04 | `dotnet test tests/TicketApi.Tests --filter FullyQualifiedName~Ac04ClassificationTests` |
| P10 | D | P5 | P6–P9, P11–P16 | `tests/TicketApi.Tests/Ac05FallbackTests.cs` | AC-05 | `dotnet test tests/TicketApi.Tests --filter FullyQualifiedName~Ac05FallbackTests` |
| P11 | D | P5 | P6–P10, P12–P16 | `tests/TicketApi.Tests/Ac06GetTests.cs` | AC-06 | `dotnet test tests/TicketApi.Tests --filter FullyQualifiedName~Ac06GetTests` |
| P12 | D | P5 | P6–P11, P13–P16 | `tests/TicketApi.Tests/Ac07ListTests.cs` | AC-07 | `dotnet test tests/TicketApi.Tests --filter FullyQualifiedName~Ac07ListTests` |
| P13 | D | P5 | P6–P12, P14–P16 | `tests/TicketApi.Tests/Ac08StatusTests.cs` | AC-08 | `dotnet test tests/TicketApi.Tests --filter FullyQualifiedName~Ac08StatusTests` |
| P14 | D | P5 | P6–P13, P15–P16 | `tests/TicketApi.Tests/Ac09AuthorizationTests.cs` | AC-09 | `dotnet test tests/TicketApi.Tests --filter FullyQualifiedName~Ac09AuthorizationTests` |
| P15 | D | P5 | P6–P14, P16 | `tests/TicketApi.Tests/Ac10ObservabilityTests.cs` | AC-10 | `dotnet test tests/TicketApi.Tests --filter FullyQualifiedName~Ac10ObservabilityTests` |
| P16 | D | P5 | P6–P15 | `tests/TicketApi.Tests/Ac11ValidationTests.cs` | AC-11 | `dotnet test tests/TicketApi.Tests --filter FullyQualifiedName~Ac11ValidationTests` |

P4a's build is expected to fail while `Program.cs` is still the P0 placeholder and the new types are unreferenced. P4b is the first green build of the API. Do not "fix" that by editing another agent's files.

P5's filter matches nothing until the factory file exists. An empty test project builds with `dotnet test`. That is the P5 check. The class name `ApiFactory` does not need a `[Fact]`.

Each AC class contains the scenarios already written in `SPEC.md` section 10 for that id. Tests assert HTTP status and `code`, not English sentences. Time-sensitive tests use the fake clock only.

`Program.cs` after P4b registers, by these exact type names:

- `TimeProvider.System` as `TimeProvider`
- `InMemoryTicketStore` as `ITicketStore`
- `SimulatedTicketClassifier` as `ITicketClassifier`
- `TicketService` as `ITicketService`

Options binding and the startup check for `Classification:Mode`, `Classification:Queue`, and `Classification:SimulatedLatencyMilliseconds` live in `Program.cs` and `ClassificationOptions`.

## 4. Acceptance criteria

| AC | Step | Verification |
| --- | --- | --- |
| AC-01 | P6 | `dotnet test tests/TicketApi.Tests --filter FullyQualifiedName~Ac01CreateTests` |
| AC-02 | P7 | `dotnet test tests/TicketApi.Tests --filter FullyQualifiedName~Ac02IdempotencyTests` |
| AC-03 | P8 | `dotnet test tests/TicketApi.Tests --filter FullyQualifiedName~Ac03IdempotencyConflictTests` |
| AC-04 | P9 | `dotnet test tests/TicketApi.Tests --filter FullyQualifiedName~Ac04ClassificationTests` |
| AC-05 | P10 | `dotnet test tests/TicketApi.Tests --filter FullyQualifiedName~Ac05FallbackTests` |
| AC-06 | P11 | `dotnet test tests/TicketApi.Tests --filter FullyQualifiedName~Ac06GetTests` |
| AC-07 | P12 | `dotnet test tests/TicketApi.Tests --filter FullyQualifiedName~Ac07ListTests` |
| AC-08 | P13 | `dotnet test tests/TicketApi.Tests --filter FullyQualifiedName~Ac08StatusTests` |
| AC-09 | P14 | `dotnet test tests/TicketApi.Tests --filter FullyQualifiedName~Ac09AuthorizationTests` |
| AC-10 | P15 | `dotnet test tests/TicketApi.Tests --filter FullyQualifiedName~Ac10ObservabilityTests` |
| AC-11 | P16 | `dotnet test tests/TicketApi.Tests --filter FullyQualifiedName~Ac11ValidationTests` |

P2 and P4a implement most of those rules. The step in this table is the one that proves the AC. `dotnet build` does not prove an AC.

## 5. Parallelism and risk

Parallel groups and their files:

| Group | Steps | Shared files |
| --- | --- | --- |
| After P1 | P2, P3, P4a | None. P2 is `TicketService` and `Persistence`. P3 is `Classification`. P4a is the API except `Program.cs`. |
| After P5 | P6–P16 | None. One new test class each. `ApiFactory.cs` stays frozen. |

Dependency order: `P0 → P1 → (P2 ∥ P3 ∥ P4a) → P4b → P5 → (P6 ∥ … ∥ P16)`.

No two parallel steps in those groups edit the same file. `TicketApi.Infrastructure.csproj` is created in P0 and then left alone; P2 and P3 only add source files.

Largest risk of the chosen design: `TicketService` holds the per-key gate across `ClassifyAsync` and must tell an internal timeout apart from caller cancellation. A mistake there either stores a ticket for an abandoned request, classifies a waiter after a store failure, or misses the 2 second bound. The build does not catch it. Only AC-02 and AC-05 do, and they need the fake clock's timers to fire.

Not checked by running anything: the solution does not exist yet, so none of the commands above has been executed.
