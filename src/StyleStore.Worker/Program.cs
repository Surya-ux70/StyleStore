using StyleStore.SharedKernel;
using StyleStore.Worker;

var builder = Host.CreateApplicationBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(o => o.IncludeScopes = true);

builder.Services.AddSingleton<IClock, SystemClock>();
builder.Services.AddHostedService<HeartbeatService>();

builder.Build().Run();
