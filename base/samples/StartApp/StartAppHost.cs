using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Settings;

namespace StartApp;

/// <summary>
/// The start app's own part of an app on 1.0: its definition (id, name, roles with their permissions, migrations) and the four calls of the base. Everything else (the data sources,
/// the accounts, the door, the guard, the headers, the texts and files) is the base's.
/// </summary>
public static class StartAppHost
{
    public const string AppIdValue = "startapp";

    public static MigrationSet Migrations => MigrationSet.FromAssembly(typeof(StartAppHost).Assembly, "startapp");

    /// <summary>The app's definition. The roles and their permissions are the one table of SEC-03; the role "admin" holds every permission and names none.</summary>
    public static BaseAppOptions Options => new(AppIdValue, "Start App", typeof(StartAppHost).Assembly)
    {
        Migrations = [Migrations],
        Description = new Localized("A small list of things to remember.", "Eine kleine Liste von Dingen, die man nicht vergessen will."),
        Icon = "bookmark",
        // the file part (decision 407): a person keeps files, attaches them to an entry and shares one by link; the page /files is in the menu
        Files = new FilesOptions(),
        // the one setting of the list: the person's own filter, which is also the default of the "open only" choice
        Settings = [SettingRule.Bool("items.hideDone", SettingScope.Person)],
        // the guided setup (decisions 796 and 797): two steps for the administrator (the second may be put off; the first is done when a second person exists, the second when the address of the site is set)
        // and two steps each person gets for themselves: one they confirm by pressing, one that shows only once the address of the site is set
        Setup =
        [
            new("people", new Localized("Invite a person", "Eine Person einladen"), new Localized("The list is better with company. Invite someone who may read and write entries.", "Die Liste ist zu zweit besser. Lade jemanden ein, der Einträge lesen und schreiben darf."), "/people/new", false,
                async call => (await call.Run(call.Service<ListPeople>(), new PeopleQuery(null, 2))) is { Ok: true } people && people.Value.Items.Count > 1),
            new("address", new Localized("Set the address of the site", "Die Adresse der Seite eintragen"), new Localized("Links in messages need the address people use to reach this app.", "Links in Nachrichten brauchen die Adresse, unter der diese App erreichbar ist."), "/settings", true,
                async call => (await call.Service<Base.Web.Settings.SettingsStore>().GetInstanceAsync(call.Ct)).ContainsKey("site.address")),
            new("welcome", new Localized("Look around", "Schau dich um"), new Localized("The overview shows what is on your list. Press \"Done, next\" when you have had a look.", "Die Übersicht zeigt, was auf deiner Liste steht. Drücke \"Erledigt, weiter\", wenn du dich umgesehen hast."), "/overview", false)
            { Scope = SetupScope.Person, Permission = "items.read" },
            new("phone", new Localized("Open the list on your phone", "Die Liste auf dem Handy öffnen"), new Localized("Open the address of this app on your phone and add it to the home screen.", "Öffne die Adresse dieser App auf dem Handy und lege sie auf den Startbildschirm."), "/settings", true)
            { Scope = SetupScope.Person, Permission = "items.read", Applies = async call => (await call.Service<Base.Web.Settings.SettingsStore>().GetInstanceAsync(call.Ct)).ContainsKey("site.address") },
        ],
        // the AI of the app: the wide top bar shows the spark that leads to its page
        AiPage = "/ask",
        // the menu: the list, and the settings at the foot (and in the person menu)
        Places =
        [
            new("/overview", "nav.overview", "activity", "items.read"),
            new("/", "nav.items", "list", "items.read"),
            new("/timeline", "nav.timeline", "calendar", "items.read"),
            new("/ask", "nav.ask", "spark", "items.read"),
            new(FilePaths.List, "nav.files", "folder", Permissions.Session),
            new("/settings", "settings.title", "sliders", Permissions.Session, Foot: true),
            // the app's own area of the settings: it stands first among the person's areas, so a wide screen opens it (decision 859)
            new("/settings/list", "settings.list", "list", Permissions.Session, SettingsGroup: "settings.group.person", SubKey: "settings.list_sub"),
        ],
        Roles =
        [
            new(Roles.Admin, new Localized("Administrator", "Administration")),
            new("member", new Localized("Member", "Mitglied"), ["items.read", "items.write"]),
            new("viewer", new Localized("Viewer", "Leser"), ["items.read"]),
        ],
    };

    /// <summary>The one demo right the start app may grant to a connected app (CONTRACT-03), behind the flag <see cref="ConnectDemoFlag"/>: it shows how an app declares its scopes; nothing in the start app reads what it allows.</summary>
    public static ConnectOptions ConnectDemo => new() { Scopes = [new("demo.read", "connect.scope.demo")] };

    /// <summary>The command-line flag that makes the start app offer connect with <see cref="ConnectDemo"/>. Off by default: without it <c>/connect</c> and <c>/api/connect/…</c> are not there.</summary>
    public const string ConnectDemoFlag = "--connect-demo";

