using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Eisenberg.Contracts;
using Eisenberg.Data;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace Eisenberg.Worker.Interpretation;

sealed class Interpreter(IServiceProvider services, IConfiguration configuration, IHttpClientFactory httpFactory, ILogger<Interpreter> logger)
{
    public async Task RunAsync(Guid runId, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<EisenbergDb>();
        // Scoped to this run's DbContext: events go to the outbox and commit with the run's status.
        var bus = scope.ServiceProvider.GetRequiredService<IPublishEndpoint>();
        var run = await db.InterpretationRuns.Include(r => r.Form).SingleOrDefaultAsync(r => r.Id == runId, cancellationToken);
        // Claimed by InterpretationConsumer (queued -> running) before this method runs.
        if (run is null || run.Status != RunStatus.Running)
            return;

        var settings = new PassSettings(
            Number("INTERPRETATION_MAX_ACTIONS", 400),
            TimeSpan.FromMinutes(Number("INTERPRETATION_MAX_MINUTES", 60)),
            Number("INTERPRETATION_MAX_SWEEP_OPTIONS", 60));
        var endpoint = configuration["FOUNDRY_ENDPOINT"]!;
        var apiKey = configuration["FOUNDRY_API_KEY"]!;
        var agentDeployment = string.IsNullOrWhiteSpace(configuration["FOUNDRY_AGENT_DEPLOYMENT"]) ? "claude-haiku-5-5" : configuration["FOUNDRY_AGENT_DEPLOYMENT"]!;
        var builderDeployment = string.IsNullOrWhiteSpace(configuration["FOUNDRY_MODEL_DEPLOYMENT"]) ? "claude-sonnet-5-5" : configuration["FOUNDRY_MODEL_DEPLOYMENT"]!;
        var http = httpFactory.CreateClient("interpretation");
        var agent = ChatModels.Create(http, endpoint, apiKey, agentDeployment);
        var builder = ChatModels.Create(http, endpoint, apiKey, builderDeployment);
        var recorder = new RunRecorder(db, bus, run, configuration["BLOB_CONNECTION_STRING"]!);
        var ledger = new Ledger();
        var clock = Stopwatch.StartNew();
        BrowserSession? session = null;
        PassOutcome? outcome = null;
        BuiltModel? built = null;

        async Task<BrowserSession> Reopen(CancellationToken ct)
        {
            try
            {
                if (session is not null) await session.CloseAsync();
            }
            catch (Exception)
            {
            }
            var nextMcp = new McpClient(http, new Uri(configuration["PLAYWRIGHT_MCP_URL"]!), configuration["PLAYWRIGHT_MCP_API_KEY"]!);
            session = await BrowserSession.OpenAsync(nextMcp, ct);
            await ActionReplay.ReplayAsync(session, run.Form.Address, ledger.Actions, ct);
            await recorder.SetStatusAsync(RunStatus.Running, "Restored the browser session.", session.LiveViewUrl, ct);
            return session;
        }

        try
        {
            await recorder.SetStatusAsync(RunStatus.Running, "Opening the remote browser.", null, cancellationToken);
            var mcp = new McpClient(http, new Uri(configuration["PLAYWRIGHT_MCP_URL"]!), configuration["PLAYWRIGHT_MCP_API_KEY"]!);
            session = await BrowserSession.OpenAsync(mcp, cancellationToken);
            var savedActions = await LoadActionsAsync(db, run.Id, configuration["BLOB_CONNECTION_STRING"]!, cancellationToken);
            if (savedActions.Count > 0)
            {
                await recorder.SetStatusAsync(RunStatus.Running, "Repeating the saved actions.", session.LiveViewUrl, cancellationToken);
                await ActionReplay.ReplayAsync(session, run.Form.Address, savedActions, cancellationToken);
            }
            await recorder.SetStatusAsync(RunStatus.Running, "Walking through the form.", session.LiveViewUrl, cancellationToken);

            outcome = await new AgentPass(session, agent, ledger, recorder, settings, run.Form.Address, run.Description, logger, Reopen).RunAsync(false, cancellationToken);
            await recorder.SaveActionsAsync(ledger, cancellationToken);

            await recorder.SetStatusAsync(RunStatus.BuildingModel, "Building the model.", null, cancellationToken);
            built = await new ModelBuilder(builder).BuildAsync(ledger, run.Description, run.Form.Address, cancellationToken);

            await recorder.SetStatusAsync(RunStatus.Checking, "Checking the result.", null, cancellationToken);
            var checks = await PassChecks.RunAsync(session, ledger, built, run.Form.Address, cancellationToken);
            await session.CloseAsync();
            session = null;
            var modelId = Guid.NewGuid();
            var lists = built.ChoiceLists.Select(list => new ChoiceList
            {
                Id = Guid.NewGuid(),
                ModelId = modelId,
                ControlKey = list.ControlKey,
                IsComplete = list.IsComplete,
                DependsOnJson = list.DependsOn.ToJsonString(),
                ChoicesJson = list.Choices.ToJsonString()
            }).ToList();
            var number = (await db.ModelVersions.Where(m => m.FormId == run.FormId).MaxAsync(m => (int?)m.Number, cancellationToken) ?? 0) + 1;
            db.ModelVersions.Add(new FormModelVersion
            {
                Id = modelId,
                FormId = run.FormId,
                RunId = run.Id,
                Number = number,
                Status = ModelStatus.Draft,
                ModelJson = built.WithChoiceListIds(lists.ToDictionary(list => list.ControlKey, list => list.Id)).ToJsonString(),
                CreatedAt = DateTimeOffset.UtcNow
            });
            db.ChoiceLists.AddRange(lists);
            run.ReportJson = Report.Build(ledger, outcome, built, agent, builder, clock.Elapsed, null, checks.Path, checks.Fill).ToJsonString();
            run.FinishedAt = DateTimeOffset.UtcNow;
            if (outcome?.StoppedBecause is "blocked" or "sign-in-timeout")
            {
                run.Status = RunStatus.Failed;
                run.StatusText = $"Stopped ({outcome.StoppedBecause}). Draft model {number} was still saved for review.";
            }
            else
            {
                run.Status = RunStatus.Finished;
                run.StatusText = outcome?.StoppedBecause == "final-step-reached"
                    ? $"Finished. Draft model {number} is ready for review."
                    : $"Finished with gaps ({outcome?.StoppedBecause}). Draft model {number} is ready for review.";
            }
            await bus.Publish(new InterpretationFinished(run.Id, run.FormId, run.Status == RunStatus.Finished, modelId, run.StatusText, run.Form.FillFrozenByProcessId), cancellationToken);
            KafkaOutbox.Enqueue(db, KafkaTopics.Interpretation, run.FormId.ToString(), DomainEventTypes.InterpretationFinished,
                new InterpretationFinishedFact(run.Id, run.FormId, run.Status == RunStatus.Finished, modelId, run.StatusText));
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Interpretation {RunId} failed", runId);
            db.ChangeTracker.Clear();
            var failed = await db.InterpretationRuns.SingleAsync(r => r.Id == runId, CancellationToken.None);
            failed.Status = RunStatus.Failed;
            failed.StatusText = "Failed: " + Json.Trim(ex.Message, 300);
            failed.FinishedAt = DateTimeOffset.UtcNow;
            failed.ReportJson = Report.Build(ledger, outcome, built, agent, builder, clock.Elapsed, ex.Message).ToJsonString();
            var holder = await db.Forms.Where(f => f.Id == failed.FormId).Select(f => f.FillFrozenByProcessId).SingleOrDefaultAsync(CancellationToken.None);
            await bus.Publish(new InterpretationFinished(failed.Id, failed.FormId, false, null, failed.StatusText, holder), CancellationToken.None);
            await db.SaveChangesAsync(CancellationToken.None);
        }
        finally
        {
            if (session is not null)
                await session.CloseAsync();
        }
    }

