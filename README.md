# AI-Assisted Return Processing

AI-Assisted Return Processing (ReturnFlow) is a public architecture portfolio demo showing how natural-language interpretation can remain separate from trusted verification, deterministic business rules, and database writes.

The current application is an **interactive order-first return simulator**. Each visitor receives an isolated workspace containing eight fictional orders and 17 selectable order/message examples. The runtime interpretation catalog contains 11 normalized Groq responses captured on 2026-11-20 plus one clearly labeled, deterministic test-authored response for the mixed product-and-shipping example. The authored response is reused across six compatible order contexts. Visitor actions never call an AI provider.

## What the demo shows

- A Vue interface for selecting fictional orders, submitting versioned customer messages, retrying an idempotent submission, resetting the isolated workspace, and reviewing historical returns.
- Six visible execution stages: request input, trusted order context, recorded intent, intent verification, deterministic eligibility, and atomic execution.
- A strict trust boundary: model JSON is an untrusted proposal; scoped identifiers, quantities, evidence, capacity, prices, and policy facts are independently verified.
- Atomic SQLite allocation with real transaction-level capacity checks and durable Return Case, Return Item, financial, idempotency, and trace records.
- Fictional purchase-time prices and simulated product/shipping refund calculations. No payment is processed.
- A versioned Business Rules view with the configurable `BR-RET-011` shipping-refund root, configurable `SHIP-REFUND-04` Black Friday child, and mandatory `BR-RET-012` physical shipping-line exclusion.
- A result view with authoritative quantities, simulated refund totals, semantic outcome states, static stage summaries, and complete request/trace JSON under Technical evidence.

`Accepted` is returned only after the authoritative transaction commits. Clarification, rejection, unsupported intent, capacity failure, and technical failure create no Return Case.

## Stack

- Vue 3, TypeScript, Vite, and Tailwind CSS
- ASP.NET Core on .NET 10
- EF Core with SQLite
- Node.js test runner, ESLint, Vue TypeScript checks, xUnit, and real temporary-file SQLite integration tests

## Prerequisites

- .NET SDK 10.0 within the .NET 10 release line
- Node.js 22 and npm 10

No API key, separately installed database server, paid service, or cloud account is required to build, test, or use the simulator.

## Run locally

### 1. Configure and start the API

The API intentionally fails at startup until a session lifetime from 1 through 1440 minutes is configured. Store the value outside the repository with .NET User Secrets:

```powershell
dotnet user-secrets set `
  "RETURNFLOW_SESSION_LIFETIME_MINUTES" `
  "120" `
  --project src/ReturnFlow.Api

dotnet run --project src/ReturnFlow.Api
```

The API listens on `http://localhost:5080` by default, applies the versioned SQLite schema, and creates `./data/returnflow.db` on first start. The database, WAL files, and User Secrets are not tracked by Git.

Check the API:

```powershell
Invoke-RestMethod http://localhost:5080/health
Invoke-RestMethod http://localhost:5080/api/demo/interpretation-status
```

The interpretation-status response reports the recorded and test-authored catalog counts and confirms that live provider access is disabled.

### 2. Start the frontend

In a second terminal:

```powershell
Set-Location web
npm ci
npm run dev
```

Vite prints the frontend URL, normally `http://localhost:5173`. During development it proxies `/api` to `http://localhost:5080`, so start the API first.

The optional browser-visible `VITE_API_BASE_URL` setting can override the same-origin API location. Required variable names are documented in [`.env.example`](.env.example); the file contains no configured secrets.

## Use the simulator

1. Open the **Simulator** view. An isolated eight-order workspace is created automatically.
2. Select an order and one of its supported customer-message examples.
3. Submit the request and review the authoritative Return result and six execution stages.
4. Expand **Technical evidence** to inspect the unchanged API request and completed execution trace JSON.
5. Use **Submit another request** to run another example; the form remains visible after a result.
6. Open **Business Rules** to inspect the versioned registry or change the session-scoped shipping-refund configuration.
7. Use **Retry same submission key** to demonstrate idempotent result reuse, or reset the workspace to restore its fictional seed data.

