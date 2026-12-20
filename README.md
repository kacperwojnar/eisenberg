# eisenberg

An organization keeps documents. Somewhere else, on a site this product does not own, its people fill in a form. The form is not known in advance. It can be any public page, including one that asks the person to sign in first.

eisenberg learns that form once, reads the organization's documents, and then fills the open page from what the documents say. The values that were typed stay on the other website. This application only remembers that a form was filled, and a short summary of which record was used.

Three people-shaped jobs sit on top of that:

- An **admin** prepares forms, organizations, and users.
- A **user** imports documents, checks the records, and reports when the organization's settings do not match what a form is asking.
- The **extension**, used only by a user, writes one chosen record into the browser tab that is already open.

There is no chat on the website. Filling is not a chat message.

## What a model is

A model is the shape of a form, with no values of its own. Interpreting a form produces it. It is closer to a set of types than to a screenshot.

A **property** is one fact the form asks for. It has a name and a description of that fact. The name is not the sentence printed on the page. The page sentence is stored separately, because the extension has to find the control later. A property also records the kind of value, whether it is required, its limits, the condition under which it is shown, and which other properties must be filled first.

Where the form offers choices, the property points at a **choice list**. Each choice has the value the form stores and the text the page shows. Lists are kept apart from the model so they can be large, and so a list that depends on earlier answers can stay incomplete when the interpretation runs out of budget. An incomplete list is still usable: at fill time the extension matches the record's value against the options the page is showing.

A **record** is one instance of one type in the model. One model has many records. The values in a single record may come from different documents. The user can correct a generated record and can add one by hand, using a type the published model actually has.

Users only see a model after the admin publishes it. A later interpretation creates a new draft. The published model stays in use until the admin publishes another one.

## Learning a form

The admin adds the address and a description. The description says what the form is for, how to reach it after signing in, what must not be clicked, and any test values the site will accept. The interpretation then runs in the background. The admin page shows its progress.

The worker opens the address in a remote browser. The browser is a Playwright workspace. It does not see the admin's own session, and it cannot open an address that is not public. The worker leads the pass: it asks Claude Haiku 5.5 what to click next, runs a fixed script after every action to list the controls and the choices, and keeps a ledger of what has not been checked. The model does not decide that the pass is finished. The pass ends when nothing is left to check, or when it hits a budget of 400 actions, 60 minutes, or 60 options on one control.

Moving to the next step is allowed, even when the site saves the entered values. The final submit is not clicked. Credentials are not stored. When the site requires signing in, the run pauses and the admin gets a live view of that remote browser, signs in there, and hands control back. If nobody signs in within 15 minutes, the session is idle and the run ends. The next run starts from a fresh browser.

After the pass, Claude Sonnet 5.5 builds the model from the recorded structure and the admin's description. Values that were already sitting in the form are not sent to it. The worker then checks its own result: controls that were seen must be properties or marked ignored, complete choice lists must match what the script listed, and the report says where the pass stopped. The draft, the choice lists, a screenshot of each state, and the report are stored for the admin.

The admin can rename properties, change descriptions and types, mark controls as ignored, change the description, and start again. Publishing attaches the model to one or more organizations.

```mermaid
sequenceDiagram
    actor Admin
    participant Web
    participant API
    participant Queue as RabbitMQ
    participant Worker
    participant Browser as Remote browser
    participant Haiku as Haiku
    participant Sonnet as Sonnet

    Admin->>Web: Address and description
    Web->>API: Start an interpretation
    API->>Queue: form-interpretation-requested
    Queue->>Worker: Deliver the run
    Worker->>Browser: Open the address
    loop Until the ledger is empty or the budget ends
        Worker->>Haiku: What is still unchecked
        Haiku-->>Worker: The next action
        Worker->>Browser: Do it, then list the controls
    end
    opt The site asks for a sign-in
        Worker-->>Admin: Live view
        Admin->>Browser: Sign in and return control
    end
    Worker->>Sonnet: Recorded structure and the description
    Sonnet-->>Worker: Draft model
    Worker->>Worker: Check the draft and write the report
    Admin->>Web: Review, edit, publish
    Web->>API: Publish to organizations
```

A site that shows a CAPTCHA, or that blocks automated browsers, stops the run. The report says so. The remote browser has no fixed address, so a site that limits visitors by location can refuse it.

## Reading documents and filling the page