    private int Number(string name, int fallback) =>
        int.TryParse(configuration[name], out var value) && value > 0 ? value : fallback;

    private static async Task<List<RecordedAction>> LoadActionsAsync(EisenbergDb db, Guid runId, string blob, CancellationToken cancellationToken)
    {
        var artifact = await db.RunArtifacts
            .Where(item => item.RunId == runId && item.Kind == "actions")
            .OrderByDescending(item => item.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
        if (artifact is null) return [];
        await using var stream = await StoredFiles.OpenReadAsync(blob, artifact.StorageLocation, cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var actions = new List<RecordedAction>();
        foreach (var item in document.RootElement.EnumerateArray())
        {
            var arguments = item.TryGetProperty("arguments", out var args) ? JsonNode.Parse(args.GetRawText()) as JsonObject ?? new JsonObject() : new JsonObject();
            actions.Add(new RecordedAction(
                item.TryGetProperty("sequence", out var sequence) ? sequence.GetInt32() : actions.Count + 1,
                item.TryGetProperty("tool", out var tool) ? tool.GetString() ?? "" : "",
                arguments,
                item.TryGetProperty("stateBefore", out var before) ? before.GetInt32() : -1,
                item.TryGetProperty("stateAfter", out var after) ? after.GetInt32() : -1,
                item.TryGetProperty("controlKey", out var key) && key.ValueKind == JsonValueKind.String ? key.GetString() : null,
                item.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null));
        }
        return actions;
    }
}

/// <summary>
/// Keeps the screenshots, inventories and actions of a run. They go where the uploaded files go (Blob
/// when connected, the shared folder otherwise), so the API can serve them in any deployment.
/// </summary>
sealed class RunRecorder(EisenbergDb db, IPublishEndpoint bus, InterpretationRun run, string blobConnection) : IRunRecorder
{
    private int _sequence;

    private Task<string> StoreAsync(string name, byte[] bytes, CancellationToken cancellationToken) =>
        StoredFiles.SaveAsync(blobConnection, $"runs/{run.Id}/{name}", new MemoryStream(bytes), cancellationToken);

    public async Task OnStateAsync(PageState state, McpImage? screenshot, CancellationToken cancellationToken)
    {
        if (screenshot is null || screenshot.Base64.Length == 0) return;
        var sequence = ++_sequence;
        var caption = $"State {state.Index + 1}, step {state.Step + 1}: {state.Headings.LastOrDefault() ?? state.Title}";
        var extension = screenshot.MimeType.Contains("png", StringComparison.OrdinalIgnoreCase) ? "png" : "jpg";
        var image = await StoreAsync($"{sequence:D4}.{extension}", Convert.FromBase64String(screenshot.Base64), cancellationToken);
        var inventory = await StoreAsync($"{sequence:D4}.json", System.Text.Encoding.UTF8.GetBytes(state.Raw.ToJsonString()), cancellationToken);
        db.RunArtifacts.Add(Artifact(sequence, "screenshot", caption, image, screenshot.MimeType.Length > 0 ? screenshot.MimeType : "image/jpeg"));
        db.RunArtifacts.Add(Artifact(sequence, "inventory", caption, inventory, "application/json"));
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SaveActionsAsync(Ledger ledger, CancellationToken cancellationToken)
    {
        var actions = new JsonArray(ledger.Actions.Select(action => (JsonNode?)new JsonObject
        {
            ["sequence"] = action.Sequence,
            ["tool"] = action.Tool,
            ["arguments"] = action.Arguments.DeepClone(),
            ["controlKey"] = action.ControlKey,
            ["value"] = action.Value,
            ["stateBefore"] = action.StateBefore,
            ["stateAfter"] = action.StateAfter
        }).ToArray());
        var path = await StoreAsync("actions.json", System.Text.Encoding.UTF8.GetBytes(actions.ToJsonString()), cancellationToken);
        var existing = await db.RunArtifacts.SingleOrDefaultAsync(artifact => artifact.RunId == run.Id && artifact.Kind == "actions", cancellationToken);
        if (existing is null)
            db.RunArtifacts.Add(Artifact(++_sequence, "actions", "Recorded actions", path, "application/json"));
        else
            existing.StorageLocation = path;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SetStatusAsync(string status, string text, string? liveViewUrl, CancellationToken cancellationToken)
    {
        run.Status = status;
        run.StatusText = text;
        if (liveViewUrl is not null) run.LiveViewUrl = liveViewUrl;
        if (status == RunStatus.WaitingForSignIn)
        {
            var since = DateTimeOffset.UtcNow;
            run.SignInConfirmed = false;
            run.WaitingForSignInSince = since;
            // The deadline is a scheduled message, so it fires even if this worker is gone by then.
            await bus.Publish(new InterpretationWaitingForSignIn(run.Id, run.FormId, since, since + SignInWindow), cancellationToken);
        }
        else if (run.WaitingForSignInSince is not null)
        {
            run.WaitingForSignInSince = null;
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>How long a remote browser session stays usable without anyone in it.</summary>
    public static readonly TimeSpan SignInWindow = TimeSpan.FromMinutes(15);

    public async Task<bool> WaitForSignInAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
            await db.Entry(run).ReloadAsync(cancellationToken);
            if (run.SignInConfirmed) return true;
        }
        return false;
    }

    public async Task CountsAsync(int actions, int states, CancellationToken cancellationToken)
    {
        run.ActionCount = actions;
        run.StateCount = states;
        await db.SaveChangesAsync(cancellationToken);
    }

    private RunArtifact Artifact(int sequence, string kind, string caption, string path, string contentType) => new()
    {
        Id = Guid.NewGuid(),
        RunId = run.Id,
        Sequence = sequence,
        Kind = kind,
        Caption = caption,
        StorageLocation = path,
        ContentType = contentType,
        CreatedAt = DateTimeOffset.UtcNow
    };
}
