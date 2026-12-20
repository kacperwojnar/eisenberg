# Decisions that can change

These are the choices made where the product plan left a question open. Each one is the current behavior of the code. Any of them can be replaced later without treating the rest of the plan as wrong.

1. Foundry region is West Europe. The application does not create the resource. The endpoint URL is whatever the subscription owner sets.

2. After testing, the three containers stay the unit of deployment. Which cluster hosts them is still an operational choice, not a code choice.

3. Retrieval stays on Qdrant. Azure AI Search is not a second index.

4. A user lists and deletes only the files that user uploaded. A user cannot see or delete another user's file, even in a shared organization. Records are built from every reading in the organization, and every member of that organization can see those records.

5. The user's settings page shows the settings text of each organization the user belongs to. The user does not edit it. The admin replaces that text on the Organizations page. The mismatches page lists reports and can replace the same text. When something does not match, the user reports that to the admin.

6. The embeddings deployment name is `text-embedding-3-large` when `FOUNDRY_EMBEDDING_DEPLOYMENT` is empty. Embeddings still run only when the Foundry endpoint, the Foundry key, and Qdrant are set.

7. Content Understanding is on or off by the most specific switch that has a value: the import, otherwise the user, otherwise the global switch.

8. The interpretation pass is the worker loop in `AgentPass`, not a Foundry-hosted agent. The model that clicks and looks at screenshots is `claude-haiku-5-5` when `FOUNDRY_AGENT_DEPLOYMENT` is empty. The model that builds the form model is `claude-sonnet-5-5` when `FOUNDRY_MODEL_DEPLOYMENT` is empty. The pass still does not start when the Foundry endpoint, the Foundry key, or the Playwright workspace is missing.

9. One interpretation run stops at 400 actions, 60 minutes, or 60 options tried on one control. Those are the values of `INTERPRETATION_MAX_ACTIONS`, `INTERPRETATION_MAX_MINUTES`, and `INTERPRETATION_MAX_SWEEP_OPTIONS` when the variables are empty.

10. A user is created with one or more organizations. Further organizations are added from that user's row. An admin can remove a membership and can disable an account. A disabled account cannot sign in. The last enabled admin cannot be disabled. This replaces the earlier rule that membership was not removed.

11. The website is two panels. Admin covers organizations, users, forms, reports, and document reading. User covers documents, records, filled forms, and settings. The extension is the fill tool for a saved record.

12. A form-change report is separate from a settings report. It names the published form whose open page no longer matches the model. The extension creates it. The admin starts a reinterpretation from that report (decision 24). The report is marked handled only when that process publishes the new model. If the process is rejected, fails, or times out, the report stays open so the admin can start again. Starting a plain run from the form page does not touch reports. A settings report stays about the organization settings text. The user sends that from the settings page.

13. A filled-form record stores the form address and the record label, plus the summary. It does not store the values that were entered. Those stay on the website that was filled.

14. A file stores a status sentence: not connected, reading off, read but not indexed, read and indexed, or the failure text. The user who uploaded the file can open the reading, with the text, the page, the place on the page, and the records that cite the file. The admin sees whether Content Understanding is connected and each file's status sentence. The admin does not upload or delete files.

15. A generated record stores, for each value the reading can locate, the document name, the page, and the place. Changing a value drops that value's source. A rejected save returns one problem per property, and the record page shows that problem on the property.

16. The extension uses the account from the website. A script on the website copies the sign-in token and the development role into the extension. Calls send that token when it exists, and the development role otherwise. The extension does not keep a separate account.

17. A record added by hand uses a type from the published model. The page shows that type's fields. The save is checked against those fields.

18. Replacing an organization's settings marks that organization's open settings reports as handled. They leave the admin overview. The reports page still lists them, marked as settings replaced.

19. When Content Understanding is not connected and reading is not switched off, a plain-text upload is stored as a reading with one page. PDF and other binary files stay stored, with the sentence that Content Understanding is not connected. This is not a second cloud reader.

