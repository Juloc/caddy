using Base.Ui;

namespace Caddy.Pages;

/// <summary>
/// The key of an app, shown once (the 0.x <c>keyDialog</c>): where to enter it, the address of the door, the key with its copy button (<see cref="CopyText"/>: selectable without script, copied with it), and the note that it is shown only now. Whoever reads the page
/// holds the key: the page is the answer of a post, never cached (every page is <c>no-store</c>) and in no address.
/// </summary>
internal sealed class AppKeyDialog(string label, string key, string doneHref) : IComponent
{
    /// <summary>The address other apps of the family reach this app at (the alias of its container on the shared network), as 0.x showed it.</summary>
    public const string DoorAddress = "http://caddy-app:8080";

    public void Write(ref Html h) =>
        new DialogCard("ap.key.heading", doneHref,
        [
            new El(Tag.P, new Say("ap.key.for", ("name", label))).Class("muted"),
            new El(Tag.P, new T("ap.key.where")).Class("muted"),
            new El(Tag.P, new T("ap.key.address"), new Text(" "), new CopyText(DoorAddress, "ap.key.copy_address")),
            new CopyText(key, "ap.key.copy"),
            new Notice("warn", new T("ap.key.once")),
        ], [], [new LinkButton(doneHref, "ap.key.done", ButtonKind.Primary) { IconName = Ic.Check }]).Write(ref h);
}
