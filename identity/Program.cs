using Eisenberg.Host;

var builder = ServiceHost.Create<Eisenberg.Data.IdentityDb>(args, "The identity service", "IDENTITY_DATABASE_URL", "ADMIN_EMAILS", "DOCUMENTS_URL");
var app = builder.Build();
await ServiceHost.UsePipelineAsync<Eisenberg.Data.IdentityDb>(app, seed: true);
app.MapGet("/auth", (IConfiguration config) =>
    Results.Json(new { tenantId = config["ENTRA_TENANT_ID"], clientId = config["ENTRA_API_CLIENT_ID"] }));
app.MapGet("/me", (HttpContext http) =>
{
    var user = Auth.Current(http);
    return Results.Json(new
    {
        user.Id,
        user.Email,
        user.Role,
        organizationIds = user.Memberships.Select(m => m.OrganizationId),
        memberships = user.Memberships.Select(m => new { m.OrganizationId, m.CanUpload, m.CanEdit, m.CanFill })
    });
});
app.MapDirectory();
await ServiceHost.RunAsync(app);
