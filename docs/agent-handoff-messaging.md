# Agent handoff: product context and messaging patterns

This note is for another agent picking up the repo cold. It explains what eisenberg is, what exists, and the three messaging patterns the product now uses: a **transactional outbox**, a **saga**, and **MassTransit**. All three are built (decisions 23 to 26 in `docs/decisions.md`). Sections 4.1 to 4.3 keep the product reasoning, and each one opens with what was built.

Read first: [`README.md`](../README.md), [`docs/decisions.md`](decisions.md), [`docs/form-model-specification.md`](form-model-specification.md). Product intent lives in [`docs/product-plan.md`](product-plan.md).

---

## 1. What this project is

**eisenberg** helps an organization keep documents on one side and fill an unknown public web form on the other. The product does not own the form site. Values typed into that site stay there. This app remembers that a form was filled and a short summary of which record was used — not the field values themselves.

Three roles:

| Role | Job |
|---|---|
| **Admin** | Forms, organizations, users, interpretation runs, publishing models, reports |
| **User** | Import documents, correct records, report settings mismatches, use the extension |
| **Extension** | On the user's machine: write one chosen record into the already-open browser tab |

There is no chat UI on the website. Filling is not a chat message. The only chat-shaped API endpoint exists for the extension (screenshot / control help).

### Core domain ideas

- A **model** is the shape of a form (properties, choice lists, conditions). No values.
- An **interpretation** is a background worker pass that opens the form in a remote Playwright browser, explores controls with Haiku, then asks Sonnet to draft the model.
- A **record** is one instance of one type in a published model, built from organization document readings.
- **Publishing** attaches a model to one or more organizations. Users only see published models.
- A **form-change report** means the open page no longer matches the stored model. The admin starts a new interpretation from it. The old published model stays in use until a new one is published.
- A **settings report** is separate: organization settings text vs what a form asks for.

### Remote

- GitHub: `https://github.com/kacperwojnar/eisenberg.git`
- Default branch: `main`

---

## 2. Repository layout (what was built)

Monorepo. One solution: `eisenberg.slnx`.

| Path | Role |
|---|---|
| `web/` | Next.js + React. Admin and user panels. Proxies browser calls to the API. |
| `api/` | ASP.NET Core (.NET 11). Only public HTTP door. Auth (Entra or `X-Dev-User`). Publishes to RabbitMQ after some writes. |
| `worker/` | ASP.NET / background consumer (.NET 11). No public site. Interpretation pass (`AgentPass`), document reading, record build. |
| `data/` | EF Core + Postgres entities shared by api and worker. Not deployed alone. |
| `extension/` | Chrome/Edge Manifest V3. Fill via CDP. Form-change reports. Uses token copied from the website. |
| `infra/` | Docker Compose (local + prod), Kubernetes sample. |
| `tests/` | Automated tests. |
| `tools/` | Offline helpers. `tools/py` (places / score / export), `tools/Eisenberg.Pack` (same `LocalRecords` as worker), `tools/rehearse` for fill checks. |
| `docs/` | Plans, decisions, form-model spec, this handoff. |

### Architecture in one picture

- **People** talk to `web` and (users) the `extension`.
- **web** and **extension** call **api** only. They never hold Foundry, Blob, Qdrant, RabbitMQ, or Playwright keys.
- **api** and **worker** share one Postgres schema via `data`.
- **worker** alone talks to Content Understanding, Qdrant, Foundry models, and the Playwright workspace.
- **RabbitMQ** is driven through **MassTransit 8.5** (Apache 2.0; v9 needs a paid license) from both `api` and `worker`. The broker needs the delayed-message exchange plugin (`infra/rabbitmq/Dockerfile`).
- Contracts: `data/Messaging/Contracts.cs`. Bus setup shared by both services: `data/Messaging/EisenbergBus.cs`. Worker endpoints and retry policy: `worker/WorkerMessaging.cs`.
- **Outbox**: MassTransit's EF Core outbox on `EisenbergDb` (`OutboxMessage`, `OutboxState`, `InboxState`). The API publishes only through it. Worker consumers that write data run inside it, except `file-uploaded` and `form-interpretation-requested`, which save as they go.

