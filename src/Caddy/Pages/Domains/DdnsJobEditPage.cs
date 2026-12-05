using Base.Core;
using Base.Ui;
using Caddy.Dns;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// "Edit DDNS job" as a dialog page: how often it checks and whether it takes over a record that holds another value. Switching "take over" on lets the job overwrite a value somebody else set, so that save asks for the first-run look again (a post that shows the answer)
/// and only the second post saves it. "Pause" or "Resume" is a button of the same form, "Delete" its own question. A job that stopped (flapping, a refused login, a value changed elsewhere) says why and offers the way on.
/// </summary>
[Page("/ddns/{id:guid}", "dns.write", MaxBody = 4096)]
public sealed class DdnsJobEditPage(ReadDdnsJob read, PreviewDdnsJob preview, UpdateDdnsJob update, ResumeDdnsJob resume) : Page
{
    private DdnsJob _job = null!;
    private DdnsRunner.FirstLook? _look;
    private string _every = "300";
    private bool _keep;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _job = result.Value;
        (_every, _keep) = (DdnsForm.EveryOf(_job.IntervalSeconds), _job.KeepOnMyAddress);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var found = await c.Run(read, new ById(id));
        if (!found.Ok) return PageResult.Fail(found.Error!);
        _job = found.Value;
        var back = $"/domains/{_job.DomainId}/ddns";
        var action = form.Get("do");
        DdnsJobBody Body(int? every, bool? keep, bool? enabled, bool confirm) => new(id, null, null, null, every, keep, enabled, confirm);
        switch (action)
        {
            case "toggle":
            {
                var r = await c.Run(update, Body(null, null, !_job.Enabled, false));
                return r.Ok ? PageResult.Redirect(back, _job.Enabled ? "dp.ddns.paused" : "ddns.resumed") : PageResult.From(r.Error!);
            }
            case "resume":
            {
                var r = await c.Run(resume, new ById(id));
                return r.Ok ? PageResult.Redirect(back, "ddns.resumed") : PageResult.From(r.Error!);
            }
            case "take_theirs":      // the job is paused and the provider's value stays
            {
                var r = await c.Run(update, Body(null, null, false, false));
                return r.Ok ? PageResult.Redirect(back, "dp.ddns.paused") : PageResult.From(r.Error!);
            }
            case "write_mine":       // the job keeps the name on this address again: it overwrites what is there, which is the step that needs the confirmation
            {
                var r = await c.Run(update, Body(null, true, null, true));
                if (!r.Ok) return PageResult.From(r.Error!);
                var resumed = await c.Run(resume, new ById(id));
                return resumed.Ok ? PageResult.Redirect(back, "ddns.resumed") : PageResult.From(resumed.Error!);
            }
        }
        _every = DdnsForm.Everys.Contains(form.Get("every")) ? form.Get("every") : DdnsForm.EveryOf(_job.IntervalSeconds);
        _keep = form.Get("keepOnMyAddress") == "1";
        var every = int.Parse(_every, System.Globalization.CultureInfo.InvariantCulture);
        if (action != "confirm" && _keep && !_job.KeepOnMyAddress)
        {
            var looked = await c.Run(preview, new DdnsJobBody(null, _job.DomainId, _job.Name, _job.RecordType, every, true, null, null));
            if (!looked.Ok) return PageResult.From(looked.Error!);
            _look = looked.Value;
            return PageResult.Render();
        }
        var saved = await c.Run(update, Body(every, _keep, null, action == "confirm"));
        return saved.Ok ? PageResult.Redirect(back, "ddns.saved") : FormFail.Of(saved.Error!);
    }

    public override void Define(PageBody page)
    {
        var back = $"/domains/{_job.DomainId}/ddns";
        List<IComponent> start = [new Button(_job.Enabled ? "dd.pause" : "dd.resume", ButtonKind.Quiet) { IconName = "pause", FormId = DdnsForm.FormId, Name = "do", Value = "toggle" }, new LinkButton($"/ddns/{_job.Id}/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash }];
        IComponent? notice = null;
        if (_job.State == "changed_elsewhere")
            notice = new Notice("warn", new Say("dn.clear.elsewhere", ("name", _job.FullName)), new El(Tag.Div,
                new Button("dn.clear.take_theirs", ButtonKind.Tonal) { IconName = Ic.Check, FormId = DdnsForm.FormId, Name = "do", Value = "take_theirs" },
                new Button("dn.clear.write_mine", ButtonKind.Tonal) { IconName = Ic.Check, FormId = DdnsForm.FormId, Name = "do", Value = "write_mine" }).Class("cluster"));
        else if (_job.State is "flapping" or "stopped")
            notice = new Notice("warn", new T("ddns.state." + _job.State), new El(Tag.Div, new Button("dd.resume", ButtonKind.Tonal) { IconName = "play", FormId = DdnsForm.FormId, Name = "do", Value = "resume" }).Class("cluster"));
        page.Title("ddns.edit").AddDialog(DdnsForm.Dialog("ddns.edit", $"/ddns/{_job.Id}", back, Form, (_job.FullName, _job.RecordType), _job.RecordType, _job.Name, _every, _keep, _look,
            _look is null ? "common.save" : "ddns.save_confirm", _look is null ? "save" : "confirm", start, notice, _job.DomainName));
    }
}