20. When Foundry is not connected and a reading exists, records are built locally from the published model: a complete choice is taken when its label or key appears in the reading, and a text, number, or date is taken from a line that starts with the page label or the property name. A record that fails validation is dropped. When Foundry is connected, Claude Haiku builds the records instead. The same fill function the extension uses is checked by `tools/rehearse/fill.mjs`.

21. The website does not call localhost. The browser calls the website, and the website container calls `API_BASE_URL`. `PUBLIC_API_URL` is the API address a browser and the extension use. `WEB_ORIGIN` is allowed by the API in addition to localhost and the extension. Local Compose keeps development login. `infra/docker-compose.prod.yml` and `infra/k8s/eisenberg.yaml` run the three containers with development login off. Entra and the other service addresses still come from the environment. The application does not create those services.

22. `tools/py` holds three offline Python scripts: draw the places in a reading onto the document pages, score records against an expected pack, and export corrected records as a Foundry training line. Scoring without Foundry runs `tools/Eisenberg.Pack`, which calls the same `LocalRecords` code as the worker. The scripts are not a service and they are not on the path from an upload to a filled page.

23. Messaging runs on MassTransit 8.5 (Apache 2.0) over RabbitMQ, in api and worker alike. Version 9 needs a paid license, and 8.5 has everything below. Every publish goes through MassTransit's EF Core transactional outbox on the same Postgres database (`OutboxMessage`, `OutboxState`, `InboxState`): the message is written in the same save as the change that caused it, and a delivery service sends it on. So a crash or a broker outage after a save can no longer lose the message. Consumers that write to the database run inside the outbox too, so their writes and the messages they publish commit together, and the inbox drops a redelivered message. Two consumers stay outside it because they save progress as they go and run for minutes: `file-uploaded` (reading a file again is harmless) and `form-interpretation-requested` (a run is claimed only while it is still queued, then runs in the background, as before). Publishing a model saves the publication together with one `organization-records-rebuild-requested` per organization. The worker rebuilds that organization's generated records for that model and keeps a `RecordRebuilds` row keyed by the request id, so the same request is rebuilt only once. A request for a model the form no longer publishes, or for an organization that no longer receives the form, is skipped. A failing rebuild is retried, then redelivered after 1, 2, 4 and 8 minutes. After that it is recorded as failed and the admin gets a notice. Scheduling uses the RabbitMQ delayed-message exchange plugin, so the broker must have it (`infra/rabbitmq/Dockerfile`). Message types live in `data/Messaging/Contracts.cs`. Renaming one changes its exchange.

24. A form-change report starts a reinterpretation process (`ReinterpretationStateMachine`, stored in `Reinterpretations`). Its steps are: freeze filling, interpret, admin reviews the draft, propose the record migration, admin reviews the migration, publish, unfreeze. The API freezes the form, queues the run, and starts the process in one save. While a form is frozen, the API refuses fill plans for it with 423, and the extension and the records page say that the form is being updated (freeze mode `block`, the default). Freeze mode `warn` is also built: filling still works, with a warning. Direct publishing and plain runs are refused while a process holds the form. If the interpretation fails or takes longer than 3 hours, or if no review happens within 3 days at either review step, the form unfreezes and the published model stays. The admin can also reject the process at any step before publishing. Publishing cannot be rejected, because it is one transaction. These limits come from `REINTERPRETATION_RUN_HOURS` and `REINTERPRETATION_REVIEW_HOURS`.

25. The record migration moves every record of the published model, generated or added by hand, to the draft by type name and property name. A value with no matching property, or one that fails the new property's checks, is dropped and listed. A record whose type is gone, or that still fails after those drops, is dropped and listed. The proposal keeps the records as they were and as they would be, so nothing changes until the process publishes. When accepting the migration, the admin can choose organizations to rebuild from their documents instead. Publishing applies every accepted migration, requests the rebuilds, and publishes the model in one transaction, so organizations cannot end up split between the old and new model. Records under the old model are kept, unused, as before.

