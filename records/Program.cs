using Eisenberg.Host;

var builder = ServiceHost.Create<Eisenberg.Data.RecordsDb>(args, "The records service", "RECORDS_DATABASE_URL", "IDENTITY_URL", "FORMS_URL");
var app = builder.Build();
await ServiceHost.UsePipelineAsync<Eisenberg.Data.RecordsDb>(app, seed: false, directory: false);
app.MapRecords();
await ServiceHost.RunAsync(app);
