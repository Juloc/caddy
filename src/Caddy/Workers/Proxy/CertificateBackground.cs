using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using Base.Core;
using Microsoft.Extensions.Hosting;
using Base.Data;
using Npgsql;

namespace Caddy.Proxy;

/// <summary>Checks the certificates once after start and then every few hours, so a warning appears without anybody opening the page.</summary>
public sealed class CertificateBackground(CertificateService certificates, ILogger<CertificateBackground> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(30), stop); } catch (OperationCanceledException) { return; }
        while (!stop.IsCancellationRequested)
        {
            try { await certificates.CheckAllAsync(stop); }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning(e, "The certificate check failed"); }
            try { await Task.Delay(TimeSpan.FromHours(6), stop); } catch (OperationCanceledException) { return; }
        }
    }
}