| Queue | Meaning |
|---|---|
| `file-uploaded` | Read and index the file, then publish one rebuild request per published form of the organization. A failed Content Understanding read is scheduled again (1 h, 3 attempts). |
| `file-deleted` | Remove the file's fragments from Qdrant, then publish the rebuild requests. |
| `form-interpretation-requested` | Claim the run, then run it in the background (`InterpretationRunner`). Long runs never hold a delivery. |
| `organization-records-rebuild-requested` | Rebuild one org's records for one published model. The only writer of generated records, one message at a time. Idempotent by request id; delayed redelivery 1/2/4/8 min. |
| `form-reinterpretation` | The saga (4.2). |
| `propose-migration`, `apply-reinterpretation`, `unfreeze-form-fill` | Saga steps that change data. |
| `records-change-feed`, `records-audit` | Fan-out listeners of `OrganizationRecordsRebuilt`. |
| `sign-in-deadline-scheduler`, `live-view-closer`, `sign-in-deadline-notifier` | Scheduled sign-in deadline and its two listeners. |
| `admin-notice`, `records-rebuild-fault` | Admin notices; rebuilds that failed after every retry. |

Deploy note: messages left on the old raw-client queues (plain GUID bodies) are not MassTransit envelopes and land in `_skipped`/`_error`. Queued interpretation runs are re-published by the worker on start; drain or re-upload anything else before switching. The `OutboxMessages` table from the first, hand-written outbox is no longer used.

### What “done” means for the current product path

Already implemented end-to-end (see recent commits on `main`):

- Admin: orgs, users, forms, interpretation (live view for sign-in), draft edit, choice lists, publish, queue/overview, form-change and settings reports, reading status.
- User: documents, readings, records (with value sources and field errors), filled-form notes, settings text + mismatch report.
- Extension: compare page to model, fill plan, CDP fill, form-change report, filled-form note.
- Offline path when Foundry/CU are off: plain-text readings, `LocalRecords`, Python scoring/export tools.
- Deploy shape: `/backend` proxy, `WEB_ORIGIN`, `infra/docker-compose.prod.yml`, k8s sample. Dev login local; prod expects Entra and external services from env.

Decisions that lock current behavior: [`docs/decisions.md`](decisions.md). Do not invent a second product story; change a decision explicitly if behavior must change.

---

## 3. Where each pattern is used, and where it is not

- **Outbox** everywhere a message follows a database change. There is no publish after `SaveChanges` any more.
- **Saga** only for the form-change process (4.2). Upload → read stays a single consumer; do not wrap it in a saga.
- **MassTransit** for all messaging. Scheduling uses the RabbitMQ delayed-message plugin. It cannot cancel, so every scheduled message is checked against current state when it arrives (saga schedules use token ids; the sign-in deadline compares `WaitingForSignInSince`).

## 4. The features that made the three patterns necessary

Build in this order if product asks for reliability and multi-step publish/reinterpret flows:

1. **Publish → rebuild org records** (needs **outbox**)
2. **Form-change → reinterpret → migrate → publish** (needs **saga**)
3. **Delayed and fan-out events** (needs **MassTransit**, or an equivalent with schedules + typed contracts)

The sections below are the product proposals, tied to real eisenberg behavior.

---

### 4.1 Transactional outbox — reliable publish after model publication

**Status: built**, now on MassTransit's EF outbox (decision 23). What exists:

- `api/Forms.cs` publish endpoint: publication rows plus one `OrganizationRecordsRebuildRequested` per organization, published through the outbox before the single `SaveChanges`.
- `worker/Instances/RecordsRebuildConsumer.cs`: skips a request already `done`/`skipped` in `RecordRebuilds`; skips a stale request; otherwise replaces the org's generated records for that model, writes the `RecordRebuild` row and publishes `OrganizationRecordsRebuilt`, all in one outbox transaction. `RecordsRebuildFaultConsumer` records the final failure and notifies the admin.

#### Product problem

Publishing a model to organizations is not only a DB write of “this form’s published model is X.” It must also:

- Rebuild (or invalidate and rebuild) **records for each organization** that receives the publication, because records are instances of the published model.
- Signal that the **previous** published model no longer applies for fill / extension use in those orgs.

Today that rebuild/signal path, if implemented as “publish message after `SaveChanges`,” has a classic failure: Postgres commits, RabbitMQ publish fails or the process dies, admin UI shows **published**, organizations keep working off stale records or an inconsistent model pointer. After restart there is no durable list of “which org rebuild messages still need to go out.”

#### Feature to build

**Atomic publication with per-organization rebuild work.**

When admin publishes model version `V` of form `F` to organizations `O1…On`:

1. In one DB transaction:
   - Update form published model / publication rows.
   - Insert outbox rows, one per org (or one publish event + one rebuild-per-org), with payload enough to rebuild records for that org against `V`.
2. A separate dispatcher (same process or worker) reads undelivered outbox rows and publishes to the bus.
3. Consumer rebuilds records for that org, marks outbox row done (or uses inbox/idempotency on the consumer side).

#### Why outbox (not “just retry publish”)

