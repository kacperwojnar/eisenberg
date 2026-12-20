using Eisenberg.Host;

var builder = ServiceHost.Create(args, "The records service", "RECORDS_DATABASE_URL", "IDENTITY_URL");
var app = builder.Build();
await ServiceHost.UsePipelineAsync(app, seed: false, directory: false);
app.MapRecords();
await ServiceHost.RunAsync(app);
