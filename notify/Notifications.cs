using Eisenberg.Contracts;
using Eisenberg.Data;
using MassTransit;
using Microsoft.EntityFrameworkCore;

/// <summary>Turns Kafka facts into notices a signed-in user can follow.</summary>
sealed class LiveEventConsumer(NotifyDb db) : IConsumer<DomainEvent>
{
    public async Task Consume(ConsumeContext<DomainEvent> context)
    {
        var message = context.Message;
        using var activity = TraceScope.Continue("kafka " + message.Type, message.TraceParent);
        TraceScope.CorrelationId = message.CorrelationId;
        TraceScope.TraceParent = message.TraceParent;
        if (await db.ProcessedKafkaEvents.AnyAsync(row => row.Id == message.Id, context.CancellationToken))
            return;

        foreach (var notice in Notices(message))
            db.LiveNotices.Add(notice);
        db.ProcessedKafkaEvents.Add(new ProcessedKafkaEvent { Id = message.Id, ProcessedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(context.CancellationToken);
    }

    private static IEnumerable<LiveNotice> Notices(DomainEvent message)
    {
        var at = DateTimeOffset.UtcNow;
        switch (message.Type)
        {
            case DomainEventTypes.DocumentRead:
                var read = message.Payload<DocumentRead>();
                yield return Notice(message.Id, read.OrganizationId, message.Type, "A document was read.", at);
                break;
            case DomainEventTypes.DocumentRemoved:
                var removed = message.Payload<DocumentRemoved>();
                yield return Notice(message.Id, removed.OrganizationId, message.Type, "A document was removed.", at);
                break;
            case DomainEventTypes.RecordsRebuilt:
                var rebuilt = message.Payload<RecordsRebuiltFact>();
                yield return Notice(message.Id, rebuilt.OrganizationId, message.Type, rebuilt.Status == "done" ? "Records were rebuilt." : "A record rebuild was skipped.", at);
                break;
            case DomainEventTypes.ModelPublished:
                var published = message.Payload<ModelPublished>();
                foreach (var organizationId in published.OrganizationIds.Distinct())
                    yield return Notice(message.Id, organizationId, message.Type, "A form model was published.", at);
                break;
            case DomainEventTypes.FormArchived:
                yield return Notice(message.Id, null, message.Type, "A form was archived.", at);
                break;
            case DomainEventTypes.InterpretationFinished:
                var finished = message.Payload<InterpretationFinishedFact>();
                yield return Notice(message.Id, null, message.Type, finished.StatusText, at);
                break;
        }
    }

    private static LiveNotice Notice(Guid eventId, Guid? organizationId, string kind, string text, DateTimeOffset at) => new()
    {
        EventId = eventId,
        OrganizationId = organizationId,
        Kind = kind,
        Text = text.Length > 500 ? text[..500] : text,
        At = at
    };
}

static class NotificationEndpoints
{
    public static void MapNotifications(this WebApplication app)
    {
        app.MapGet("/notifications", async (long? after, HttpContext http, NotifyDb db) =>
        {
            var user = Auth.Current(http);
            var query = Visible(db, user);
            var since = after ?? 0;
            var rows = await query.Where(notice => notice.Id > since).OrderBy(notice => notice.Id).Take(200).ToListAsync();
            var latest = rows.Count > 0 ? rows[^1].Id : await query.MaxAsync(notice => (long?)notice.Id) ?? 0;
            return Results.Json(new { latest, notices = rows.Select(notice => new { notice.Id, notice.OrganizationId, notice.Kind, notice.Text, notice.At }) });
        });

        app.MapGet("/notifications/stream", async (HttpContext http, NotifyDb db, CancellationToken cancellationToken) =>
        {
            var user = Auth.Current(http);
            http.Response.Headers.ContentType = "text/event-stream";
            http.Response.Headers.CacheControl = "no-cache";
            var query = Visible(db, user);
            var latest = await query.MaxAsync(notice => (long?)notice.Id, cancellationToken) ?? 0;
            await http.Response.WriteAsync($"data: {latest}\n\n", cancellationToken);
            await http.Response.Body.FlushAsync(cancellationToken);
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
                var next = await Visible(db, user).Where(notice => notice.Id > latest).MaxAsync(notice => (long?)notice.Id, cancellationToken);
                if (next is null) continue;
                latest = next.Value;
                await http.Response.WriteAsync($"data: {latest}\n\n", cancellationToken);
                await http.Response.Body.FlushAsync(cancellationToken);
            }
        });
    }

    private static IQueryable<LiveNotice> Visible(NotifyDb db, AppUser user)
    {
        var query = db.LiveNotices.AsNoTracking();
        if (user.Role == "admin") return query;
        var organizationIds = user.Memberships.Select(membership => membership.OrganizationId).ToArray();
        return query.Where(notice => notice.OrganizationId != null && organizationIds.Contains(notice.OrganizationId.Value));
    }
}
