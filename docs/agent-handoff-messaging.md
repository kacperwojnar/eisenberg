# Agent handoff: product context and messaging patterns

This note is for another agent picking up the repo cold. It explains what eisenberg is, what already exists, and three concrete product features that would justify **transactional outbox**, **sagas**, and **MassTransit**. The **outbox** (4.1) is built: publishing a model rebuilds each organization's records through it (decision 23). **Sagas** and **MassTransit** are **not** in the code. Do not add them unless the features in 4.2 and 4.3 are being built.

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
- **RabbitMQ** today carries three queues:

| Queue | When | Meaning | Delivery |
|---|---|---|---|
| `file-uploaded` | After file store (or delete that should rebuild) | Worker reads the file and rebuilds records | Fire-and-forget after `SaveChanges` |
| `form-interpretation-requested` | After admin starts a run | Worker opens the form and runs interpretation | Fire-and-forget after `SaveChanges` |
| `organization-records-rebuild-requested` | After admin publishes a model | Worker rebuilds one org's records for that model | **Outbox**, publisher confirms, idempotent consumer |

Publisher: thin `QueuePublisher` in `api` using the raw RabbitMQ .NET client. The two original queues still publish **after** `SaveChanges`. The rebuild queue goes through the outbox: `OutboxMessages` rows are written in the publish transaction, and `OutboxDispatcher` (a hosted service in `api`) sends them on a confirm-mode channel. There is no MassTransit and no saga state machine.

### What “done” means for the current product path

Already implemented end-to-end (see recent commits on `main`):

- Admin: orgs, users, forms, interpretation (live view for sign-in), draft edit, choice lists, publish, queue/overview, form-change and settings reports, reading status.
- User: documents, readings, records (with value sources and field errors), filled-form notes, settings text + mismatch report.
- Extension: compare page to model, fill plan, CDP fill, form-change report, filled-form note.
- Offline path when Foundry/CU are off: plain-text readings, `LocalRecords`, Python scoring/export tools.
- Deploy shape: `/backend` proxy, `WEB_ORIGIN`, `infra/docker-compose.prod.yml`, k8s sample. Dev login local; prod expects Entra and external services from env.

Decisions that lock current behavior: [`docs/decisions.md`](decisions.md). Do not invent a second product story; change a decision explicitly if behavior must change.

---

## 3. Why MassTransit / saga are not needed yet

For upload and interpretation, the messaging shape is still:

1. API writes a row.
2. API publishes one message to one queue.
3. Worker consumes and does the work.
4. If the message is lost, an operator can retry (re-upload / start a new run). There is no multi-step process spanning several durable messages with compensation.

Adding MassTransit or a saga **without** the features in 4.2 and 4.3 would be ceremony. Publishing is the one flow where a lost message left the admin and the organizations out of step, and that is now covered by the outbox (4.1).

---

## 4. Proposed features that make the three patterns necessary

Build in this order if product asks for reliability and multi-step publish/reinterpret flows:

1. **Publish → rebuild org records** (needs **outbox**)
2. **Form-change → reinterpret → migrate → publish** (needs **saga**)
3. **Delayed and fan-out events** (needs **MassTransit**, or an equivalent with schedules + typed contracts)

The sections below are the product proposals, tied to real eisenberg behavior.

---

### 4.1 Transactional outbox — reliable publish after model publication

**Status: built** (decision 23). What exists:

- `data/Outbox.cs`: `OutboxMessage` (table `OutboxMessages`), `RecordRebuild` (table `RecordRebuilds`, keyed by request id, `Version` concurrency token), `RecordsRebuildRequest` payload, backoff and staleness rules.
- `api/Forms.cs` publish endpoint: publication rows and one outbox row per organization in **one** `SaveChanges`, then wakes the dispatcher. It no longer re-publishes `file-uploaded` to trigger the rebuild.
- `api/OutboxDispatcher.cs`: claims due rows with `FOR UPDATE SKIP LOCKED`, publishes persistent messages on a confirm-mode channel, marks `SentAt` only after the broker confirms, otherwise backs off (2 s doubling, max 5 min) and keeps trying.
- `worker/Instances/RecordsRebuildConsumer.cs`: skips a request already `done`/`skipped`; skips a stale request (form publishes another model, or org no longer receives it); otherwise replaces the org's generated records for that model and writes the `RecordRebuild` row in the same save. A duplicate racing delivery loses on the key or version and is dropped. A failed rebuild writes a new outbox row with the same request id, up to 5 attempts (1, 2, 4, 8 min apart).

Not built yet: an admin view of pending or failed rebuilds, and removing generated records of the previous model version.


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

## 5. Recommended build order

| Step | Feature | Pattern | Depends on |
|---|---|---|---|
| 1 | Publish model → per-org record rebuild with crash-safe dispatch | **Outbox** | Clear publish API + rebuild consumer |
| 2 | Form-change → freeze → interpret → review → migrate → publish → unfreeze | **Saga** | Interpretation as it exists; outbox for publish step |
| 3 | Sign-in deadline fan-out, rebuild fan-out, delayed CU retry | **MassTransit** (schedules + multi-consumer) | Stable contracts; preferably same bus as 1–2 |

Step 1 is done. Next, if funded: **step 2**, whose Publishing state can write through the existing outbox.

---

## 6. What not to do in a drive-by change

- Do not replace the two current queues with MassTransit “because architecture.”
- Do not add a saga for “upload file → read file”; that remains a single consumer.
- Do not store filled field values in eisenberg (decision 13).
- Do not put service keys in `web` or `extension`.
- Do not treat `tools/py` as a runtime service.
- Prefer updating [`docs/decisions.md`](decisions.md) when behavior changes; keep this handoff in sync if the messaging story changes.

---

## 7. Quick pointers into the code

| Concern | Where to look |
|---|---|
| Queue publish | `api` — `QueuePublisher`, upload and interpretation start endpoints; `OutboxDispatcher` for the outbox |
| File / interpretation / rebuild consume | `worker` consumers for `file-uploaded` / `form-interpretation-requested` / `organization-records-rebuild-requested` (`RecordsRebuildConsumer`) |
| Interpretation loop | `worker` — `AgentPass` (not a Foundry-hosted agent) |
| Local records without Foundry | `LocalRecords` + `tools/Eisenberg.Pack` |
| Form-change vs settings reports | API + admin/user pages; decision 12 |
| Publish to organizations | Form publish endpoints / UI on admin form page |
| Deploy / CORS / proxy | README architecture; `infra/`; decision 21 |

---

## 8. One-sentence summary for the next agent

eisenberg is a finished path from published form models and org documents to browser extension fill, with two RabbitMQ fire-and-forget messages and an **outbox** (built) for crash-safe publish→org rebuild; add a **saga** for freeze→reinterpret→migrate→publish after form change, and **MassTransit** when delayed deadlines and multiple consumers of one event appear — in that order, and only when building those features.
