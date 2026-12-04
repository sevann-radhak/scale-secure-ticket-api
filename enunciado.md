End-to-End Engineering Challenge (practice) — Support Tickets: Scale & Security
Time limit: 90 minutes. You may use AI assistance. Your prompts are part of the evaluation.

BACKGROUND
A customer experience team receives support requests from several client applications.
Requests are sometimes sent twice because of network retries. An external classification service decides which queue handles each ticket. It is slow at times and sometimes fails.

TASK
Build a small HTTP API.

1. Create a ticket: subject, description, customerId, category hint (optional).
2. A repeated request must not create a duplicate ticket.
3. Each ticket is assigned to a queue (PAYMENTS, SHIPPING, ACCOUNT, GENERAL) using the classification service.
4. If classification fails or takes too long, the ticket goes to GENERAL.
5. Get a ticket by id.
6. List tickets with pagination, filtering by queue and status.
7. An agent can change status: OPEN -> IN_PROGRESS -> RESOLVED.
8. Customers must only see their own tickets. Agents can see all tickets.

NON-FUNCTIONAL
- Creating a ticket should respond within 2 seconds even if classification is down.
- The service should behave correctly under concurrent requests.
- Provide enough observability to diagnose production problems.
- Do not log sensitive information.

NOTES
- No real external service exists: simulate it with configurable latency and failures.
- Persistence may be in memory or a local database. Justify your choice.
- Authentication may be simplified. Document what you would do in production.

DELIVERABLES
Source code, automated tests, and a README with design decisions and limitations.