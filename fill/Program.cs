using Eisenberg.Host;

var builder = ServiceHost.Create<Eisenberg.Data.FillDb>(args, "The fill service", "FILL_DATABASE_URL", "FOUNDRY_ENDPOINT", "FOUNDRY_API_KEY", "QDRANT_URL", "QDRANT_API_KEY", "IDENTITY_URL", "RECORDS_URL", "FORMS_URL", "ACTIVITY_URL");
builder.Services.AddHttpClient<FoundryChatClient>(client => client.Timeout = TimeSpan.FromMinutes(2));
builder.Services.AddHttpClient();
builder.Services.AddSingleton<DocumentLookup>();
var app = builder.Build();
await ServiceHost.UsePipelineAsync<Eisenberg.Data.FillDb>(app, seed: false, directory: false);
app.MapExtension();
await ServiceHost.RunAsync(app);