- The durable source of truth for “what still must be announced” is the same database that accepted the publication.
- After crash, the dispatcher continues from undelivered outbox rows; admin “published” and messaging backlog stay aligned.
- Without outbox, you either lose messages or invent an ad-hoc “publication_jobs” table that is an outbox under another name.

#### Scope notes for the implementing agent

- Keep the existing two queues for upload and interpretation unless this feature introduces explicit new message types (e.g. `organization-records-rebuild-requested`).
- Idempotency: rebuilding the same org for the same published model id twice must be safe.
- Do not put Foundry or Playwright in the outbox path; only DB + queue.

---

### 4.2 Saga — reinterpret after form change, with migration and compensation

**Status: built** (decisions 12, 24, 25).

- State machine: `data/Messaging/ReinterpretationStateMachine.cs`, state in `Reinterpretations` (EF repository, pessimistic locking). States: `Interpreting` → `AwaitingReview` → `Migrating` → `AwaitingMigrationReview` → `Publishing` → `Completed`, or `Rejected` / `Failed` / `TimedOut`. "FillFrozen" is not a separate state: the API freezes the form, queues the run and publishes `ReinterpretationStarted` in one save.
- Timeouts: interpretation 3 h, each review 3 days (`REINTERPRETATION_RUN_HOURS`, `REINTERPRETATION_REVIEW_HOURS`). Compensation is always: unfreeze, keep the published model, leave the report open.
- Migration: `data/RecordMigrations.cs` (pure, tested), proposals in `RecordMigrations` (before/after/problems per org). `ApplyReinterpretationConsumer` applies accepted migrations, requests rebuilds for skipped orgs, and publishes the model in one transaction, so a half-migrated state cannot be committed.
- Freeze: `FormDefinition.FillFrozenByProcessId/Mode`. Mode `block` (default) makes `/form-instances/{id}/fill-plan` return 423; `warn` returns the plan with a warning. Direct publish and plain runs are refused while frozen.
- Admin API: `api/Reinterpretations.cs`. UI: `web/app/admin/forms/[id]/process.tsx`, overview sections on `web/app/admin/page.tsx`.

#### Product problem

Today, after a **form-change report**, the admin clicks roughly “start a new run.” That creates **one** interpretation. The published model stays live until a new publish. That is correct for a single fire-and-forget run, but it is not a coordinated product process.

A useful end-to-end process looks like:

1. **Freeze fill** for that form (extension / API refuse new fills for this form, or warn hard).
2. **Run a new interpretation** (existing `form-interpretation-requested` path).
3. **Review gate**: admin accepts the draft (or rejects → abort).
4. **Propose migration** of existing organization records from old published model → new draft model (mapping properties, dropping invalid values, listing mismatches).
5. **Publish** only after migration is accepted (or after an explicit “publish without migrating org X”).
6. **Unfreeze fill** and mark the form-change report handled.

Each step can fail differently:

| Failure | Required compensation |
|---|---|
| Interpretation fails or times out | Unfreeze fill; keep old published model; leave report open or mark run failed |
| Admin rejects draft | Unfreeze; no publish; no migration |
| Migration fails halfway across orgs | Either resume remaining orgs or roll back migrated orgs to previous record snapshots |
| Publish fails after partial migration | Must not leave some orgs on new model and others on old without a recorded process state |

#### Feature to build

**FormReinterpretationSaga** (name illustrative): a durable process instance keyed by form id + form-change report id (or run id), with explicit states such as:

`FillFrozen` → `Interpreting` → `AwaitingReview` → `Migrating` → `Publishing` → `Completed`  
(and `Compensating` / `Failed` / `TimedOut`).

Timeouts matter: e.g. interpretation already has budgets; the saga should also timeout “awaiting admin review” and “awaiting sign-in during interpretation” so fill does not stay frozen forever.

#### Why a saga (not a longer worker method)

- Steps are **long-running**, wait on humans (review, sign-in live view), and span **multiple messages** and DB writes.
- Compensation is not “rollback one SQL transaction”; it is business undo (unfreeze, restore record snapshots, clear partial publications).
- Process state must survive worker and API restarts; “where were we?” cannot live only in memory.

#### Scope notes

- Reuse existing interpretation worker; the saga **orchestrates**, it does not replace `AgentPass`.
- Migration is a new subdomain: store before/after or a migration job per org; make steps idempotent.
- Form-change report `HandledAt` should move to saga completion (or explicit abort), consistent with decision 12 in `docs/decisions.md`.
- Outbox (4.1) pairs well with the Publishing state of this saga.

---

### 4.3 MassTransit — delayed events and multiple consumers of one fact

