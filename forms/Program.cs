using Eisenberg.Host;

var builder = ServiceHost.Create(args, "The forms service", "FORMS_DATABASE_URL", "BLOB_CONNECTION_STRING", "IDENTITY_URL");
builder.Services.AddSingleton<FileStore>();
var app = builder.Build();
await ServiceHost.UsePipelineAsync(app, seed: false, directory: false);
app.MapForms();
app.MapReinterpretations();
await ServiceHost.RunAsync(app);