A user imports files for an organization they belong to, and deletes only the files they uploaded. Nobody else in that organization sees those files. Records are different: they are built from every reading in the organization, and every member can see them.

Azure Content Understanding, in standard mode, reads a file. The reading keeps the text, the page, and the place on the page. Those fragments are written to Qdrant with the file and the organization, so they can be replaced later. Claude Haiku 5.5 then receives the published model, its choice lists, and the readings of the whole set of documents, not only the closest search hits. It returns every record it can build and chooses the subclass for each one. A complete choice list must be answered with one of its stored choices. An incomplete list keeps the value as the documents state it.

The user sees those records as fields, not as raw JSON. A value that the reading can locate shows the document, the page, and the place. Saving a correction is checked against the model, and a rejected value is shown on that field.

Filling happens only in the extension, on Chrome or Edge. The user opens the form themselves. The extension does not open it. They pick one record. The extension asks the API for a fill plan: the order of fields, the text on the page, and how to find each control. It then clicks, types, and reads the page through the Chrome DevTools Protocol. If a control cannot be found in the page structure, Haiku looks at a screenshot and the extension clicks the point it returns.

Before that, the extension compares the open page with the structure stored on the model. When the page no longer matches, it files a form-change report. The admin starts a reinterpretation from that report. Filling that form is paused while it runs. The admin reviews the new draft and the proposed move of every organization's records, and then the new model is published and filling resumes. If the process fails, times out, or is rejected, filling resumes with the old model (decision 24).

```mermaid
sequenceDiagram
    actor User
    participant Web
    participant API
    participant Queue as RabbitMQ
    participant Worker
    participant CU as Content Understanding
    participant Qdrant
    participant Haiku as Haiku
    participant Extension
    participant Tab as Open tab

    User->>Web: Import a document
    Web->>API: Store the file
    API->>Queue: file-uploaded
    Queue->>Worker: Deliver the file
    Worker->>CU: Read the file
    CU-->>Worker: Text, page, place
    Worker->>Qdrant: Index the fragments
    Worker->>Haiku: Model, choice lists, every reading
    Haiku-->>Worker: Records
    User->>Web: Correct a record
    User->>Extension: Choose that record
    Extension->>API: Fill plan
    Extension->>Tab: Compare the page, then enter the values
    Extension->>API: Note what was filled
    opt The page no longer matches
        Extension->>API: Report the form
    end
```

A settings report is a separate thing. The user can read each organization's settings text and can report that something does not match, and what information is required. The admin replaces that text. Content Understanding is not part of the text. It has its own switches: one for everyone, one on a user, and one on an import. The most specific switch that has a value wins.

## Architecture

`api` is the only public HTTP door. It routes each call to `identity`, `documents`, `records`, `fill`, `forms`, `activity` or `notify`. Background work is split into four worker roles: `documents`, `interpretation`, `records` and `process`. None of them has a public site. The website is a container, but it is not a service: nothing calls it to do work. The extension is not a container at all. RabbitMQ carries commands. Kafka carries domain events. `notify` reads those events and streams them to the signed-in user.

`data` is the class library the services reference. It is not deployed alone. PostgreSQL is still one database, split into schemas: `identity`, `documents`, `forms`, `records`, `fill`, `activity`, `notify` and `messaging`. Each HTTP service opens only its own schema. A name, a publication, a record or a file that belongs to another service is read over HTTP. Sign-in is checked by `identity`. The gateway gives each call a correlation id and a trace, and both travel with the HTTP calls, the RabbitMQ commands and the Kafka events.

```mermaid
flowchart LR
    subgraph people [People]
        Admin[Admin]
        User[User]
    end
    subgraph edge [On the user's machine]
        Extension[Extension]
        Tab[Open tab]
    end
    subgraph app [The three containers]
        Web[web]
        API[api]
        Worker[worker]
    end
    Queue[(RabbitMQ)]
    DB[(Postgres)]

    Admin --> Web
    User --> Web
    User --> Extension
    Web --> API
    Extension --> API
    Extension --> Tab
    API --> Queue
    Queue --> Worker
    API --> DB
    Worker --> DB
```

The website and the extension never receive the keys for Foundry, Blob, Qdrant, RabbitMQ, or the Playwright workspace. The browser does not call the API at an address compiled into the page. It calls the website, and the website container forwards that call to `API_BASE_URL`. `PUBLIC_API_URL` is the address the extension uses, copied from the website when the user opens it. `WEB_ORIGIN` is the public address of the website, and the API allows only that origin and the extension.