**Status: built** (decisions 23, 26). The three examples below are implemented as described: the sign-in deadline is a scheduled `SignInDeadlinePassed` with two listeners; a rebuild publishes `OrganizationRecordsRebuilt` to the change feed (`/records-changes`, polled by the records page and the extension) and the audit log; a failed read is rescheduled through `FileUploaded.Attempt`. Admin notices (`AdminNotice` → `AdminNotices`) appear on the overview page.

#### Product problem

As soon as the product needs **scheduled** messages and **more than one handler** of the same business fact, the hand-rolled `QueuePublisher` grows into a second messaging framework: typed contracts, retry policies, delayed redelivery, consumer isolation, poison messages.

Concrete eisenberg examples that force that shape:

1. **Sign-in idle (15 minutes)**  
   Today the interpretation run ends when nobody signs in. Product-wise the same deadline should also:
   - close / invalidate Live View for the admin UI,
   - notify admin (in-app or queue-driven side effect),  
   without the interpretation worker being the only place that “knows” time is up. A **delayed message** scheduled when the run enters “waiting for sign-in,” cancelled if the admin returns control, fits cleanly.

2. **After org records rebuild**  
   One fact, several listeners:
   - web / SignalR-style refresh of the records page,
   - extension signal “this published model or its instances changed — refresh fill plan,”
   - optional admin audit.  
   That is publish-subscribe, not one queue with one consumer.

3. **Failed PDF / CU read — retry in one hour**  
   Not immediate requeue hammering. Needs **delayed redelivery** or a scheduled “retry read” message, with a cap, without blocking the worker thread.

#### Feature to build

Introduce a bus with:

- Typed message contracts in a shared project (or `data`/contracts assembly).
- Consumers split by responsibility (rebuild, notify web, notify extension channel, schedule retry).
- Message scheduler (RabbitMQ delayed message plugin, Quartz, or MassTransit’s scheduler abstraction) for sign-in timeout and read retry.
- Prefer **MassTransit** when adding the above together, because the alternative is reimplementing the same pieces on the raw client.

#### Why MassTransit specifically (in this repo)

- .NET api + worker already; MassTransit is the usual fit for RabbitMQ + outbox + saga state machines in one stack.
- Outbox (4.1) and saga (4.2) integrate with MassTransit’s transactional outbox and saga repositories against the same Postgres EF context — one consistent story instead of three custom tables with different pollers.
- Do **not** introduce MassTransit only to wrap the existing two fire-and-forget publishes; introduce it when delayed + fan-out (or when building 4.1/4.2 on MT).

#### Scope notes

- Keep secrets and Foundry calls out of consumers that only notify UI.
- Extension notification may be polling or a short-lived channel; the bus event is the source of truth that “rebuild finished,” not the transport to the browser.
- Preserve English UI copy and existing auth rules (`docs/decisions.md`).

---

## 5. Build order (done)

Steps 1 to 3 are built in the order the earlier version of this note recommended: outbox, saga, MassTransit. MassTransit came in before the saga, so all three share one stack. The admin view of the audit log and rebuild history is built (`/admin/activity`, decision 27 onward). Records under old model versions are kept but hidden from users and refused for edits and fills (decision 29); deleting them is still open. The extension and the records page still poll the change feed; a push channel is still open.

## 6. What not to do in a drive-by change

- Do not publish to RabbitMQ outside the outbox; publish through a scoped `IPublishEndpoint` before `SaveChanges`.
- Do not add a saga for “upload file → read file”; that remains a single consumer.
- Do not store filled field values in eisenberg (decision 13).
- Do not put service keys in `web` or `extension`.
- Do not treat `tools/py` as a runtime service.
- Prefer updating [`docs/decisions.md`](decisions.md) when behavior changes; keep this handoff in sync if the messaging story changes.

---

## 7. Quick pointers into the code

| Concern | Where to look |
|---|---|
| Queue publish | `api` — scoped `IPublishEndpoint` (EF outbox) in the upload, interpretation, publish and reinterpretation endpoints |
| Consumers and saga | `worker/WorkerMessaging.cs` registers all of them; saga in `data/Messaging` |
| Interpretation loop | `worker` — `AgentPass` (not a Foundry-hosted agent) |
| Local records without Foundry | `LocalRecords` + `tools/Eisenberg.Pack` |
| Form-change vs settings reports | API + admin/user pages; decision 12 |
| Publish to organizations | Form publish endpoints / UI on admin form page |
| Deploy / CORS / proxy | README architecture; `infra/`; decision 21 |

---

## 8. One-sentence summary for the next agent

eisenberg is a finished path from published form models and org documents to browser extension fill, with all messaging on MassTransit 8.5 over RabbitMQ through a Postgres transactional outbox, a reinterpretation saga that freezes, interprets, reviews, migrates and publishes after a form change, and scheduled and fan-out events for deadlines, retries and rebuild listeners.
