using Eisenberg.Host;

var builder = ServiceHost.Create(args, "The documents service", "BLOB_CONNECTION_STRING");
builder.Services.AddSingleton<FileStore>();
var app = builder.Build();
await ServiceHost.UsePipelineAsync(app, seed: false);
app.MapFiles();
await ServiceHost.RunAsync(app);