Outside the three containers, the worker is the one that talks to the document and browser services. The API stores bytes, checks Entra tokens, and searches Qdrant when the extension asks a question. Neither service creates those accounts.

```mermaid
flowchart LR
    API[api]
    Worker[worker]
    Blob[Blob]
    Entra[Entra]
    CU[Content Understanding]
    Qdrant[Qdrant]
    Foundry[Foundry]
    Browser[Playwright workspace]

    API --> Blob
    API --> Entra
    Worker --> Blob
    Worker --> CU
    Worker --> Qdrant
    Worker --> Foundry
    Worker --> Browser
```

Messaging is MassTransit 8.5 over RabbitMQ, with a transactional outbox in Postgres (decision 23). Every message is saved together with the change that caused it, and is then sent from the database. The main queues are listed below. Each also has a MassTransit exchange named after its message type.

| Queue | Meaning |
|---|---|
| `file-uploaded` | A file was stored, or a reading switch now allows it. The worker reads it, indexes it, and asks for the organization's records to be rebuilt. A failed read is tried again an hour later. |
| `file-deleted` | A user deleted a file. The worker removes its fragments from Qdrant and asks for the organization's records to be rebuilt without it. |
| `form-interpretation-requested` | The admin started an interpretation. The worker should open the form. |
| `organization-records-rebuild-requested` | A model was published to an organization, or its documents changed. The worker rebuilds that organization's records for the model. Every record build goes through this queue, one at a time. |
| `form-reinterpretation` | The reinterpretation process after a form-change report (decision 24): freeze filling, interpret, review, migrate records, publish, unfreeze. |
| `propose-migration`, `apply-reinterpretation`, `unfreeze-form-fill` | The steps of that process that change data. |
| `records-change-feed`, `records-audit` | Two listeners for a finished rebuild: the change feed the records page and the extension poll, and the audit log. |
| `sign-in-deadline-scheduler`, `live-view-closer`, `sign-in-deadline-notifier` | The 15-minute sign-in deadline, a scheduled message with two listeners. |
| `admin-notice`, `records-rebuild-fault` | Notices for the admin overview, and rebuilds that failed after every retry. |

The broker needs the RabbitMQ delayed-message exchange plugin. `infra/rabbitmq/Dockerfile` builds a broker with the plugin, and `infra/docker-compose.yml` runs it on the server.

## What each part owns

**`web`** is Next.js and React, in English. The admin panel is the overview of work that is waiting, organizations, users, forms, reports, document reading, and the activity of record rebuilds with the audit log. The user panel is documents, records, filled forms, and settings. A form page shows the run, the live view while a sign-in is waiting, the report, the screenshots, the editable draft, the choice lists, and publishing. The website does not upload files for an admin, and it does not edit or delete a filled-form note.

**`api`** is ASP.NET Core on .NET 11. It owns organizations, users, memberships, settings text, file metadata, filled-form notes, settings reports, form-change reports, forms, runs, model versions, choice lists, and publications. Upload stores the bytes, inserts the row, and publishes `file-uploaded`. Starting an interpretation inserts the run and publishes `form-interpretation-requested`. Publishing a model saves the publication together with one rebuild request per organization. Starting a reinterpretation from a form-change report freezes filling for that form and starts the process. The admin's review decisions are events for that process. Every publish goes through the outbox, and the API's delivery service sends it on. The API does not open the form and does not read the document. It also exposes one chat endpoint, and only the extension may call it.

**`worker`** is the other .NET 11 process. For a file it sets the status to processing, decides from the three Content Understanding switches whether to read it, calls Content Understanding, writes Qdrant, and builds records. For an interpretation it drives the remote browser, keeps every state and every action so the pass can be repeated if the browser session dies, asks Sonnet for the model, checks the draft, and stores the report. It also hosts the reinterpretation process and the consumers that propose and apply record migrations, rebuild records, and handle deadlines and notices. It does not serve the website or the extension.

**`extension`** is Manifest V3. The user selects one record of the published model. The extension enters it into the open tab, one step of a multi-step form at a time, and reads each value back. It does not open that page, does not hold service keys, and does not start an interpretation. A small box in the side panel sends a question to `POST /chat`.

**`data`** is the EF Core library behind both services: the tables above, plus the global Content Understanding switch.

## Microsoft Foundry

