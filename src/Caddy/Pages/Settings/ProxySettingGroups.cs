using Base.Ui;
using Base.Web.Settings;
using Caddy.Protection;
using Caddy.Proxy;
using Caddy.Shield;
using Caddy.Statistics;

namespace Caddy.Pages;

/// <summary>One card of the proxy's settings: the settings that go together, one section of the base's <c>SettingsForm</c> (plain settings and lists, one to a line); <c>?g=&lt;id&gt;</c> on the page's post saves one card alone.</summary>
internal sealed record SettingCard(string Id, string TitleKey, IReadOnlyList<SettingField> Fields)
{
    public static SettingCard Of(string id, string titleKey, params SettingField[] fields) => new(id, titleKey, fields);

    /// <summary>The card as a section of the base's <c>SettingsForm</c>; what "the home network" is, is said once under the card where the addresses of new apps are chosen.</summary>
    public SettingsSection ToSection() => new(TitleKey, Fields) 
    {
        NoteKey = Id == ProxySettingGroups.AddressesCard ? "ps.home_note" : null,
        NoteLinkKey = Id == ProxySettingGroups.AddressesCard ? "ps.home_own" : null,
        NoteHref = Id == ProxySettingGroups.AddressesCard ? "/protection/exceptions#signins" : null,
    };
}

/// <summary>One block of the proxy settings page: a card that is open (<paramref name="Fold"/> false) or a closed fold with a line of its values, and the keys of the fields in it, in order.</summary>
internal sealed record SettingBlock(string Id, string TitleKey, bool Fold, string[] Keys);

/// <summary>
/// The settings of the installation that are Caddy's own, in the cards of the proxy's settings page (OPS-03): every one of them is declared as a <c>SettingRule</c> (the rule decides what is stored; this only says how a field looks), and the test of the page reads the rules
/// and the cards against each other, so a setting that is declared and not shown is named there with its reason (<see cref="Elsewhere"/>), and one that is shown and not declared cannot be.
/// </summary>
internal static class ProxySettingGroups
{
    /// <summary>The settings that are not on this page, with where they are changed: all the protection's (the limiter, the four rules with their action and length, the scanner's paths, the block lists, the countries) are on the pages of the protection (<c>/protection/rules</c>, <c>/protection/lists</c>, <c>/protection/countries</c>), so each setting has one place; the lists of addresses that belong to the pages of the protection (the own addresses are added on the exceptions page, `/protection/exceptions/own`, and removed there one by one; the front proxies the guard believes are on `/protection/proxies`, shown on the rules page beside the guard's state), and the country rule (a choice from a catalogue).</summary>
    public static readonly string[] Elsewhere =
        [ProtectionSettings.Allow, ProtectionSettings.GuardTrusted, ShieldService.CountryMode, ShieldService.CountryCodes, ShieldService.CountryContinents,
         ShieldService.DropKey, ShieldService.FireholKey, ProtectionSettings.GuardOn, ProtectionSettings.GuardRequests, ProtectionSettings.GuardWindow, ProtectionSettings.GuardBurst, ProtectionSettings.GuardBlock,
         ProtectionSettings.RateOn, ProtectionSettings.RatePerMinute, ProtectionSettings.RateMinutes, ProtectionSettings.ErrorsOn, ProtectionSettings.ErrorsMin, ProtectionSettings.ErrorsPercent,
         ProtectionSettings.ScannerOn, ProtectionSettings.ScannerHits, ProtectionSettings.ScannerExtra, ProtectionSettings.AgentOn, ProtectionSettings.AgentMin,
         .. ProtectionSettings.RuleNames.SelectMany(r => new[] { ProtectionSettings.MinutesKey(r), ProtectionSettings.ActionKey(r) })];

    private static readonly Choice None = new("", "ps.proposal_none");

