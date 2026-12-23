using System.Text.RegularExpressions;
using Base.Data;
using Caddy.Shield;

namespace Caddy.Tests;

/// <summary>The country of a blocked address on the overview comes from the table in memory: none while it is not loaded, then the flag.</summary>
[Collection("country table")]   // CountryLookup is one static table for the process (ShieldDbTests)
public sealed class OverviewFlagTests : IDisposable
{
    public void Dispose() => CountryLookup.Table = CountryTable.Empty;

    [Fact]
    public async Task The_card_shows_the_shield_until_the_countries_are_loaded_and_then_the_flag()
    {
        CountryLookup.Table = CountryTable.Empty;
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AdminAsync();
        await kit.Data.ExecAsync("insert into blocks (id, address, reason, source, expires_at, created_at) values ($1, '198.51.100.9', 'Scanning', 'manual', now() + interval '2 hours', now())", default, Guid.CreateVersion7());
        var (_, before) = await kit.PartAsync("/overview/tiles", admin);
        Assert.Contains("198.51.100.9", before); Assert.DoesNotContain("flag-lead", before);
        CountryLookup.Table = CountryTable.Parse(new StringReader("198.51.100.0,198.51.100.255,NL\n"));
        var (_, after) = await kit.PartAsync("/overview/tiles", admin);
        Assert.Single(Regex.Matches(after, "flag-lead")); Assert.Contains("flags/nl.svg", after);
    }
}
