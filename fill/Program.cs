using Eisenberg.Host;

var builder = ServiceHost.Create(args, "The fill service", "FOUNDRY_ENDPOINT", "FOUNDRY_API_KEY", "QDRANT_URL", "QDRANT_API_KEY");
builder.Services.AddHttpClient<FoundryChatClient>(client => client.Timeout = TimeSpan.FromMinutes(2));
builder.Services.AddHttpClient();
builder.Services.AddSingleton<DocumentLookup>();
var app = builder.Build();
await ServiceHost.UsePipelineAsync(app, seed: false);
app.MapExtension();
await ServiceHost.RunAsync(app);
