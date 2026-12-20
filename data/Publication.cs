using Microsoft.EntityFrameworkCore;

namespace Eisenberg.Data;

/// <summary>One form's current model, as published to one organization, and whether filling it is frozen.</summary>
public sealed record PublishedTo(Guid OrganizationId, Guid FormId, Guid ModelId, string Address, Guid? FrozenByProcessId, string? FrozenMode)
{
    public bool Frozen => FrozenByProcessId is not null;
}

public static class Publication
{
    /// <summary>Marks the model published and attaches it to exactly these organizations. Does not save.</summary>
    public static void Apply(FormsDb db, FormDefinition form, FormModelVersion model, IReadOnlyCollection<Guid> organizationIds, DateTimeOffset now) =>
        Apply(db.FormPublications, form, model, organizationIds, now);

    public static void Apply(EisenbergDb db, FormDefinition form, FormModelVersion model, IReadOnlyCollection<Guid> organizationIds, DateTimeOffset now) =>
        Apply(db.FormPublications, form, model, organizationIds, now);

    private static void Apply(DbSet<FormPublication> publications, FormDefinition form, FormModelVersion model, IReadOnlyCollection<Guid> organizationIds, DateTimeOffset now)
    {
        model.Status = ModelStatus.Published;
        model.PublishedAt ??= now;
        form.PublishedModelId = model.Id;
        publications.RemoveRange(form.Publications);
        foreach (var organizationId in organizationIds.Distinct())
            publications.Add(new FormPublication { FormId = form.Id, OrganizationId = organizationId });
    }

    /// <summary>The fill freeze a user sees, or null when the form can be filled normally.</summary>
    public static async Task<FormDefinition?> FrozenAsync(EisenbergDb db, Guid formId, CancellationToken cancellationToken = default) =>
        await db.Forms.AsNoTracking().SingleOrDefaultAsync(f => f.Id == formId && f.FillFrozenByProcessId != null, cancellationToken);

    public static Task<List<PublishedTo>> CurrentAsync(FormsDb db, IReadOnlyCollection<Guid> organizationIds, CancellationToken cancellationToken = default) =>
        CurrentAsync(db.FormPublications, db.Forms, organizationIds, cancellationToken);

    /// <summary>
    /// What users of these organizations work with: for every form published to one of them, the model
    /// the form publishes now. Records of any other model are kept but are not shown, edited or filled.
    /// </summary>
    public static Task<List<PublishedTo>> CurrentAsync(EisenbergDb db, IReadOnlyCollection<Guid> organizationIds, CancellationToken cancellationToken = default) =>
        CurrentAsync(db.FormPublications, db.Forms, organizationIds, cancellationToken);

    private static async Task<List<PublishedTo>> CurrentAsync(DbSet<FormPublication> publications, DbSet<FormDefinition> forms, IReadOnlyCollection<Guid> organizationIds, CancellationToken cancellationToken)
    {
        var rows = await publications.AsNoTracking()
            .Where(publication => organizationIds.Contains(publication.OrganizationId))
            .Join(forms, publication => publication.FormId, form => form.Id, (publication, form) => new
            {
                publication.OrganizationId,
                FormId = form.Id,
                form.PublishedModelId,
                form.Address,
                form.FillFrozenByProcessId,
                form.FillFrozenMode,
                form.ArchivedAt
            })
            .Where(row => row.PublishedModelId != null && row.ArchivedAt == null)
            .ToListAsync(cancellationToken);
        return rows.Select(row => new PublishedTo(row.OrganizationId, row.FormId, row.PublishedModelId!.Value, row.Address, row.FillFrozenByProcessId, row.FillFrozenMode)).ToList();
    }

    public const string RetiredText = "This record belongs to a model that is no longer published for its organization. It is kept, but it cannot be edited or filled.";

    public const string BlockedText = "This form is being updated after a reported change. Filling is paused until the admin publishes the new model.";
    public const string WarnText = "This form changed and is being updated. The stored model may not match the page, so check every field before you submit.";
}
