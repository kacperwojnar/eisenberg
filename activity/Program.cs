using Eisenberg.Host;

var builder = ServiceHost.Create(args, "The activity service");
var app = builder.Build();
await ServiceHost.UsePipelineAsync(app, seed: false);
app.MapActivity();
await ServiceHost.RunAsync(app);
