using Microsoft.EntityFrameworkCore;

namespace Eisenberg.Data;

public static class Publication
{
    /// <summary>Marks the model published and attaches it to exactly these organizations. Does not save.</summary>
    public static void Apply(EisenbergDb db, FormDefinition form, FormModelVersion model, IReadOnlyCollection<Guid> organizationIds, DateTimeOffset now)
    {
        model.Status = ModelStatus.Published;
        model.PublishedAt ??= now;
        form.PublishedModelId = model.Id;
        db.FormPublications.RemoveRange(form.Publications);
        foreach (var organizationId in organizationIds.Distinct())
            db.FormPublications.Add(new FormPublication { FormId = form.Id, OrganizationId = organizationId });
    }

    /// <summary>The fill freeze a user sees, or null when the form can be filled normally.</summary>
    public static async Task<FormDefinition?> FrozenAsync(EisenbergDb db, Guid formId, CancellationToken cancellationToken = default) =>
        await db.Forms.AsNoTracking().SingleOrDefaultAsync(f => f.Id == formId && f.FillFrozenByProcessId != null, cancellationToken);

    public const string BlockedText = "This form is being updated after a reported change. Filling is paused until the admin publishes the new model.";
    public const string WarnText = "This form changed and is being updated. The stored model may not match the page, so check every field before you submit.";
}