26. Delayed events and events with several listeners. A run that starts waiting for sign-in schedules a deadline 15 minutes ahead. When the deadline arrives and nobody has signed in, one listener removes the live view link and another posts an admin notice. The scheduler cannot cancel a message, so a late deadline is ignored when the run has moved on. A rebuild publishes `OrganizationRecordsRebuilt`. One listener adds a row to the records change feed (`/records-changes`), which the records page and the extension poll to refresh, and another writes the audit log. A failed Content Understanding read is tried again after `FILE_READ_RETRY_MINUTES` (60 by default), 3 attempts in all, and the file's status sentence says when. Admin notices appear on the overview page until they are dismissed.

27. Every record build runs through `organization-records-rebuild-requested`. Reading a file and deleting one publish a Kafka fact; the records worker turns that fact into one rebuild request per form published to the organization. Publishing a model still writes the rebuild requests with the publication. A rebuild takes a Postgres advisory lock for that organization and model, so two builds of the same records never run side by side, and two organizations can rebuild at the same time. This replaces the earlier rule that every rebuild ran one at a time on one worker replica.

28. Deleting a file publishes `file-deleted` together with removing the row. The worker removes that file's fragments from Qdrant and rebuilds the organization's records without it. Reading a file again replaces its fragments: the old points of the file are removed before the new ones are written. Point ids are derived from the file id and the fragment number.

29. A user sees, edits, adds and fills only records of the model a form publishes now, for an organization the form is published to. Records of an older model stay in the database, unused (decision 25), and the API refuses to edit or fill them. A user can delete a record. A corrected record is kept when records are rebuilt, so a rebuild can add a generated twin of it; deleting is how the user removes the one they do not want.

30. A user sees only the organizations they belong to, with their settings text. An admin sees every organization. An organization can be renamed; two organizations cannot share a name. Emails are stored in lower case and compared without case.

31. Turning a reading switch on, or back to unset, reads again every file it covers that has no reading yet. The admin can also read one file again from the Reading page; that drops the stored reading first, for example after Content Understanding was connected for a file that was read locally.

32. `ADMIN_EMAILS` lists the admins the API creates when it starts, so a deployment with Entra has someone who can add the other users. The two seeded organizations and the seeded admin and user are created only while development login is on. The API accepts an Entra token whose audience is the client id or `api://{client id}`. The website asks `/me` for the role, signs out through Entra, and starts the sign-in again when the token runs out.

33. The extension takes the account only from the website address set in its options, so another site cannot point it at a different server. It fills the step of a multi-step form that the open page shows: the step whose labels the page shows best. Values of other steps wait for the next press of Fill. It reports a form change when the page matches none of the steps, or when a field of the open step cannot be found even with the screenshot. One open report per form and organization is kept; a repeated fill does not add another. When the screenshot fallback finds a text field, the extension types the value there. Each value is read back after it is entered. The side panel has a box that sends a question to `POST /chat`.

34. Run screenshots, inventories and recorded actions are stored where file bytes are stored: Blob Storage when connected, otherwise the folder the API and the worker share. The API serves them from either place.

35. The admin chooses the freeze mode when starting a reinterpretation from a form-change report: pause filling (`block`) or only warn users (`warn`).

36. `GET /health` on the API and the worker checks the database, and `GET /healthz` on the website answers without calling the API. Neither needs a sign-in. The API and the worker both create missing tables on start, under a Postgres advisory lock.

37. There is no local mode. Development login, the seeded accounts, the local file folder, local reading of plain-text files, the local record matcher, the in-memory message bus, and the offline Python tools are gone. Every hosted service is required, and the API and the worker refuse to start while a setting is empty. This replaces decisions 19, 20 and 22, and the local parts of decisions 14, 21, 34 and 36: artifacts are stored only in Blob Storage, and the API allows only `WEB_ORIGIN` and the extension.

38. The schema is EF Core migrations in `data/Migrations`, applied by whichever of the API and the worker starts first, under EF Core's migration lock. This replaces the start-up script of decision 36.

