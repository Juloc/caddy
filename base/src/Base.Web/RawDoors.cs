namespace Base.Web;

/// <summary>What a request to an endpoint that is not a page proves, instead of the session and the form token a page's post carries (SEC-03, SEC-04).</summary>
public enum DoorProof
{
    /// <summary>Nothing: the answer says nothing private (health, about).</summary>
    None,

    /// <summary>The form of the app's own page: an Origin of this host (or <c>null</c> with <c>Sec-Fetch-Site: same-origin</c>), no session needed.</summary>
    Origin,

    /// <summary>The form of the app's own page of a signed-in person: the same Origin, the session, and the session's form token.</summary>
    Session,

    /// <summary>The state of a flow this browser began and the cookie that binds it: a GET that signs somebody in, because the hub sends the browser there.</summary>
    State,

    /// <summary>A signed token of the hub, checked against its keys: a POST from the hub's server, which cannot carry an Origin or a form token.</summary>
    Signature,
}

/// <summary>One endpoint of the 1.0 host that is not a page.</summary>
public sealed record RawDoor(string Method, string Path, DoorProof Proof);

/// <summary>
/// The endpoints of the 1.0 host that are not pages, ALL of them, in ONE place (SEC-03). A page guards itself in the pipeline (session, permission, origin, form token); these
/// answer without it, each by the proof its kind names: a path is here with its method, and a test reads the endpoints the host really maps and fails for one that is not on this list (or is on it and not mapped). The paths of the hub are the
/// same as in 0.x, because the hub knows them (<see cref="HubPaths"/>).
/// </summary>
public static class RawDoors
{
    public const string Health = "/api/health", About = "/api/about";

    public static readonly IReadOnlyList<RawDoor> All =
    [
        new("GET", Health, DoorProof.None),
        new("GET", About, DoorProof.None),
        new("POST", HubPaths.Begin, DoorProof.Origin),
        new("GET", HubPaths.Callback, DoorProof.State),
        new("POST", HubPaths.BackChannelLogout, DoorProof.Signature),
        new("POST", HubPaths.Confirm, DoorProof.Session),
    ];

    /// <summary>The largest body any of these takes (a form of a few short fields, or one signed token), as for the sign-in.</summary>
    public const int MaxBody = 4096;
}
