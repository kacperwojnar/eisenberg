using Eisenberg.Host;

var builder = ServiceHost.Create(args, "The activity service", "ACTIVITY_DATABASE_URL", "IDENTITY_URL");
var app = builder.Build();
await ServiceHost.UsePipelineAsync(app, seed: false, directory: false);
app.MapActivity();
await ServiceHost.RunAsync(app);
