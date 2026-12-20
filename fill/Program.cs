using Eisenberg.Host;

var builder = ServiceHost.Create(args, "The fill service", "FILL_DATABASE_URL", "FOUNDRY_ENDPOINT", "FOUNDRY_API_KEY", "QDRANT_URL", "QDRANT_API_KEY", "IDENTITY_URL", "RECORDS_URL");
builder.Services.AddHttpClient<FoundryChatClient>(client => client.Timeout = TimeSpan.FromMinutes(2));
builder.Services.AddHttpClient();
builder.Services.AddSingleton<DocumentLookup>();
var app = builder.Build();
await ServiceHost.UsePipelineAsync(app, seed: false, directory: false);
app.MapExtension();
await ServiceHost.RunAsync(app);
