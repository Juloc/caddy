// The entry point: the commands of the container, then the host (CaddyHost.cs) as every app of 1.0 has it.
if (await Caddy.Protection.BlockCommands.RunAsync(args) is { } blockExit) return blockExit;   // the way out of a lock-out: dotnet Caddy.dll blocks release-all (README)

var app = Caddy.CaddyHost.Build(args);
await Caddy.CaddyHost.StartAsync(app);
await app.WaitForShutdownAsync();
return 0;

public partial class Program;
