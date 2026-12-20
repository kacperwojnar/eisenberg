using Eisenberg.Host;

var builder = ServiceHost.Create(args, "The documents service", "DOCUMENTS_DATABASE_URL", "BLOB_CONNECTION_STRING", "IDENTITY_URL", "RECORDS_URL");
builder.Services.AddSingleton<FileStore>();
var app = builder.Build();
await ServiceHost.UsePipelineAsync(app, seed: false, directory: false);
app.MapFiles();
await ServiceHost.RunAsync(app);