Microsoft Foundry is where the models run. It is not part of the website, and it is not the program that clicks through a form. The subscription owner creates one Foundry resource and the deployments on it. This application does not create that resource. The region chosen for it is West Europe. The endpoint URL is whatever that resource has. `FOUNDRY_ENDPOINT` and `FOUNDRY_API_KEY` are the only two values that mean "Foundry is connected." Both stay in `api` and `worker`. The browser never sees them.

One resource hosts several deployments. The deployment name picks the model. A name that starts with `claude` is called through Foundry's Anthropic Messages API, `{endpoint}/anthropic/v1/messages`. Any other name is called through the OpenAI chat API, `{endpoint}/openai/v1/chat/completions`. Embeddings are a third shape, `{endpoint}/openai/deployments/{name}/embeddings`. The same key is sent as `api-key` on all three.

```mermaid
flowchart LR
    API[api]
    Worker[worker]
    subgraph foundry [Microsoft Foundry]
        Haiku["claude-haiku-5-5"]
        Sonnet["claude-sonnet-5-5"]
        Embed["text-embedding-3-large"]
    end
    Qdrant[Qdrant]

    API -->|Chat and a point on a screenshot| Haiku
    Worker -->|Next click, and every record| Haiku
    Worker -->|The form model| Sonnet
    Worker -->|One vector per fragment| Embed
    Embed --> Qdrant
```

**Haiku walks the form.** During an interpretation the worker keeps the ledger of what is still unchecked. Each turn it sends that state to the deployment named by `FOUNDRY_AGENT_DEPLOYMENT`. When the variable is empty, the name is `claude-haiku-5-5`. Haiku answers with the next action. The worker performs it in the Playwright workspace and runs the inventory script. Haiku does not hold the browser, and there is no hosted Foundry agent in this path.

**Sonnet builds the model.** When the pass has a recorded structure, the worker calls the deployment named by `FOUNDRY_MODEL_DEPLOYMENT`. When the variable is empty, the name is `claude-sonnet-5-5`. The call contains the page structure and the admin's description. Values that were already filled in on the page are not included. Sonnet returns the types, the properties, and the choice lists. The worker checks that draft before the admin sees it.

**Haiku builds the records.** After documents have been read, the worker calls the deployment named by `FOUNDRY_CHAT_DEPLOYMENT`, again `claude-haiku-5-5` when the variable is empty. The call contains the published model, its choice lists, and the readings of the whole set of documents for that organization while they fit in 120 000 characters. Past that budget the records worker searches Qdrant and sends the closest fragments. Haiku returns every record it can build, including which subclass each one is. This call does not go through the chat endpoint.

**Haiku serves the extension.** The API uses that same chat deployment for two smaller calls. `POST /chat` sends one message and returns the text. Only the extension may call it, and the website has no chat. When a control cannot be found in the page, the extension posts a screenshot. The API asks Haiku for a point, and the extension clicks it.

**Embeddings are also a Foundry deployment.** The worker writes one vector per fragment of a reading. The deployment name is `FOUNDRY_EMBEDDING_DEPLOYMENT`, and it defaults to `text-embedding-3-large`. Vectors are stored in Qdrant. Foundry has no connector for Qdrant, so the worker does the write.

## Stack

| Concern | What it is, and why it is here |
|---|---|
| Screens | React and Next.js. Two roles, admin and user. |
| Login | Microsoft Entra External ID, because the users are customers. `ADMIN_EMAILS` names the first admins of a deployment. |
| Services | .NET 11 and ASP.NET Core, one container each for `api` and `worker`. |
| Website container | The Next.js application. It is not a microservice. |
| Database | PostgreSQL on Neon, through EF Core. Tables live in one schema per bounded context. Migrations are in `data/Migrations`. |
| Queue | RabbitMQ with the delayed-message exchange plugin, through MassTransit 8.5 with the EF Core outbox. It runs on the server next to the services. |
| File bytes | Azure Blob Storage. |
| Reading | Azure Content Understanding, standard mode. Pro mode is not used. |
| Search index | Qdrant. Foundry cannot write it, so the worker does. Embeddings default to `text-embedding-3-large`. |
| Models | Haiku 5.5 walks the form, builds records, and looks at a screenshot when a control cannot be found. Sonnet 5.5 builds the model. Both are Foundry deployments. |
| Remote browser | A Playwright workspace. The worker calls its remote MCP endpoint. The click loop is code in the worker. |
| Logs and metrics | Application Insights, through OpenTelemetry in the API and the worker. |
| Place they run | One server with Docker Compose and Caddy for HTTPS. A Kubernetes description is kept for when one server is not enough. |