The result distinguishes physical Return Items from monetary shipping adjustments. A shipping charge can be financially reimbursed by the configured policy, but `BR-RET-012` always prevents it from becoming a physical Return Item.

## API example

Create the same order-first workspace used by the frontend and select order `RF-2041`:

```powershell
$workspace = Invoke-RestMethod `
  -Method Post `
  -Uri http://localhost:5080/api/demo/order-sessions

$selected = $workspace.orders |
  Where-Object { $_.order.displayNumber -eq 'RF-2041' } |
  Select-Object -First 1

$workspace.sessionId
$selected.order
$selected.messageExamples
```

Submit the recorded clear-product example:

```powershell
$message = ($selected.messageExamples |
  Where-Object { $_.label -eq 'Clear product return' }).message

$run = Invoke-RestMethod `
  -Method Post `
  -Uri "http://localhost:5080/api/demo/sessions/$($workspace.sessionId)/ai-runs" `
  -ContentType 'application/json' `
  -Body (@{
    selectedOrderId = $selected.order.id
    submissionKey = [guid]::NewGuid().ToString('N')
    message = $message
  } | ConvertTo-Json)

$run.finalOutcome
$run.commitStatus
$run.createdReturnCaseId
$run.financials
```

Inspect the stored result, authoritative returns, and effective business-policy configuration:

```powershell
Invoke-RestMethod "http://localhost:5080/api/demo/sessions/$($workspace.sessionId)/ai-runs/$($run.runId)"
Invoke-RestMethod "http://localhost:5080/api/demo/sessions/$($workspace.sessionId)/return-cases"
Invoke-RestMethod "http://localhost:5080/api/demo/sessions/$($workspace.sessionId)/policy"
```

Restore the complete order workspace:

```powershell
Invoke-RestMethod `
  -Method Post `
  -Uri "http://localhost:5080/api/demo/sessions/$($workspace.sessionId)/order-workspace-reset"
```

Session IDs and generated order/item IDs are opaque and session-scoped. A visitor cannot read, execute against, or reset another visitor's workspace.

## Checks

From the repository root:

```powershell
dotnet build ReturnFlow.slnx
dotnet test ReturnFlow.slnx --no-build

Set-Location web
npm ci
npm run lint
npm run test
npm run build
```

`npm run build` includes Vue and Node TypeScript checks before the Vite production build. Backend concurrency tests use a real SQLite database file with separate connections rather than an in-memory substitute.

## Repository structure

- `src/ReturnFlow.Api` — ASP.NET Core boundary, health check, order-workspace, policy, execution, reset, and trace endpoints
- `src/ReturnFlow.Application` — contracts, session services, pipeline orchestration, stages, verification, and business-rule evaluation
- `src/ReturnFlow.Domain` — fictional order, return, capacity, and committed financial entities
- `src/ReturnFlow.Infrastructure` — EF Core SQLite persistence/migrations, isolated fixtures, recorded interpreter, rule registry, and transaction implementation
- `tests/ReturnFlow.UnitTests` — deterministic domain, interpreter, verification, policy, and orchestration tests
- `tests/ReturnFlow.IntegrationTests` — HTTP and real-SQLite persistence, rollback, idempotency, isolation, and concurrency tests
- `web` — Vue order simulator, Return result inspector, Business Rules view, and frontend tests
- `docs` — authoritative implementation plan, AI flow, architecture decisions, business rules, QA evidence, UI contracts, and stage reports
- `tools` — local recording-generation support; not part of the visitor runtime

## Scope and safety

All orders, customers, messages, prices, policies, and returns are fictional. Recorded or test-authored model JSON is always treated as untrusted input. Only deterministic verification and the write-serialized SQLite transaction can authorize state changes.

The public runtime contains no live-provider path, secrets, arbitrary model tools, payment execution, warehouse integration, legal eligibility decision, background worker, or deployment automation. Shipping reimbursement is a fictional `DEMO_ASSUMPTION / UNVERIFIED` policy simulation, not legal advice or an actual refund. Hosting selection and deployment remain deferred for explicit owner review.
