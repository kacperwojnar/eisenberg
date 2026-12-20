using Eisenberg.Host;

var builder = ServiceHost.Create(args, "The records service");
var app = builder.Build();
await ServiceHost.UsePipelineAsync(app, seed: false);
app.MapRecords();
await ServiceHost.RunAsync(app);
