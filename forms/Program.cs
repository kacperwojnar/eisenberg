using Eisenberg.Host;

var builder = ServiceHost.Create(args, "The forms service", "BLOB_CONNECTION_STRING");
builder.Services.AddSingleton<FileStore>();
var app = builder.Build();
await ServiceHost.UsePipelineAsync(app, seed: false);
app.MapForms();
app.MapReinterpretations();
await ServiceHost.RunAsync(app);
