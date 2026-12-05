# Support Tickets API

Single-process HTTP API on .NET 10. A customer creates a ticket, an in-process simulator assigns a queue, and an agent moves status one step. A repeated create with the same customer and `Idempotency-Key` does not insert a second ticket. Normative behavior is `SPEC.md`. `decisiones.md` records why.

## Run

From a clean clone, with the .NET 10 SDK:

```powershell
dotnet build TicketApi.slnx
dotnet test tests/TicketApi.Tests/TicketApi.Tests.csproj
dotnet run --project src/TicketApi.Api/TicketApi.Api.csproj --no-launch-profile --urls http://127.0.0.1:5048
```

The tests host the real pipeline in memory. They do not need the running process. Default classifier settings are in `src/TicketApi.Api/appsettings.json`: `Mode` `ReturnQueue`, `Queue` `GENERAL`, `SimulatedLatencyMilliseconds` `0`. With those settings a create is stored as `GENERAL`. `Mode` may be `ReturnQueue`, `Fail`, or `Hang`. `Queue` may be `PAYMENTS`, `SHIPPING`, `ACCOUNT`, or `GENERAL`. A negative latency, or any other mode or queue, fails startup. The same three rules are registered twice, once in the API host and once in the classification installer. Both registrations are kept.

## Examples

The process above must be listening. Headers are the local stand-in, not production authentication.

```powershell
$base = "http://127.0.0.1:5048"
$body = '{"subject":"Card charged twice","description":"The second charge posted today."}'
$customer = @{ "X-Role" = "customer"; "X-Customer-Id" = "cust-100"; "Idempotency-Key" = "retry-1" }
$health = Invoke-WebRequest -Uri "$base/health" -UseBasicParsing
$health.StatusCode
$health.Headers["X-Request-Id"]
$health.Content
$created = Invoke-WebRequest -Method POST -Uri "$base/tickets" -Headers $customer -ContentType "application/json" -Body $body -UseBasicParsing
$created.StatusCode
$created.Headers["Location"]
$created.Content
$replay = Invoke-WebRequest -Method POST -Uri "$base/tickets" -Headers $customer -ContentType "application/json" -Body $body -UseBasicParsing
$replay.StatusCode
$replay.Content
$list = Invoke-WebRequest -Uri "$base/tickets?pageSize=20" -Headers @{ "X-Role" = "customer"; "X-Customer-Id" = "cust-100" } -UseBasicParsing
$list.StatusCode
$list.Content
```

Health does not use auth. On a fresh process the first create returns `201`, `Location: /tickets/{id}`, and queue `GENERAL`. The second create, same key and body, returns `200` and the same id. The list returns that customer's tickets. `X-Request-Id` is present. Its wire format is not part of the contract. The suite, not this manual session, checks that a client-supplied value is ignored.

An agent reads any ticket and is the only caller who can advance status:

```powershell
$base = "http://127.0.0.1:5048"
$created = Invoke-WebRequest -Method POST -Uri "$base/tickets" -Headers @{ "X-Role" = "customer"; "X-Customer-Id" = "cust-100"; "Idempotency-Key" = "retry-2" } -ContentType "application/json" -Body '{"subject":"Card charged twice","description":"The second charge posted today."}' -UseBasicParsing
$created.StatusCode
$created.Headers["Location"]
$id = ([string]$created.Headers["Location"]) -replace '^/tickets/', ''
$get = Invoke-WebRequest -Uri "$base/tickets/$id" -Headers @{ "X-Role" = "agent" } -UseBasicParsing
$get.StatusCode
$get.Content
$patch = Invoke-WebRequest -Method PATCH -Uri "$base/tickets/$id" -Headers @{ "X-Role" = "agent" } -ContentType "application/json" -Body '{"status":"IN_PROGRESS"}' -UseBasicParsing
$patch.StatusCode
$patch.Content
```

## Decisions

Persistence is one in-memory store behind `ITicketStore`. The brief allows memory or a database. Memory keeps the idempotency lock and the conditional status update inside one process, which is what the tests exercise. A database would not change the HTTP contract. Classification runs inside the create request, bounded by the smaller of 1.5 seconds and the time left in a 2 second budget, then the ticket and the idempotency row commit together. A worker was discarded because the queue is final in that response and must not change later.

Also discarded: a wall-clock test of the 2 second bound, removing the duplicate classification check, and making `X-Request-Id` a required GUID.

Assumptions closed in `SPEC.md`: another customer's ticket is `404`, the same code as a missing id; `pageSize` above 100 is `400`; a replay returns the current ticket, not a frozen first response; list order is `createdAt` descending, then id ascending.

## Production authentication

`X-Role` and `X-Customer-Id` are chosen by the caller. That is enough for local tests and unsafe on a network. Production would use a signed token from an identity provider. Role and customer id would come from verified claims. The client would not send a role header. Routes would keep least privilege. Tokens would be short-lived and revocable. That replacement is not implemented.

## Limitations

Restart deletes tickets and idempotency rows, so a retry after restart can create a second ticket. Two processes would not share the store or the locks. There is no per-customer create cap. The source has no quota, counter, or rate gate. The cap I would add is a fixed window per customer id, checked after authentication and before the idempotency flight, in this same process. Over the cap the response would be `429`, and the key would not be consumed and the classifier would not be called. A second process would need a shared counter.

The suite does not show that a hung classifier returns within 2 seconds of wall-clock time. It uses a fake clock. The store-failure test compares that clock with 2 seconds and does not advance it. Distinct keys classify in parallel. There is no bulkhead. A classifier that blocks a thread would not be caught by the fake clock.

## Next

Replace the header stand-in with the signed token above before any network deployment. A durable store is the follow-on if restart must keep tickets. A per-customer create cap is the follow-on if one client must not grow the in-memory store without bound.
