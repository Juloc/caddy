using System.Reflection;
using Base.Accounts;
using Base.Service;
using Caddy.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Caddy.Tests;

/// <summary>
/// The AI's tools of Caddy (TOOL-01, TOOL-03, TOOL-04; the owner's rules of 22 Dec): the list builds with a line for each tool, the main tools stay at most fifteen, the reads are reads, what discards or applies is dangerous and a call
/// without the owner's approval changes nothing (the gate refuses it, so the service never runs), and nothing on the never-list is a tool.
/// </summary>
public sealed class AiToolTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "caddy-aitools-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private sealed record Tool(string Name, bool Main, Op Op, Danger Danger, Type Service);

    private static readonly Assembly BaseWeb = typeof(Base.Web.BaseApp).Assembly;

    private (IReadOnlyList<IService> Services, IReadOnlyList<object> Entries, IReadOnlyList<Tool> Tools) Load()
    {
        Directory.CreateDirectory(_dir);
        var app = CaddyHost.Build([], b => { b.Configuration["BASE_SECRET_KEY"] = Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray()); b.Configuration["BASE_DATA"] = _dir; });
        var services = app.Services.GetServices<IService>().ToList();
        ToolMarks.Verify(services);   // what stops the start: a never-tool marked Tool, a danger that does not fit, a name used twice
        var catalog = app.Services.GetRequiredService(BaseWeb.GetType("Base.Web.ToolCatalog")!);   // the one the start makes: a tool without its line in tools.en.txt, or a line without a tool, throws here
        var entries = ((System.Collections.IEnumerable)catalog.GetType().GetProperty("All")!.GetValue(catalog)!).Cast<object>().ToList();
        object Prop(object e, string name) => e.GetType().GetProperty(name)!.GetValue(e)!;
        var tools = entries.Select(e => new Tool((string)Prop(e, "Name"), (bool)Prop(e, "Main"), (Op)Prop(e, "Op"), (Danger)Prop(e, "Danger"), (Type)Prop(e, "Service"))).ToList();
        return (services, entries, tools);
    }

    // ---------- the list

    [Fact]
    public void The_tool_list_builds_with_a_line_for_every_tool_and_the_main_tools_are_at_most_fifteen()
    {
        var (services, _, tools) = Load();
        Assert.Equal(services.Count(s => ToolMarks.IsTool(s.GetType())), tools.Count);
        Assert.True(tools.Count >= 100, $"{tools.Count} tools");
        var main = tools.Where(t => t.Main).Select(t => t.Name).Order().ToList();
        Assert.True(main.Count <= 15, $"{main.Count} main tools: {string.Join(", ", main)}");
        foreach (var route in new[] { "stage_route_create", "stage_route_update", "stage_route_delete", "stage_route_enabled" }) Assert.Contains(route, main);
        Assert.Empty(ToolMarks.UnsaidOut(services));  // every tool that names an address says whether it goes out
        Assert.Empty(services.Where(x => ToolMarks.IsTool(x.GetType()) && !x.Info.IsRead && x.Info.GoesOut is null).Select(x => x.GetType().Name));   // and every write says it: base takes silence as going out
        Assert.Empty(ToolMarks.Unmarked(services));   // every service of the areas User and Admin carries exactly one of [Tool] and [NoTool]
    }

    [Fact]
    public void The_reads_that_change_nothing_are_reads_and_every_preview_is_a_read()
    {
        var (_, _, tools) = Load();
        string[] reads = ["read_ddns_jobs", "read_today_numbers", "read_protection", "read_protection_span", "read_blocks", "read_trusted", "lookup_country", "read_proxy_status", "read_certificates", "read_revisions", "read_revision", "count_pending", "read_stats", "read_stats_hosts", "read_reader_status", "preview_staged"];
        foreach (var name in reads) Assert.Equal(Op.Read, tools.Single(t => t.Name == name).Op);
        foreach (var t in tools.Where(t => t.Name.StartsWith("preview_", StringComparison.Ordinal) || t.Name.StartsWith("read_", StringComparison.Ordinal)))
            Assert.True(t.Op == Op.Read && t.Danger == Danger.None, $"{t.Name} is {t.Op} {t.Danger}");
    }

    [Fact]
    public void What_opens_a_way_from_outside_or_loosens_the_protection_always_asks_and_what_strangers_wrote_is_marked()
    {
        var (services, _, _) = Load();
        ServiceInfo Of(string name) => services.Single(s => ToolMarks.IsTool(s.GetType()) && ToolMarks.Name(s.GetType()) == name).Info;
        // a staged route too: the target check connects to it before anything is applied
        foreach (var name in new[] { "stage_route_create", "stage_route_update", "stage_route_enabled", "update_provider", "add_allowed", "add_trusted", "add_fixed_address", "trust_blocked_address", "mark_sign_in_own", "remove_allowed", "remove_trusted",
            "remove_fixed_address", "reopen_block", "create_block", "block_sign_in", "apply_staged", "apply_dns_change", "save_protection_settings", "save_shield_settings" })
            Assert.True(Of(name).AlwaysAsks, name);
        foreach (var name in new[] { "check_certificates", "create_domain", "refresh_shield", "test_provider", "stage_dns_record", "stage_route_delete" }) Assert.False(Of(name).AlwaysAsks, name);
        foreach (var name in new[] { "read_events_page", "read_stats", "read_stats_hosts", "read_today_numbers", "read_protection", "read_sign_ins", "read_shield", "refresh_shield", "read_reader_status" }) Assert.True(Of(name).ForeignText, name);
    }

    // ---------- what is dangerous

    private static readonly string[] ApplyGroup = ["apply_staged", "apply_staged_with_approval", "rollback_to_last_good", "rollback_to_last_good_with_approval", "discard_staged"];
    private static readonly string[] DomainDnsGroup = ["delete_domain", "update_domain", "set_domain_enabled", "delete_ddns_job", "create_ddns_job", "update_ddns_job", "resume_ddns_job", "clear_staged_dns", "apply_dns_change", "undo_dns_change"];
    private static readonly string[] ProtectionGroup = ["create_block", "release_block", "release_blocks", "reload_limiter", "trust_blocked_address", "remove_trusted", "remove_allowed", "remove_fixed_address", "reopen_block", "add_trusted", "add_allowed", "mark_sign_in_own", "block_sign_in", "add_fixed_address", "save_protection_settings", "save_shield_settings"];
    private static readonly string[] ProviderAppGroup = ["delete_provider", "test_provider_write", "delete_grant", "disable_grant"];

    [Fact]
    public void The_four_dangerous_groups_are_every_dangerous_tool_there_is()
    {
        var (_, _, tools) = Load();
        var all = ApplyGroup.Concat(DomainDnsGroup).Concat(ProtectionGroup).Concat(ProviderAppGroup).Order().ToList();
        Assert.Equal(all, tools.Where(t => t.Danger == Danger.Dangerous).Select(t => t.Name).Order().ToList());
        Assert.DoesNotContain(tools, t => t.Danger == Danger.Critical);
    }

    private static string Gate(Caller caller, object entry, string mode, string? approved, string? actual, FreedMode? freed, bool card = false)
    {
        var decide = BaseWeb.GetType("Base.Web.ToolGate")!.GetMethod("Decide", BindingFlags.Public | BindingFlags.Static)!;
        var outcome = decide.Invoke(null, [caller, entry, Enum.Parse(BaseWeb.GetType("Base.Web.ToolMode")!, mode), approved, actual, freed, card])!;
        var run = (bool)outcome.GetType().GetProperty("Run")!.GetValue(outcome)!;
        return run ? "runs" : (string)outcome.GetType().GetProperty("Code")!.GetValue(outcome)!;
    }

    private void NothingRunsWithoutApproval(string[] group)
    {
        var (_, entries, _) = Load();
        var hub = new Caller(Guid.NewGuid(), "admin", "owner", "en", "light", null, Guid.NewGuid(), "", false, Via: Via.Hub);
        var approvedHub = hub with { Approved = true };
        foreach (var name in group)
        {
            var entry = entries.Single(e => (string)e.GetType().GetProperty("Name")!.GetValue(e)! == name);
            Assert.Equal(Danger.Dangerous, (Danger)entry.GetType().GetProperty("Danger")!.GetValue(entry)!);
            Assert.NotEqual(Op.Read, (Op)entry.GetType().GetProperty("Op")!.GetValue(entry)!);
            // a read, a freed tool, a chat's yes, an approval nobody gave, an approval from a card: none of them runs a dangerous tool
            Assert.Equal("approval_needed", Gate(hub, entry, "Read", null, null, null));
            Assert.Equal("approval_needed", Gate(hub, entry, "Freed", null, null, FreedMode.Free));
            Assert.Equal("approval_needed", Gate(hub, entry, "Freed", null, null, FreedMode.DoAndTell));
            Assert.Equal("approval_needed", Gate(hub, entry, "Chat", null, null, null));
            Assert.Equal("approval_needed", Gate(hub, entry, "Approved", "fp", "fp", null));
            Assert.Equal("approval_needed", Gate(approvedHub, entry, "Approved", "fp", "fp", null, card: true));
            // the owner's own button for exactly these values does run it (the gate is not simply closed), and other values do not
            Assert.Equal("runs", Gate(approvedHub, entry, "Approved", "fp", "fp", null));
            Assert.Equal("approval_mismatch", Gate(approvedHub, entry, "Approved", "fp", "other", null));
        }
    }

    [Fact] public void A_call_without_the_owners_approval_changes_nothing_for_the_apply_tools() => NothingRunsWithoutApproval(ApplyGroup);
    [Fact] public void A_call_without_the_owners_approval_changes_nothing_for_the_domain_and_dns_tools() => NothingRunsWithoutApproval(DomainDnsGroup);
    [Fact] public void A_call_without_the_owners_approval_changes_nothing_for_the_protection_tools() => NothingRunsWithoutApproval(ProtectionGroup);
    [Fact] public void A_call_without_the_owners_approval_changes_nothing_for_the_provider_and_app_tools() => NothingRunsWithoutApproval(ProviderAppGroup);

    // ---------- what is never a tool

    [Fact]
    public void No_service_of_the_never_list_is_a_tool()
    {
        var (services, _, tools) = Load();
        // secrets and keys, giving or widening an app's rights (and switching one on), the sign-in ticket of the gate
        Type[] never = [typeof(CreateProvider), typeof(ReplaceProviderKeys), typeof(RotateGrantKey), typeof(CreateGrant), typeof(UpdateGrant), typeof(RestoreGrant), typeof(SetGrantEnabled), typeof(IssueGateTicket)];
        foreach (var type in never)
        {
            Assert.Contains(services, s => s.GetType() == type);
            Assert.False(ToolMarks.IsTool(type), $"{type.Name} is a tool");
            Assert.False(string.IsNullOrWhiteSpace(type.GetCustomAttribute<NoToolAttribute>()?.Reason), $"{type.Name} has no reason");
            Assert.DoesNotContain(tools, t => t.Service == type);
        }
        foreach (var name in new[] { "create_provider", "replace_provider_keys", "rotate_grant_key", "create_grant", "update_grant", "restore_grant", "set_grant_enabled", "issue_gate_ticket" })
            Assert.DoesNotContain(tools, t => t.Name == name);
        // taking rights away is allowed: delete and switching off, and the switch off cannot switch on
        Assert.Equal(Danger.Dangerous, tools.Single(t => t.Name == "delete_grant").Danger);
        Assert.Equal(Danger.Dangerous, tools.Single(t => t.Name == "disable_grant").Danger);
        Assert.Equal(typeof(ById), ToolMarks.Types(typeof(DisableGrant)).In);
    }

    [Fact]
    public void A_page_route_service_never_becomes_a_tool_that_skips_the_locked_host_rule()
    {
        var (_, _, tools) = Load();
        Type[] page = [typeof(CreateRoute), typeof(UpdateRoute), typeof(SetRouteActive), typeof(SetRoutesActive), typeof(DeleteRoute), typeof(DeleteRoutes), typeof(RestoreRoutes), typeof(SetDomainActive),
            typeof(CheckCustomRoute), typeof(Apply), typeof(StartApply), typeof(ApplyBackTo)];
        foreach (var type in page)
        {
            Assert.False(ToolMarks.IsTool(type), $"{type.Name} is a tool");
            Assert.DoesNotContain(tools, t => t.Service == type);
            Assert.False(string.IsNullOrWhiteSpace(type.GetCustomAttribute<NoToolAttribute>()?.Reason));
        }
        // the four stage tools are the route tools; each one asks the rule
        foreach (var name in new[] { "stage_route_create", "stage_route_update", "stage_route_delete", "stage_route_enabled" }) Assert.Contains(tools, t => t.Name == name && t.Main);
    }

    // ---------- a locked host is the owner's in DNS too

    private sealed class Locked(params string[] hosts) : Caddy.Proxy.IProxySettingsSource
    {
        public Task<Caddy.Proxy.ProxySettings> ReadAsync(CancellationToken ct) => Task.FromResult(new Caddy.Proxy.ProxySettings(LockedHosts: hosts));
    }

    private static Caller Who(Via via) => new(Guid.NewGuid(), "admin", "owner", "en", "light", null, Guid.NewGuid(), "", false, Via: via);

    [Fact]
    public async Task A_staged_dns_record_on_a_locked_host_is_refused_for_a_tool_and_not_for_the_page()
    {
        var settings = new Locked("os.example.com");
        foreach (var via in new[] { Via.Hub, Via.Token })
        {
            Assert.Equal(LockedDns.Code, (await LockedDns.RefusedAsync(settings, Who(via), "example.com", ["os"], default))!.Code);          // the host itself
            Assert.Equal(LockedDns.Code, (await LockedDns.RefusedAsync(settings, Who(via), "example.com", ["*"], default))!.Code);           // a wildcard that covers it
            Assert.Equal(LockedDns.Code, (await LockedDns.RefusedAsync(settings, Who(via), "example.com", ["other", "OS."], default))!.Code); // one of several, any case, trailing dot
            Assert.Null(await LockedDns.RefusedAsync(settings, Who(via), "example.com", ["other", "www", "@"], default));
        }
        Assert.Null(await LockedDns.RefusedAsync(settings, Who(Via.Browser), "example.com", ["os"], default));
        Assert.Equal(LockedDns.Code, (await LockedDns.RefusedAsync(new Locked("example.com"), Who(Via.Hub), "example.com", ["@"], default))!.Code);   // the apex
    }

    [Fact]
    public async Task A_ddns_job_on_a_locked_host_is_refused_for_a_tool_and_not_for_the_page()
    {
        // the job's host is its name under its domain; create, update and resume all ask this one question before they write
        var settings = new Locked("julos.example.com");
        Assert.Equal(LockedDns.Code, (await LockedDns.RefusedAsync(settings, Who(Via.Hub), "example.com", ["julos"], default))!.Code);
        Assert.Null(await LockedDns.RefusedAsync(settings, Who(Via.Hub), "example.com", ["home"], default));
        Assert.Null(await LockedDns.RefusedAsync(settings, Who(Via.Browser), "example.com", ["julos"], default));
        Assert.Equal("julos.example.com", LockedDns.Host("Example.com.", " JulOS "));
        // none of the three services that write a job is free of the question or of the owner's approval
        foreach (var type in new[] { typeof(CreateDdnsJob), typeof(UpdateDdnsJob), typeof(ResumeDdnsJob) })
            Assert.Contains(type.GetConstructors().Single().GetParameters(), p => p.ParameterType == typeof(Caddy.Proxy.IProxySettingsSource));
    }

    [Fact]
    public void Every_tool_with_a_confirm_in_its_input_that_changes_something_is_dangerous()
    {
        var (services, _, tools) = Load();
        foreach (var t in tools.Where(t => t.Op != Op.Read))
        {
            var input = ToolMarks.Types(t.Service).In;
            if (input.GetProperties().Any(p => p.Name == "Confirm")) Assert.True(t.Danger == Danger.Dangerous, $"{t.Name} takes a Confirm and is {t.Danger}");
        }
        Assert.Equal(typeof(PreviewUndoDnsChange), services.Single(s => s is UndoDnsChange).Info.Preview);
    }
}
