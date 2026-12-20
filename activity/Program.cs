using Eisenberg.Host;

var builder = ServiceHost.Create<Eisenberg.Data.ActivityDb>(args, "The activity service", "ACTIVITY_DATABASE_URL", "IDENTITY_URL", "FORMS_URL", "DOCUMENTS_URL");
var app = builder.Build();
await ServiceHost.UsePipelineAsync<Eisenberg.Data.ActivityDb>(app, seed: false, directory: false);
app.MapActivity();
await ServiceHost.RunAsync(app);