    /// <summary>The flag that gives the start app a desk with three made-up apps (decision 398): the search of the desktop at <c>/desk/search</c>, shown in the catalogue's demo desk. It needs connect, so it turns that on too.</summary>
    public const string DeskDemoFlag = "--desk-demo";

    /// <summary>
    /// Makes the app. The connection string comes from the setting BASE_DB. <paramref name="configure"/> lets a test change the host (for example the test server); <paramref name="options"/> lets it
    /// change the app's definition (a place of the menu that only some roles may open).
    /// </summary>
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null, Func<BaseAppOptions, BaseAppOptions>? options = null)
    {
        var builder = WebApplication.CreateSlimBuilder(args);
        configure?.Invoke(builder);
        var definition = options is null ? Options : options(Options);
        if (args.Contains(ConnectDemoFlag) || args.Contains(DeskDemoFlag)) definition = definition with { Connect = ConnectDemo };
        if (args.Contains(DeskDemoFlag))
            definition = definition with { Desk = new Base.Web.Desk.DeskOptions { OwnPlaces = true, Apps = _ => [new("todo", "Todo", "/icon.svg", "/", Symbol: "check"), new("calendar", "Calendar", "/icon.svg", "https://calendar.example.com/", "dates", Symbol: "calendar"), new("notes", "Notes", "/icon.svg", "https://notes.example.com/", Symbol: "school"), new("files", "Files", "/icon.svg", "https://files.example.com/", Symbol: "folder"), new("docker", "Docker", "/icon.svg", "https://docker.example.com/", Symbol: "cpu"), new("caddy", "Caddy", "/icon.svg", "https://caddy.example.com/", Symbol: "shield"), new("catalog", "Catalogue", "/icon.svg", "/base/catalog", Symbol: "folder")] } };
        builder.Services.AddBinPurge("sk_items");        // the housekeeping of the bin (decision 484): what went into it more than 30 days ago is removed
        builder.Services.AddScoped<IHintNames, Items.ItemHintNames>();        // the name in the toast of a delete (decision 571): the title, only if the person may read the entry
        builder.AddBase(definition);
        var app = builder.Build();
        app.UseBase();
        app.MapBase();
        // the live channel as an app uses it: a stream of "the list changed" for the person who asks, and a write that publishes it (the notification after a committed write, in this process)
        app.MapLiveStream("/api/live/items", "items.read", caller => "items:" + caller.UserId);
        var live = app.Services.GetRequiredService<LiveHub>();
        app.Services.GetRequiredService<WriteNotifier>().Subscribe(done =>
        {
            if (done.UserId is { } user && done.Service.Namespace == typeof(StartAppHost).Namespace + ".Items" && done.Service.Name is "CreateItem" or "UpdateItem" or "DeleteItem" or "TrashItem" or "UndoTrashItem" or "SetItemDone" or "DeleteItems" or "ApiCreateItem")
            {
                live.Publish("items:" + user, "changed");
                live.PublishRegion("items:" + user, "counts");
            }
        });
        return app;
    }

    /// <summary>Brings the schema up to date, writes the setup code to the log while there is no account, then starts.</summary>
    public static async Task StartAsync(WebApplication app)
    {
        await app.StartBaseAsync();
        await app.StartAsync();
    }
}

public static class StartAppProgram
{
    public static async Task Main(string[] args)
    {
        // two helpers for scripts/measure.sh, throwaway data only: a person with a real password hash and known one-time codes, and the code of the moment for a made-up secret
        if (args is ["seed-person", var name, var password, var secret, var recoveryPrefix, var count]) { await StartAppTools.SeedPersonAsync(name, password, secret, recoveryPrefix, int.Parse(count)); return; }
        if (args is ["code", var key]) { Console.WriteLine(StartAppTools.CodeNow(key)); return; }

        var app = StartAppHost.Build(args);
        await StartAppHost.StartAsync(app);
        await app.WaitForShutdownAsync();
    }
}

/// <summary>
/// What scripts/measure.sh needs to sign in for real: a person whose password is hashed by the base's own hasher, a made-up authenticator secret, and many one-time recovery
/// codes (a code of the app works once per 30 seconds, so a measurement of twenty sign-ins could not use it). Never a real person: the values come from the script.
/// </summary>
internal static class StartAppTools
{
    public static async Task SeedPersonAsync(string name, string password, string secret, string recoveryPrefix, int count)
    {
        var app = StartAppHost.Build([]);
        await app.StartBaseAsync();
        var users = app.Services.GetRequiredService<UserStore>();
        var hasher = app.Services.GetRequiredService<PasswordHasher>();
        var codes = Enumerable.Range(1, count).Select(i => RecoveryCodes.Hash($"{recoveryPrefix}-{i:0000}"));
        await users.CreateAsync(name, await hasher.HashAsync(password), secret, confirmed: true, codes, [Roles.Admin], replacePending: false);
    }

    public static string CodeNow(string secret) => Totp.Hotp(Base32.Decode(secret), TimeProvider.System.GetUtcNow().ToUnixTimeSeconds() / Totp.StepSeconds);
}
