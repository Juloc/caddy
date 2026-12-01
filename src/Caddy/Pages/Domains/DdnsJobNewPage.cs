using Base.Core;
using Base.Ui;
using Caddy.Dns;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>
/// "New DDNS job" as a dialog page. The first press asks what the first run would do (the address now, what the zone holds under that name; the provider is called by that post, never by the GET); the answer is the same dialog with the main button "Make the job",
/// and only that post makes it (the service refuses a job that was not confirmed). A wrong input shows the form again with every wrong field named (FORM-02).
/// </summary>
[Page("/domains/{id:guid}/ddns/new", "dns.write", MaxBody = 4096)]
public sealed class DdnsJobNewPage(ReadDomain read, PreviewDdnsJob preview, CreateDdnsJob create) : Page
{
    private DomainHead _head = null!;
    private DdnsRunner.FirstLook? _look;
    private string _type = "A", _name = "", _every = "300";
    private bool _keep;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _head = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var found = await c.Run(read, new ById(id));
        if (!found.Ok) return PageResult.Fail(found.Error!);
        _head = found.Value;
        _type = form.Get("recordType") == "AAAA" ? "AAAA" : "A";
        _name = form.Get("name").Trim().ToLowerInvariant();
        _every = DdnsForm.Everys.Contains(form.Get("every")) ? form.Get("every") : "300";
        _keep = form.Get("keepOnMyAddress") == "1";
        var confirm = form.Get("do") == "confirm";
        var body = new DdnsJobBody(null, id, _name, _type, int.Parse(_every, System.Globalization.CultureInfo.InvariantCulture), _keep, true, confirm);
        if (confirm)
        {
            var made = await c.Run(create, body);
            return made.Ok ? PageResult.Redirect($"/domains/{id}/ddns", "ddns.saved") : FormFail.Of(made.Error!);
        }
        var looked = await c.Run(preview, body);
        if (!looked.Ok) return PageResult.From(looked.Error!);
        _look = looked.Value;
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        var back = $"/domains/{_head.Domain.Id}/ddns";
        page.Title("ddns.new").AddDialog(DdnsForm.Dialog("ddns.new", $"/domains/{_head.Domain.Id}/ddns/new", back, Form, null, _type, _name, _every, _keep, _look,
            _look is null ? "dd.look" : "ddns.create", _look is null ? "preview" : "confirm", [], null, _head.Domain.Name));
    }
}