Every service in this table is required. The application does not create any of those accounts, and it has no stand-in for any of them. The names of the settings are in [.env.example](.env.example).

## Deploying it

eisenberg runs on one server with Docker: Caddy for HTTPS, the website, the API, the four worker roles, RabbitMQ and Kafka. Everything else is a hosted service. There is no local mode: the API and each worker refuse to start while a required setting is empty, and the error lists what is missing.

### What has to exist first

| Service | Setting |
|---|---|
| A server with Docker and ports 80 and 443 open | `SITE_HOST`, the host name pointing at it |
| Neon Postgres | `DATABASE_URL` |
| Azure Blob Storage | `BLOB_CONNECTION_STRING` |
| Microsoft Foundry with `claude-haiku-5-5`, `claude-sonnet-5-5` and `text-embedding-3-large` | `FOUNDRY_ENDPOINT`, `FOUNDRY_API_KEY` |
| Azure Content Understanding | `CONTENT_UNDERSTANDING_ENDPOINT`, `CONTENT_UNDERSTANDING_API_KEY` |
| Qdrant Cloud | `QDRANT_URL`, `QDRANT_API_KEY` |
| Playwright workspace | `PLAYWRIGHT_MCP_URL`, `PLAYWRIGHT_MCP_API_KEY` |
| Entra External ID | `ENTRA_TENANT_ID`, `ENTRA_API_CLIENT_ID`, `ADMIN_EMAILS` |
| Application Insights | `APPLICATIONINSIGHTS_CONNECTION_STRING` |

RabbitMQ and Kafka are not hosted services. RabbitMQ is built from `infra/rabbitmq/Dockerfile` with the delayed-message plugin, and keeps its queues and scheduled messages on the `rabbitmq-data` volume. Kafka keeps its log on the `kafka-data` volume. Choose `RABBITMQ_USER` and `RABBITMQ_PASSWORD` yourself. Compose sets `KAFKA_BOOTSTRAP` to `kafka:9092`.

### Starting it

1. In Entra External ID, register one application of the single-page type with the redirect URI `https://SITE_HOST/login`, and allow the `openid`, `email` and `profile` scopes. The website signs in with authorization code and PKCE and sends the id token to the API.
2. On the server, clone the repository, copy `.env.example` to `.env`, fill in every value, and run `chmod 600 .env`.
3. From the repository root:

```text
docker compose --env-file .env -f infra/docker-compose.yml up -d --build
```

Caddy gets the certificate for `SITE_HOST` from Let's Encrypt on the first request. The website is `https://SITE_HOST` and the API is `https://SITE_HOST/api`. Only Caddy publishes ports. The API and the worker apply the database migrations in `data/Migrations` when they start, whichever comes first. The API then creates the admins named in `ADMIN_EMAILS`; an admin creates organizations and users on the website. A person whose email is not a user gets "This account is not a user".

To update, pull and run the same command again. `GET /api/health` checks the API, its database and Kafka.

The same workloads are described for Kubernetes in [infra/k8s/eisenberg.yaml](infra/k8s/eisenberg.yaml), for when one server is no longer enough. The records worker may run more than one replica. A rebuild locks one organization and one model, so two organizations can rebuild at the same time.

### The extension

Publish the `extension` folder to the Chrome Web Store and Edge Add-ons. After installing it, a user opens the options page and enters the website address, `https://SITE_HOST`, then opens the website once; the extension takes the account and the API address from it. Then they open a published form in a tab, open the side panel, choose a record, and press Fill. A multi-step form is filled one step at a time: move to the next step and press Fill again.

### Changing the database

Entities live in `data`. After changing one, add a migration and commit it with the change:

```text
dotnet tool restore
dotnet ef migrations add <Name> --project data --startup-project data
```

A test fails when the model and the migrations differ.

### Tests

```text
dotnet test tests/Eisenberg.Tests.csproj
cd tools/rehearse && npm ci && node fill.mjs
```

The first runs the .NET tests. The second runs the extension's own fill function against a small page and checks that each value reads back.

## The longer documents

[docs/product-plan.md](docs/product-plan.md) is the product and the technical plan. [docs/form-model-specification.md](docs/form-model-specification.md) specifies the model, the interpretation, the records, and the extension. [docs/decisions.md](docs/decisions.md) records the choices that were made where the plan left a question open. Any of those choices can change.
