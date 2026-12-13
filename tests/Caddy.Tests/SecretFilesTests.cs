using System.Security.Cryptography;
using Base.Accounts;
using Base.Core;
using Caddy.Proxy;

namespace Caddy.Tests;

/// <summary>The secret files and the apply that dies between writing them and the load (against the real database for the provider's secret).</summary>
public sealed class SecretFilesTests : IClassFixture<TestDb>
{
    private readonly TestDb _t;
    public SecretFilesTests(TestDb t) => _t = t;

    [Fact]
    public async Task Files_written_by_an_apply_that_died_before_the_load_make_the_next_apply_load()
    {
        _t.SkipIfMissing();
        var dir = Path.Combine(Path.GetTempPath(), "caddy-secrets-" + Ids.Token(6));
        try
        {
            var box = new SecretBox(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
            var store = new ProxyStore(_t.Db, box);
            var provider = (await store.CreateProviderAsync("p-" + Ids.Token(4), "123", "", "key-1", "pass-1")).Value;
            var snapshot = new Snapshot([new(provider.Id, "netcup", provider.Label, "123", "", true)], [new(Guid.CreateVersion7(), "example.com", "wildcard", true, "dns", provider.Id, true)], []);
            var files = new SecretFiles(store, new Caddy.Gate.GateService(_t.Db, box, null!, TimeProvider.System, new RevisionStore(_t.Db)));
            var settings = new ProxySettings { SecretDirectory = dir };

            var first = (await files.SyncAsync(snapshot, settings, default)).Value;
            Assert.True(first.Changed);                                    // the files are new
            // the apply dies here: no load, no restore, no commit. The next one finds the same files in place.
            var second = (await files.SyncAsync(snapshot, settings, default)).Value;
            Assert.True(second.Changed);                                   // but Caddy has not read them: the load must happen
            await second.CommitStale(default);                             // the apply loaded and sealed
            Assert.False((await files.SyncAsync(snapshot, settings, default)).Value.Changed);
            Assert.False(File.Exists(Path.Combine(dir, SecretFiles.PendingMarker)));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_restored_sync_leaves_no_marker_behind()
    {
        _t.SkipIfMissing();
        var dir = Path.Combine(Path.GetTempPath(), "caddy-secrets-" + Ids.Token(6));
        try
        {
            var box = new SecretBox(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
            var store = new ProxyStore(_t.Db, box);
            var provider = (await store.CreateProviderAsync("p-" + Ids.Token(4), "123", "", "key-1", "pass-1")).Value;
            var snapshot = new Snapshot([new(provider.Id, "netcup", provider.Label, "123", "", true)], [new(Guid.CreateVersion7(), "example.com", "wildcard", true, "dns", provider.Id, true)], []);
            var files = new SecretFiles(store, new Caddy.Gate.GateService(_t.Db, box, null!, TimeProvider.System, new RevisionStore(_t.Db)));
            var sync = (await files.SyncAsync(snapshot, new ProxySettings { SecretDirectory = dir }, default)).Value;
            await sync.Restore(default);
            Assert.False(File.Exists(Path.Combine(dir, SecretFiles.PendingMarker)));
            Assert.Empty(Directory.EnumerateFiles(dir));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