39. The first deployment is one server: Docker Compose runs Caddy, the website, the API, the worker roles, RabbitMQ with the delayed-message plugin, and Kafka. One host name serves the website and, under `/api`, the API. Postgres stays on Neon, documents on Blob Storage, and the index on Qdrant Cloud. Logs and metrics go to Application Insights.

40. RabbitMQ stays the command bus: uploads, interpretation requests, the reinterpretation saga, delayed retries and rebuild commands. Kafka is the domain event log. Topics are `eisenberg.documents`, `eisenberg.forms`, `eisenberg.records` and `eisenberg.interpretation`. A fact is written to `KafkaOutbox` in the same save as the change that caused it, and a dispatcher produces it to Kafka. Consumers store the event id in `ProcessedKafkaEvents` and ignore a second delivery. `KAFKA_BOOTSTRAP` is required.

41. The worker image runs one role, chosen by `WORKER_ROLE`: `documents`, `interpretation`, `records` or `process`. Empty or `all` still runs every role in one process. Compose starts one container per role, and each container receives only the settings that role uses. A long interpretation no longer shares a process with document reading.

42. While an organization's readings fit in 120 000 characters, Haiku still receives the whole set. Past that budget the records worker searches Qdrant for the fragments closest to the model and builds the records from those fragments. Qdrant is read, not only written.

43. Archiving a form stores `ArchivedAt`, removes its publications and clears the published model. Users no longer see that form, and a new run or a publish is refused. Queued runs are still stopped by `FormArchived`.

44. An upload is refused when the file is empty, larger than 25 MB, or not a PDF, image, text, CSV, DOCX or XLSX file.

45. An interpretation saves its actions after every step. When the interpretation worker starts, a run that already saved actions is queued again and the new browser session repeats those actions. A run with no saved actions is still marked failed.

46. `GET /health` on the API and each worker checks the database and that Kafka accepts a TCP connection.

47. A membership says whether that person may upload, edit records, and fill, in that organization. Seeing records stays open to every member. A new membership starts with all three allowed.

48. `POST /chat` searches Qdrant for fragments of the caller's organizations and sends those fragments to the model. The answer names the files it used. The API reads the index and does not write it. `QDRANT_URL` and `QDRANT_API_KEY` are required on the API for that search.

49. The records page listens to `GET /records-changes/stream`. The website proxy streams that response. Polling `GET /records-changes` stays for the extension and as a fallback.

50. An admin can remove records whose model is no longer published. Until then those records stay in the database, unused.

51. The process worker checks the public address of each published form every 6 hours. A changed page becomes an admin notice. A page that cannot be fetched is left alone.

52. Chat is limited to 20 calls per user in 10 minutes, and the screenshot lookup to 40. Each API response carries `X-Correlation-Id`.

53. Each chat question, screenshot lookup, finished document read and finished record rebuild writes one `UsageEvents` row. The activity page shows the counts for the last 30 days. This counts work. It does not bill it.

54. An upload stores the SHA-256 of the bytes. When the same user uploads the same bytes again to the same organization, the API returns the existing file and does not store a second copy.

55. A generated record that is only missing required values is kept and marked for review. A record with a wrong type, date or choice is still dropped. A record that needs review cannot be filled until the user saves a correction.

56. After a fill, the extension stores the step number for that user and record. The values are not stored. The filled-forms page shows that progress.

57. An admin can compare two models of the same form and download the audit log as CSV.

58. Health fails when more than 500 Kafka outbox rows are still unpublished. A smaller backlog is reported and the process stays healthy.

59. `GET /form-instances?q=` keeps records whose label, type or values contain the text. A user may upload at most 30 files in 10 minutes.

60. An organization can name properties a record must have before it can be filled. The settings text stays the description users read. An admin can try a failed rebuild again; the retry is a new request.

61. An admin can list records of every organization, including ones that need review. A user can search their own files by file name or by text in the reading.

62. The public HTTP door is the `api` gateway. It routes to six services: `identity`, `documents`, `records`, `fill`, `forms` and `activity`. Each service signs in the caller itself. The gateway holds no database and no service keys. The website and the extension still call one API address.
