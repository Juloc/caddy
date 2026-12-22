using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Caddy.Services;

namespace Caddy.Pages;

/// <summary>A form of the protection pages as a dialog written as a page (DIALOG-01): "Cancel" and "Save" in its foot, never a Save alone in the page head. <c>after</c> stands in the body under the form.</summary>
internal static class ProtectionDialog
{
    public static DialogCard Of(string titleKey, string back, string formId, Form form, params IComponent[] after) =>
        new(titleKey, back, [form, .. after], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { FormId = formId, IconName = Ic.Check }]);
}

/// <summary>Whether the configuration that runs in the proxy has the guard at all: if an old apply or a hand edit removed it, no block holds and no limit counts, and the page says so. A list of blocks that could not be written is said in the same bar.</summary>
internal sealed class GuardLine(bool? live, bool fileError) : IComponent
{
    public void Write(ref Html h)
    {
        var words = new Markup((ref Html w) => { w.T(live == false ? "prot.no_guard" : live == true ? "pr.guard_on" : "pr.guard_unknown"); if (fileError) { w.Text(" "); w.T("prot.file_error"); } });
        var bad = live == false || fileError;
        if (!bad && live == true) return;     // all is well: nothing to say
        (bad ? Notice.Danger(words) : Notice.Info(words)).Write(ref h);
    }
}
