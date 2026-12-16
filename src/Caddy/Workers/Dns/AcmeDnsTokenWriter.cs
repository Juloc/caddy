using Caddy.Proxy;
using Microsoft.Extensions.Hosting;

namespace Caddy.Dns;

/// <summary>
/// Writes the token of the ACME door into the shared secret folder when the app starts (the token is new at every start; the proxy's module reads the file at every call). The folder comes from the settings, so the write waits for the database and tries again
/// a few times; a folder that cannot be written is said in the log (the proxy then cannot ask for a DNS challenge through the app until the next start).
/// </summary>
public sealed class AcmeDnsTokenWriter(AcmeDnsToken token, IProxySettingsSource settings, ILogger<AcmeDnsTokenWriter> log) : BackgroundService
{
    private const int Tries = 10;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        for (var attempt = 1; attempt <= Tries && !stop.IsCancellationRequested; attempt++)
        {
            try { token.Write((await settings.ReadAsync(stop)).SecretDirectory); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or Npgsql.NpgsqlException or InvalidOperationException)
            {
                if (attempt == Tries) { log.LogError("The token file of the ACME door could not be written: {Reason}", e.Message); return; }
                try { await Task.Delay(TimeSpan.FromSeconds(5), stop); } catch (OperationCanceledException) { return; }
            }
        }
    }
}
