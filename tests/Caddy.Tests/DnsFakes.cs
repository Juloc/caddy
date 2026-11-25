using System.Security.Cryptography;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Caddy.Dns;
using Caddy.Proxy;
using Microsoft.Extensions.Logging.Abstractions;

namespace Caddy.Tests;

/// <summary>Fakes shared by the DNS tests: a provider client that behaves like the real one (an id in a record decides which record is written), fixed address services, development settings.</summary>
internal sealed class FakeDns : IDnsClient
{
    public List<DnsRecord> Zone = [new("1", "@", "A", null, "203.0.113.200"), new("2", "app", "A", null, "203.0.113.21")];
    public int Lists, Updates; public List<RecordOp> Sent = []; public Error? Failure; public bool DropWrites, RefuseDeletes, FailReads; public HashSet<string> MissingZones = [];
    public Task<Result<ZoneInfo>> ZoneAsync(DnsAccount a, string d, CancellationToken ct) => Task.FromResult(MissingZones.Contains(d) ? (Result<ZoneInfo>)new Error(ErrorKind.Failed, "dns.zone_not_found", "x") : new ZoneInfo(d, 3600, "1"));
    public async Task<Result<DnsRecord[]>> RecordsAsync(DnsAccount a, string d, CancellationToken ct) { Lists++; if (OnList is { } hook) { OnList = null; await hook(); } if (FailReads && Updates > 0) return new Error(ErrorKind.Failed, "dns.unreachable", "x"); return Failure is { } f ? (Result<DnsRecord[]>)f : Zone.ToArray(); }
    public async Task<Result<DnsRecord[]>> UpdateAsync(DnsAccount a, string d, IReadOnlyList<RecordOp> ops, CancellationToken ct)
    {
        Updates++;
        if (OnUpdate is { } hook) await hook();
        if (!DropWrites) foreach (var o in ops)
        {
            // like the real provider (and the fake one in dev/): a record that carries an id overwrites the record with that id, whatever the operation says
            var id = (o.Kind == RecordOpKind.Delete ? o.Before! : o.After!).Id;
            Sent.Add(o);
            if (id is not null && Zone.FindIndex(z => z.Id == id) is var at and >= 0)
            {
                if (o.Kind == RecordOpKind.Delete) { if (!RefuseDeletes) Zone.RemoveAt(at); }
                else Zone[at] = o.After!;
            }
            else if (o.Kind == RecordOpKind.Create) Zone.Add(o.After! with { Id = "n" + Zone.Count });
        }
        return Zone.ToArray();
    }
    public SemaphoreSlim Lock = new(1, 1); public bool ChallengeAppears; public Func<Task>? OnList, OnUpdate;
    public async Task<Result<T>> ExclusiveAsync<T>(DnsAccount a, Func<IDnsClient, Task<Result<T>>> work, CancellationToken ct)
    {
        if (Failure is { Code: "dns.login_failed" } login) return login;
        await Lock.WaitAsync(ct);
        try { await Task.Delay(20, ct); return await work(this); } finally { Lock.Release(); }   // like the real client: one operation per account at a time
    }
    public Task<Result> LoginAsync(DnsAccount a, CancellationToken ct) => Task.FromResult(Failure is { } f ? (Result)f : Result.Success);
}
internal sealed class FakeFinder : IAddressFinder { public string? A = "198.51.100.7", B = "198.51.100.7"; public int Asked; public Task<AddressAnswers> FindAsync(bool v6, bool plain, CancellationToken ct) { Asked++; return Task.FromResult(new AddressAnswers(A, B)); } }
internal sealed class Settings : IProxySettingsSource { public Task<ProxySettings> ReadAsync(CancellationToken ct) => Task.FromResult(new ProxySettings(AcmeIssuer: "internal")); }