    public static readonly IReadOnlyList<SettingCard> Cards =
    [
        SettingCard.Of("certs", "ps.g.certs",
            SettingField.OneOf(ProxySettingRules.AcmeIssuer, "ps.acme_issuer", [new("acme", "ps.acme_issuer.acme"), new("internal", "ps.acme_issuer.internal")], "acme", "ps.acme_issuer_hint"),
            SettingField.Text(ProxySettingRules.AcmeEmail, "ps.acme_email", 200, "", "ps.acme_email_hint"),
            SettingField.Switch(ProxySettingRules.AcmeStaging, "ps.acme_staging", false, "ps.acme_staging_hint"),
            SettingField.Text(ProxySettingRules.AcmeDirectory, "ps.acme_directory", 200, "", "ps.acme_directory_hint"),
            SettingField.Number(ProxySettingRules.CertWarnDays, "ps.cert_warn", 2, 90, ProxySettingRules.DefaultWarnDays),
            SettingField.Number(ProxySettingRules.CertCriticalDays, "ps.cert_critical", 1, 60, ProxySettingRules.DefaultCriticalDays)),
        SettingCard.Of("gate", "ps.g.gate",
            SettingField.Text(ProxySettingRules.GateAppUrl, "ps.gate_url", 200, "", "ps.gate_url_hint"),
            SettingField.Text(ProxySettingRules.GateAppUpstream, "ps.gate_upstream", 200, "", "ps.gate_upstream_hint") with { PlaceholderValue = ProxySettingRules.DefaultAppUpstream },
            SettingField.Number(ProxySettingRules.GatePublicPort, "ps.gate_port", 1, 65535, 443, "ps.gate_port_hint")),
        SettingCard.Of("proxy", "ps.g.proxy",
            SettingField.Text(ProxySettingRules.ProbeAddress, "ps.probe", 200, "", "ps.probe_hint") with { PlaceholderValue = ProxySettingRules.DefaultProbeAddress },
            SettingField.Text(ProxySettingRules.AdminSocket, "ps.admin_socket", 200, "", "ps.admin_socket_hint") with { PlaceholderValue = ProxySettingRules.DefaultAdminSocket },
            SettingField.Text(ProxySettingRules.SecretDirectory, "ps.secret_dir", 200, "", "ps.secret_dir_hint") with { PlaceholderValue = ProxySettingRules.DefaultSecretDirectory },
            SettingField.Text(ProxySettingRules.CanaryHost, "ps.canary_host", 253, "", "ps.canary_host_hint"),
            SettingField.Number(ProxySettingRules.CanaryPort, "ps.canary_port", 1024, 65535, ProxySettingRules.DefaultCanaryPort),
            SettingField.List(ProxySettingRules.LockedHosts, "ps.locked_hosts", 20, 253, "ps.locked_hosts_hint")),
        SettingCard.Of("ddns", "ps.g.ddns",
            SettingField.List(ProxySettingRules.DdnsServicesV4, "ps.ddns_v4", 4, 200, "ps.ddns_hint"), SettingField.List(ProxySettingRules.DdnsServicesV6, "ps.ddns_v6", 4, 200, "ps.ddns_hint")),
        SettingCard.Of("custom", "ps.g.custom", SettingField.List(ProxySettingRules.CustomHandlers, "ps.custom_handlers", 50, 60, "ps.custom_handlers_hint")),
        SettingCard.Of("stats", "ps.g.stats",
            SettingField.Switch(StatsSettings.EnabledKey, "ps.stats_enabled", true, "ps.stats_enabled_hint"),
            SettingField.Number(StatsSettings.MaxKey, "ps.stats_max", StatsSettings.MinMegabytes, StatsSettings.MaxMegabytes, StatsSettings.DefaultMegabytes, "ps.stats_max_hint")),
        SettingCard.Of("apps", "ps.g.apps", SettingField.List(Caddy.Apps.AppStore.ReservedKey, "ps.reserved", 50, 63, "ps.reserved_hint")),
        // the domain a new app's address is proposed on (ARCHITECTURE.md, section 13); the choices are the domains that are on, put in by the page (<see cref="WithDomains"/>)
        SettingCard.Of(AddressesCard, "ps.g.addresses", SettingField.OneOf(Caddy.Apps.AppStore.ProposalDomainKey, "ps.proposal_domain", [None], "", "ps.proposal_domain_hint")),
    ];

    public const string AddressesCard = "addresses";

    /// <summary>
    /// How the page lays the cards out on a phone: what people set stays open in its card, the rest is in a closed fold with a line of its current values. Every field of <see cref="Cards"/> is in exactly one block (the test checks it); the posting does not
    /// know the blocks, it reads the cards, so the keys and their saving are the same.
    /// </summary>
    public static readonly IReadOnlyList<SettingBlock> Blocks =
    [
        new("certs", "ps.g.certs", false, [ProxySettingRules.AcmeIssuer, ProxySettingRules.AcmeEmail]),
        new("gate", "ps.g.gate", false, [ProxySettingRules.GateAppUrl]),
        new("stats", "ps.g.stats", false, [StatsSettings.EnabledKey, StatsSettings.MaxKey]),
        new(AddressesCard, "ps.g.addresses", false, [Caddy.Apps.AppStore.ProposalDomainKey]),
        new("certs-more", "ps.g.certs_more", true, [ProxySettingRules.AcmeStaging, ProxySettingRules.AcmeDirectory, ProxySettingRules.CertWarnDays, ProxySettingRules.CertCriticalDays]),
        new("gate-test", "ps.g.gate_test", true, [ProxySettingRules.GateAppUpstream, ProxySettingRules.GatePublicPort]),
        new("proxy", "ps.g.proxy", true, [ProxySettingRules.ProbeAddress, ProxySettingRules.AdminSocket, ProxySettingRules.SecretDirectory, ProxySettingRules.CanaryHost, ProxySettingRules.CanaryPort, ProxySettingRules.LockedHosts]),
        new("ddns", "ps.g.ddns", true, [ProxySettingRules.DdnsServicesV4, ProxySettingRules.DdnsServicesV6]),
        new("custom", "ps.g.custom", true, [ProxySettingRules.CustomHandlers]),
        new("apps", "ps.g.apps", true, [Caddy.Apps.AppStore.ReservedKey]),
    ];
    /// <summary>The card with the domains to choose from (the domain stored but no longer on stays a choice, so a form that shows it can be saved as it is).</summary>
    public static SettingCard WithDomains(SettingCard card, IEnumerable<string> domains, string? stored) =>
        card.Id != AddressesCard ? card : card with { Fields = [.. card.Fields.Select(f => f with { Choices = [None, .. domains.Concat(stored is { Length: > 0 } ? [stored] : []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(d => new Choice(d, "", null, d))] })] };

    /// <summary>Every key a card shows.</summary>
    public static IEnumerable<string> Keys => Cards.SelectMany(c => c.Fields.Select(f => f.Key));
}
