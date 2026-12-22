using System.Text;
using System.Text.RegularExpressions;

namespace Base.Tests;

/// <summary>
/// Rules that the files of the repository can show by themselves (docs/RULES.md names each test at its rule). They read the sources;
/// nothing is started. scripts/check-app.sh runs the same kind of checks on an app made from the base.
/// </summary>
public partial class RuleFileTests
{
    [Fact]
    public void Every_place_the_base_adds_to_an_app_names_a_text_of_the_base_itself_not_of_the_start_app()
    {
        // 1.1.0 named "ask.title" for the connect page, a text only the start app has: every shell page of any other app was a 500 for an administrator (found by todo)
        var own = new[] { "src/Base.Web/Texts/en.txt", "src/Base.Ui/Texts/en.txt", "src/Base.Accounts/Texts/en.txt" }.Select(f => Repo.Path_(f)).Where(File.Exists)
            .SelectMany(f => File.ReadAllLines(f)).Select(l => l.Split('=', 2)[0].Trim()).Where(k => k.Length > 0 && !k.StartsWith('#')).ToHashSet();
        var keys = Regex.Matches(File.ReadAllText(Repo.Path_("src/Base.Web/BaseApp.cs")), @"new Place\([^,]+,\s*""([^""]+)""").Select(m => m.Groups[1].Value).ToArray();
        Assert.NotEmpty(keys);
        Assert.All(keys, k => Assert.Contains(k, own));
    }

    internal static IEnumerable<string> Files(string[] folders, string pattern) =>
        folders.Select(f => Repo.Path_(f)).Where(Directory.Exists)
            .SelectMany(f => Directory.EnumerateFiles(f, pattern, SearchOption.AllDirectories))
            .Where(f => !Regex.IsMatch(f.Replace('\\', '/'), "/(bin|obj|data|node_modules)/"));

    private static string Rel(string file) => Path.GetRelativePath(Repo.Root, file).Replace('\\', '/');

    private static IEnumerable<string> Scripts() => Files(["samples", "src"], "*.js");
    private static IEnumerable<string> Code() => Files(["src", "samples"], "*.cs");

    private static void None(IEnumerable<string> files, string pattern, string what, Func<string, bool>? except = null)
    {
        var re = new Regex(pattern);
        var hits = files.Where(f => except is null || !except(Rel(f)))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (f, line, i)).Where(x => re.IsMatch(x.line)).Select(x => $"{Rel(x.f)}:{x.i + 1}: {x.line.Trim()}"))
            .ToArray();
        Assert.True(hits.Length == 0, what + ":\n" + string.Join("\n", hits.Take(20)));
    }

    // ---- CODE ----

    // OCR-01, decisions 564 and 740: the packages of the optional reading module, named by Base.Ocr alone (PDFtoImage draws a page, the owner's yes of 14 Dec)
    private static readonly string[] OcrPackages = ["RapidOcrNet", "Microsoft.ML.OnnxRuntime", "SkiaSharp", "SkiaSharp.NativeAssets.Linux.NoDependencies", "PdfPig", "PDFtoImage"];

    [Fact]
    public void The_ocr_module_is_referenced_only_by_the_tests_and_an_app_that_opts_in()
    {
        // OCR-01: no project of the base or the start app references Base.Ocr, so an app without OCR neither builds nor ships its packages; the packages stand in Base.Ocr alone
        var projects = Files(["src", "samples"], "*.csproj").Where(f => Path.GetFileName(f) != "Base.Ocr.csproj").ToArray();
        Assert.NotEmpty(projects);
        Assert.DoesNotContain(projects, f => File.ReadAllText(f).Contains("Base.Ocr", StringComparison.Ordinal));
        Assert.DoesNotContain(projects, f => OcrPackages.Any(p => File.ReadAllText(f).Contains($"Include=\"{p}\"", StringComparison.Ordinal)));
        var own = File.ReadAllText(Repo.Path_("src/Base.Ocr/Base.Ocr.csproj"));
        Assert.All(OcrPackages, p => Assert.Contains($"<PackageReference Include=\"{p}\"", own));
        // the app's solution is written without it, and the script says why
        Assert.Matches(@"\[ ""\$\(basename ""\$m""\)"" = Base\.Ocr \] \|\|", File.ReadAllText(Repo.Path_("scripts/new-app.sh")));
        Assert.DoesNotContain("Base.Ocr", File.ReadAllText(Repo.Path_("templates/app/app.slnx")));
    }

    [Fact]
    public void Only_the_allowed_packages_are_referenced()
    {
        // CODE-02: what an app may reference; the base itself uses the first four and the two of the thumbnails (NetVips, FILE-06) (DuckDB is for apps that keep logs and statistics). Fido2 is the WebAuthn library of the passkeys (AUTH-17, CODE-03); its own dependencies (NSec and
        // libsodium for the signatures, pinned in Directory.Packages.props) come with it and are not references of ours
        string[] allowed = ["Npgsql", "Konscious.Security.Cryptography.Argon2", "Microsoft.IdentityModel.JsonWebTokens", "Fido2", "DuckDB.NET.Data", "DuckDB.NET.Data.Full", "NetVips", "NetVips.Native", .. OcrPackages];
        string[] baseUses = ["Npgsql", "Konscious.Security.Cryptography.Argon2", "Microsoft.IdentityModel.JsonWebTokens", "Fido2", "NetVips", "NetVips.Native", .. OcrPackages];
        var used = Files(["src", "samples"], "*.csproj").SelectMany(f => Regex.Matches(File.ReadAllText(f), "<PackageReference Include=\"([^\"]+)\"").Select(m => m.Groups[1].Value)).Distinct().ToArray();
        Assert.Empty(used.Except(allowed));
        Assert.Equal(baseUses.Order(), used.Order());
    }

    [Fact]
    public void No_code_asks_the_system_clock_directly() =>
        None(Code(), @"\bDateTime(Offset)?\.(Now|UtcNow|Today)\b", "the time comes from a TimeProvider (CODE-05)");

    [Fact]
    public void The_browser_side_has_no_build_step_and_no_foreign_origin()
    {
        // src holds the scripts and styles of the server pages (Base.Ui/Components): plain modules and plain CSS, served as written
        var all = Files(["samples", "src"], "*").ToArray();
        Assert.DoesNotContain(all, f => Path.GetFileName(f) is "package.json" or "package-lock.json" or "tsconfig.json" or "vite.config.js" or "webpack.config.js");
        Assert.DoesNotContain(all, f => Path.GetExtension(f) is ".ts" or ".tsx" or ".jsx" or ".scss" or ".less");
        // the only address a page may name is the XML namespace of SVG, which is a name, not a request
        var web = all.Where(f => Path.GetExtension(f) is ".js" or ".css" or ".html" or ".webmanifest" or ".svg");
        var foreign = web.SelectMany(f => Regex.Matches(File.ReadAllText(f), @"(https?:)?//[A-Za-z0-9.-]+\.[A-Za-z]{2,}[^\s'""`)]*").Select(m => (File: Rel(f), Url: m.Value)))
            .Where(x => !x.Url.StartsWith("http://www.w3.org/", StringComparison.Ordinal) && !x.File.EndsWith("Kit/demo.html", StringComparison.Ordinal)).Select(x => $"{x.File}: {x.Url}").ToArray();
        Assert.True(foreign.Length == 0, "addresses of other servers in the browser side:\n" + string.Join("\n", foreign));
    }

    // ---- SEC ----

    [Fact]
    public void Pages_have_no_inline_script_style_or_handlers()
    {
        // the pages are written by the Html writer, which cannot make a style attribute or a handler at all (Attr, HtmlWriterTests), and the door's pages are read for it (DoorPageTests); the sources hold no HTML page
        Assert.DoesNotContain(Files(["samples", "src"], "*.html"), f => Rel(f) != "src/Base.Ui/Kit/demo.html");     // the one page is the kit's static demo of the catalogue (KitDemoTests): markup only, no inline script, style or handler
        // and scripts do not write style or handler attributes either (setting el.style.x from script is fine, the policy allows it)
        None(Scripts(), @"setAttribute\(\s*['""](style|on[a-z]+)['""]", "style or handler attribute set from script (SEC-02)");
        None(Scripts(), @"[{,]\s*style:\s*['""`]", "style given as an attribute to h() (SEC-02)");
    }

    [Fact]
    public void Markup_is_parsed_in_one_place_only()
    {
        None(Scripts(), @"insertAdjacentHTML|document\.write|\beval\(|new Function\(|\.outerHTML\s*=", "markup or code made from text (SEC-05)");
        var writes = Scripts().SelectMany(f => File.ReadLines(f).Where(l => Regex.IsMatch(l, @"\.innerHTML\s*=")).Select(_ => Rel(f))).ToArray();
        // the one function fragment() of the scripted parts, which only ever gets a fragment the own server wrote (SEC-05; the one function of 0.x that parsed icons is gone with the kit)
        Assert.Equal(["src/Base.Ui/Components/Script/dom.js"], writes.Order(StringComparer.Ordinal).ToArray());
    }

    private static IEnumerable<string> PartScripts() => Files(["src"], "*.js").Where(f => Rel(f) is not ("src/Base.Ui/Kit/kit.js" or "src/Base.Ui/Kit/dock.js"));     // kit.js and dock.js (decision 475) are the kit's own plain scripts: no custom element, no import (KitDemoTests)
    // the styles of the app and its pages; tokens.css and kit.css are the look itself (the colours and the classes of every component), moved here unchanged from ui/ (kit.css is generated from Base.Ui/Styles/)
    private static IEnumerable<string> PartStyles() => Files(["src"], "*.css").Where(f => Path.GetFileName(f) is not ("tokens.css" or "kit.css") && !f.Replace('\\', '/').Contains("/Base.Ui/Styles/"));    // Styles/ holds the sources of kit.css (Styles/kit.parts)

    [Fact]
    public void The_scripts_of_the_server_pages_are_custom_elements_without_shadow_dom_that_import_only_files_beside_them()
    {
        var scripts = PartScripts().ToArray();
        Assert.True(scripts.Length >= 5, "the scripted parts are not found");
        foreach (var file in scripts.Where(f => Path.GetFileName(f) is not ("dom.js" or "pwa.js" or "stream.js" or "stream-plan.js" or "Dock.js" or "menu-at.js" or "DeskOpenFilter.js" or "DialogHost.js" or "DialogUrl.js" or "SettingsLayout.js" or "ChartStack.js" or "SwapPlan.js" or "FilterBar.js" or "terminal-screen.js")))
        {
            var text = File.ReadAllText(file);
            Assert.Matches(@"customElements\.define\('b-[a-z]+', ", text);              // a part is a custom element: the browser starts and stops it (design 5.2)
            Assert.Contains("extends HTMLElement", text);
        }
        // the one exception, named here (step 6a): the module that registers the worker of an installable app is no part of a page; it only registers /sw.js (decision 742: no "new version" offer, no reload)
        var pwa = File.ReadAllText(scripts.Single(f => Path.GetFileName(f) == "pwa.js"));
        Assert.Contains("register('/sw.js')", pwa);
        Assert.DoesNotMatch(@"skip-waiting|postMessage|location\.reload|createElement|dataset", pwa);
        None(scripts, @"attachShadow", "shadow DOM: a part wraps working markup (CODE-06)");
        None(scripts, @"\bimport\s*\(|import\s[^;]*from\s+['""](?!\./)|\brequire\(|\bimportScripts\(", "an import of anything but a file beside it (CODE-06: no package, no other server)");
        None(scripts, @"\b(alert|confirm|prompt)\s*\(|\.showModal\(", "a browser dialog (DIALOG-01)", except: f => f.EndsWith("DialogHost.js", StringComparison.Ordinal));
        None(scripts, @"\b(XMLHttpRequest|WebSocket|sendBeacon)\b", "a transport the parts do not use (D1: no form sent by script)");
        // the one live transport (step 7b): the live feed follows a server-sent event stream of this server, which only ever sends to the page
        // and only stream.js opens it (one connection per address for the feed and the regions of a page); it takes this origin only
        Assert.Equal(["src/Base.Ui/Components/Script/stream.js"], scripts.Where(f => File.ReadAllText(f).Contains("EventSource")).Select(Rel).ToArray());
        Assert.Contains("url.origin !== location.origin", Repo.Read("src", "Base.Ui", "Components", "Script", "stream.js"));
        // a script sends nothing: the fetches are the loader of a deferred part and of the earlier days of a day list (step 7b), which ask this origin only, with a get
        // and, from the release candidate of 1.0, the report of the device's zone (Zone.js), the one script that posts: the address and the session's token the server wrote into the element, to this origin, in the background, once per tab and zone
        // and, from 2.0 (decision 390), the layout of the windows (Desk.js): the debounced post of the desk's own address (data-save, POST /api/desk) with the header X-Base, from the page of the desktop
        // and, from 2.0 (decision 392), the folders of the app grid (Grid.js): the debounced post of the desk's own address (data-save, POST /api/desk) with the header X-Base, only the kinds folders and order, from the page of the desktop
        // and, from 2.0 (decision 469), the home screen of a phone (Home.js): the post of the desk's own address (data-save, POST /api/desk) with the header X-Base, only the kinds home and folder, from the page of the desktop
        // and, from 2.0.1 (decision 554), the folder made by dragging a wall icon onto another (DeskIcons.js): the post of the desk's own address (data-save, POST /api/desk) with the header X-Base, only the kind folder, from the page of the desktop
        // and, from 2.0 (decision 402), the order of the widget tiles (Widgets.js): the debounced post of the desk's own address (data-save, POST /api/desk) with the header X-Base, only the kind widgets, from the page of the desktop
        // and, from 2.0 (decision 398), the live search of the desk (Search.js): a get of the part /desk/search/results with the header X-Base-Part and the typed words, put in by the one fragment()
        // and, from 2.0, the passkey ceremony (Passkey.js, AUTH-17): it posts to the six doors of the passkeys of this origin with the header X-Base, because the browser's WebAuthn API is script
        // and, from 2.0 (decision 421), the side panel of a table (Table.js): a get of the row's own panel part (data-panel, this origin only) with the header X-Base-Part, put in by the one fragment()
        // and, from 2.0.1 (the data selector of a chart, Chart.js): a get of the selector link's own address (this origin only, same-origin credentials), the chart of the answer put in place of the old one
        // and, from 2.0.1 (decision 731), the form that posts in the background and swaps named parts (Swap.js): the form's own body with its token, to this origin, the answer read as a page (never a second post)
        // and, from 2.0.1 (decision 785), the panel of a job with steps (JobPanel.js): a get of the app's own poll part of this origin, from its last seq, again after a gap
        // and, from 2.0.1 (decision 841), the live terminal (LiveTerminal.js): the open, output, input, size and close addresses the app wrote into the element (paths of this server, checked again), with the header X-Base
        // and, from 2.0 (decision 403), the switch of the phone push (Push.js): it posts to the three doors of the push of this origin with the header X-Base, because the browser's PushManager is script
        Assert.Equal(["src/Base.Ui/Components/AppGrid/Grid.js", "src/Base.Ui/Components/Chart/Chart.js", "src/Base.Ui/Components/DayList/DayList.js", "src/Base.Ui/Components/Deferred/Deferred.js", "src/Base.Ui/Components/DeskFrame/Desk.js", "src/Base.Ui/Components/DeskFrame/DeskIcons.js", "src/Base.Ui/Components/DeskFrame/Widgets.js", "src/Base.Ui/Components/DeskSearch/Search.js", "src/Base.Ui/Components/DialogHost/DialogHost.js", "src/Base.Ui/Components/JobPanel/JobPanel.js", "src/Base.Ui/Components/Launcher/Home.js", "src/Base.Ui/Components/LiveRegion/LiveRegion.js", "src/Base.Ui/Components/LiveTerminal/LiveTerminal.js", "src/Base.Ui/Components/Notify/Notify.js", "src/Base.Ui/Components/Pager/Pager.js", "src/Base.Ui/Components/Passkey/Passkey.js", "src/Base.Ui/Components/Push/Push.js", "src/Base.Ui/Components/Swap/Swap.js", "src/Base.Ui/Components/Table/Table.js", "src/Base.Ui/Components/WakeAsk/WakeAsk.js", "src/Base.Ui/Components/Zone/Zone.js"], scripts.Where(f => File.ReadAllText(f).Contains("fetch(")).Select(Rel).Order(StringComparer.Ordinal).ToArray());
        // and, from 2.0 (decision 483), the dialog over the page (DialogHost.js): a get of a dialog page and the post of its form, this origin only (DialogUrl.js), with the headers X-Base and X-Base-Dialog; only the card is taken from the answer
        // and, from 2.0.1 (decision 734), the progress of a wake (WakeAsk.js): a get of the status address the server wrote into the element (a path of this server) every 3 seconds while the dialog is open; it writes text only
        var pushScript = Repo.Read("src", "Base.Ui", "Components", "Push", "Push.js");
        Assert.Contains("this.dataset", pushScript);                                                    // the doors and the words are what the server wrote into the element
        Assert.Contains("credentials: 'same-origin'", pushScript);
        Assert.Contains("'X-Base': '1'", pushScript);                                                   // SEC-04: the header of a script, with the own origin the browser sends
        Assert.DoesNotMatch(@"document\.cookie|localStorage|sessionStorage|XMLHttpRequest|sendBeacon|innerHTML", pushScript);
        Assert.DoesNotMatch(@"https?://", pushScript);                                                  // no address of its own: it asks the doors the server wrote into the element, and the push service is the browser's
        var passkeyScript = Repo.Read("src", "Base.Ui", "Components", "Passkey", "Passkey.js");
        Assert.Contains("this.dataset", passkeyScript);                                                 // the doors and the words are what the server wrote into the element
        Assert.Contains("credentials: 'same-origin'", passkeyScript);
        Assert.Contains("'X-Base': '1'", passkeyScript);                                                // SEC-04: the header of a script, with the own origin the browser sends
        Assert.DoesNotMatch(@"document\.cookie|localStorage|sessionStorage|XMLHttpRequest|sendBeacon|innerHTML", passkeyScript);
        var zoneScript = Repo.Read("src", "Base.Ui", "Components", "Zone", "Zone.js");
        Assert.Contains("this.dataset", zoneScript);                                                    // the address, the field and the token are what the server wrote into the element, never the script's own
        Assert.Contains("credentials: 'same-origin'", zoneScript);
        Assert.DoesNotMatch(@"document\.cookie|localStorage|XMLHttpRequest|sendBeacon", zoneScript);   // no cookie, nothing kept beyond the tab
        foreach (var loader in new[] { "Deferred", "DayList", "LiveRegion" })
        {
            Assert.Contains("address.origin !== location.origin", Repo.Read("src", "Base.Ui", "Components", loader, loader + ".js"));
            Assert.DoesNotContain("method:", Repo.Read("src", "Base.Ui", "Components", loader, loader + ".js"));              // a get
        }
        // every word a person reads comes from the server (I18N-01): no text, placeholder or label written as a literal in a script
        None(scripts, @"\b(text|placeholder|title|textContent|innerText)['""]?\s*[:=]\s*['""`][A-Za-z]|'aria-label'\s*:\s*['""`][A-Za-z]", "a text for people written in a script (I18N-01: use a data- attribute the server writes)");
        // no inline style or handler made by script either (the CSSOM, as in 0.x, is fine)
        None(scripts, @"\.(innerText|outerHTML)\s*=|\.on[a-z]+\s*=\s*[^=]", "a handler property or markup set from script");
    }

    [Fact]
    public void The_styles_of_the_server_pages_use_the_tokens_import_nothing_and_every_file_a_part_names_exists()
    {
        const string literal = @"#[0-9a-fA-F]{3,8}\b|\b(rgb|rgba|hsl|hsla|oklch|oklab|lab|lch|hwb)\(";
        foreach (var css in PartStyles())
        {
            var text = Regex.Replace(File.ReadAllText(css), @"/\*.*?\*/", "", RegexOptions.Singleline);
            Assert.DoesNotMatch(literal, text);                                              // colour values live in tokens.css (COLOR-01)
            Assert.DoesNotMatch(@"@import|url\(", text);                                    // an import loads one file after another (design 5.2); no address in a style
        }
        // a part names its file as "c/Name.css" or "c/Name.js": it is a file beside a component (or a file of the base), or the build would stop at the head
        var present = Files(["src"], "*").Select(Path.GetFileName).ToHashSet();
        foreach (var code in Files(["src", "samples"], "*.cs"))
            foreach (Match m in Regex.Matches(File.ReadAllText(code), @"\.Use\(""(?<f>[^""]+)""\)"))
            {
                var file = m.Groups["f"].Value;
                if (file.StartsWith("c/", StringComparison.Ordinal)) Assert.Contains(file[2..], present);
            }
    }

    [Fact]
    public void Nothing_private_is_in_the_repository()
    {
        var files = Directory.EnumerateFiles(Repo.Root, "*", SearchOption.AllDirectories)
            .Where(f => !Regex.IsMatch(Rel(f), @"(^|/)(\.git|\.claude|bin|obj|data|node_modules|TestResults|shots)/") && Rel(f) != ".git" /* in a worktree .git is a file that names the local folder */ && new FileInfo(f).Length < 2_000_000).ToArray();
        Assert.DoesNotContain(files, f => Path.GetFileName(f) is ".env" or "secret.key" || Path.GetExtension(f) is ".pem" or ".pfx" or ".key");
        var findings = new List<string>();
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            var rel = Rel(file);
            // a picture is read as the texts it carries (metadata, comments): runs of at least 12 printable characters; its pixels are no text,
            // and a few random bytes can look like a mail address (a screenshot of the user test, 12 December)
            if (Path.GetExtension(file).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".ico")
                text = string.Join('\n', Regex.Matches(Encoding.Latin1.GetString(File.ReadAllBytes(file)), @"[\x20-\x7e]{12,}").Select(m => m.Value));
            // the drawing of a flag is numbers (paths, points, matrices) that can look like an address; only its other text is read (FlagTests checks the file itself)
            if (rel.StartsWith("src/Base.Ui/Kit/flags/", StringComparison.Ordinal) && rel.EndsWith(".svg", StringComparison.Ordinal))
                text = Regex.Replace(text, @"\s[\w:.-]+=""[-\d\s.,eE+#a-zA-Z()%]*""", m => Regex.IsMatch(m.Value, @"\s(d|points|transform|gradientTransform|viewBox|x|y|x1|y1|x2|y2|cx|cy|r|rx|ry|fx|fy|width|height|offset|stroke-width|stroke-dasharray|stroke-miterlimit|font-size|opacity|fill-opacity|stroke-opacity|stop-opacity)=") ? "" : m.Value);
            // a version of four numbers (a package) is no address
            if (rel is "Directory.Packages.props" or "build/Packages.props") text = Regex.Replace(text, @"Version=""[\d.]+""", "");
            // addresses: only loopback, "any", the documentation ranges (RFC 5737) and the private networks as such
            foreach (Match m in Regex.Matches(text, @"(?<![\d.])(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})(?![\d.])"))
            {
                var ip = m.Value;
                var ok = ip.StartsWith("127.", StringComparison.Ordinal) || ip.StartsWith("192.0.2.", StringComparison.Ordinal) || ip.StartsWith("198.51.100.", StringComparison.Ordinal)
                      || ip.StartsWith("203.0.113.", StringComparison.Ordinal) || ip is "0.0.0.0" or "10.0.0.0" or "10.0.0.1" or "172.16.0.0" or "192.168.0.0";
                if (!ok) findings.Add($"{rel}: address {ip}");
            }
            if (rel != "tests/Base.Tests/RuleFileTests.cs")
            {
                if (Regex.IsMatch(text, @"(?<![\w/.-])/home/[a-z][a-z0-9_-]+|(?<![\w/.-])/Users/[A-Za-z]|[A-Z]:\\Users\\")) findings.Add($"{rel}: a personal path");
                if (Regex.IsMatch(text, @"PRIVATE KEY-----|ghp_[A-Za-z0-9]{20}|github_pat_[A-Za-z0-9_]{20}|AKIA[0-9A-Z]{16}|xox[bp]-[0-9A-Za-z-]{10}")) findings.Add($"{rel}: looks like a key or token");
            }
            foreach (Match m in Regex.Matches(text, @"[A-Za-z0-9._+-]+@[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+"))
                if (!Regex.IsMatch(m.Value, @"@([a-z0-9.-]*example\.(com|org|net)|[a-z0-9.-]+\.example|[a-z0-9.-]+\.test)$") && m.Value != "noreply@anthropic.com" && !Regex.IsMatch(m.Value, @"@[0-9a-f]{40}$"))
                    findings.Add($"{rel}: mail address {m.Value}");
        }
        // in code (not in the prose of docs/) a named server is only this machine, an example name, or the namespace of SVG
        // (the licence texts of the bundled fonts name their official sources: that is their content, not ours)
        foreach (var file in Files(["src", "samples", "scripts", "tools", "templates", "tests", ".github"], "*").Where(f => !Rel(f).StartsWith("src/Base.Ui/Kit/fonts/", StringComparison.Ordinal)))
            foreach (Match m in Regex.Matches(File.ReadAllText(file), @"https?://([A-Za-z0-9.-]+)"))
            {
                var host = m.Groups[1].Value;
                if (host is "localhost" or "127.0.0.1" or "www.w3.org" or "aka.ms" or "goo.gl" or "schemas.openid.net" || host.EndsWith(".example", StringComparison.Ordinal) || host.EndsWith(".test", StringComparison.Ordinal) || host == "example.com" || host.EndsWith(".example.com", StringComparison.Ordinal)) continue;
                // the one config of Google's public OAuth endpoints (OutsideProviders.Google, decision 367): public addresses of a service, not private ones, and in this one file only
                if ((host is "accounts.google.com" or "oauth2.googleapis.com" or "www.googleapis.com") && Rel(file) == "src/Base.Web/Outside/OutsideProvider.cs") continue;
                // and the links of the guide page to Google's public console (the scope prefix and the console), with the test that looks for them
                if (host == "console.cloud.google.com" && Rel(file) is "src/Base.Web/Pages/OutsideGuidePages.cs" or "tests/Base.Tests/OutsideGuideTests.cs") continue;
                if (host == "www.googleapis.com" && Rel(file) == "tests/Base.Tests/OutsideGuideTests.cs") continue;
                findings.Add($"{Rel(file)}: server name {host}");
            }
        Assert.True(findings.Count == 0, "possibly private (SEC-06):\n" + string.Join("\n", findings.Distinct().Take(30)));
    }

    // ---- OPS ----

    [Fact]
    public void The_compose_file_has_one_app_one_database_one_volume_and_no_variables()
    {
        // OPS-01, OPS-02 (minimal since 0.4.3): two services, two volumes, only the plain keys; the rest is in the image
        var compose = Repo.Read("templates", "app", "docker-compose.yml");        // the Compose file and the Dockerfile of every new app (decision 247)
        var code = string.Join('\n', compose.Split('\n').Select(l => Regex.Replace(l, @"\s+#.*$", "")).Where(l => !l.TrimStart().StartsWith('#')));
        Assert.DoesNotMatch(@"\$\{|\$[A-Za-z_(]", code);                                  // no variables, no interpolation
        Assert.DoesNotContain("env_file", code);
        Assert.DoesNotMatch(@"(?m)^\s+(security_opt|cap_drop|cap_add|read_only|tmpfs|healthcheck|user|entrypoint|command):", code);   // what the container needs is in the image

        var services = Regex.Matches(Regex.Match(code, @"(?s)^services:\n(.*?)^volumes:", RegexOptions.Multiline).Groups[1].Value, @"^  ([a-z0-9_-]+):\s*$", RegexOptions.Multiline).Select(m => m.Groups[1].Value).ToArray();
        Assert.Equal(["app", "db"], services);                                             // one app, one PostgreSQL, no init container
        var allowed = new[] { "build", "image", "restart", "ports", "environment", "volumes", "networks", "depends_on" };
        foreach (Match key in Regex.Matches(code, @"(?m)^    ([a-z_]+):"))
            Assert.Contains(key.Groups[1].Value, allowed);
        var volumes = Regex.Matches(Regex.Match(code, @"(?s)^volumes:\n(.*)$", RegexOptions.Multiline).Groups[1].Value, @"^  ([a-z0-9_-]+):", RegexOptions.Multiline).Select(m => m.Groups[1].Value).ToArray();
        Assert.Equal(["data", "db"], volumes);
        Assert.DoesNotMatch(@"(?m)^\s+- (\.|/|~)[^:\n]*:/", code);                         // no folder of the host is mounted

        var app = Regex.Match(code, @"(?s)^  app:\n(.*?)^  db:", RegexOptions.Multiline).Groups[1].Value;
        var db = Regex.Match(code, @"(?s)^  db:\n(.*?)^volumes:", RegexOptions.Multiline).Groups[1].Value;
        Assert.Matches(@"ports:\s*\n\s*- ""127\.0\.0\.1:\d+:8080""", app);                 // only this machine reaches the port
        Assert.DoesNotMatch(@"(?m)^\s+ports:", db);                                       // the database is not published: that is why its password may stand here
        Assert.Matches(@"POSTGRES_PASSWORD: \S+", db);
        // truly minimal (0.4.12, the owner): the app sets nothing (it finds the service db by itself), the database only the password its image needs
        Assert.DoesNotMatch(@"(?m)^\s+environment:", app);
        Assert.Equal(["POSTGRES_PASSWORD"], Regex.Matches(db, @"(?m)^      ([A-Z_]+):").Select(m => m.Groups[1].Value).ToArray());

        var dockerfile = Repo.Read("templates", "app", "Dockerfile");
        Assert.Contains("USER $APP_UID", dockerfile);                                      // not root
        // the container asks /api/health itself (OPS-04), with bash over /dev/tcp: no runtime is started for it (0.4.7)
        Assert.Matches(@"(?m)^HEALTHCHECK .*CMD \[""bash"", ""-c"", "".*/dev/tcp/127\.0\.0\.1/8080 .*GET /api/health .*= 200 \]""\]$", dockerfile);
        Assert.DoesNotMatch(@"(?m)^HEALTHCHECK .*""dotnet""", dockerfile);
        Assert.Single(Regex.Matches(dockerfile, @"(?m)^ENTRYPOINT"));
    }

    [Fact]
    public void Only_the_documented_environment_settings_exist()
    {
        string[] allowed = ["BASE_DB", "BASE_DB_PASSWORD_FILE", "BASE_DATA", "BASE_SECRET_KEY", "BASE_SETUP_CODE", "BASE_OUTSIDE_STANDIN", "BASE_PROXY_TRUSTED", "ASPNETCORE_HTTP_PORTS"];
        var used = Code().SelectMany(f => Regex.Matches(File.ReadAllText(f), @"(?:cfg|Configuration|configuration)\[""([^""]+)""\]|GetEnvironmentVariable\(""([^""]+)""\)")
            .Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)).Distinct().ToArray();
        Assert.Empty(used.Except(allowed));
        Assert.Contains("BASE_DB", used);
        // and each of them is named in the rule, so nobody has to read the code to find them
        var rule = Repo.Read("docs", "RULES.md");
        Assert.All(allowed.Where(a => a.StartsWith("BASE_", StringComparison.Ordinal)), a => Assert.Contains($"`{a}`", rule));
    }

    [Fact]
    public void The_version_is_semver_and_has_a_changelog_entry()
    {
        var version = Repo.Read("VERSION").Trim();
        Assert.Matches(@"^\d+\.\d+\.\d+(-[a-z]+\.\d+)?$", version);
        Assert.Matches($@"(?m)^## {Regex.Escape(version)}\b", Repo.Read("CHANGELOG.md"));
        Assert.DoesNotContain("<Version>", Regex.Replace(Repo.Read("Directory.Build.props"), @"<Version>\$\(\[System\.IO\.File\][^<]+</Version>", ""));     // the number stands in VERSION only
    }

    [Fact]
    public void Actions_are_pinned_by_commit()
    {
        var workflows = Files([".github", "templates"], "*.yml").Where(f => Path.GetFileName(f) is not ("dependabot.yml" or "docker-compose.yml")).ToArray();     // the Dependabot settings and the Compose file of a new app are not workflows (OPS-07)
        Assert.NotEmpty(workflows);
        foreach (var file in workflows)
        {
            var text = File.ReadAllText(file);
            var uses = Regex.Matches(text, @"uses:\s*(\S+)").Select(m => m.Groups[1].Value).ToArray();
            Assert.NotEmpty(uses);
            Assert.All(uses, u => Assert.Matches(@"^[\w.-]+/[\w./-]+@[0-9a-f]{40}$", u));
            Assert.Matches(@"(?m)^permissions:\s*\n\s+contents: read\s*$", text);
        }
    }

    [Fact]
    public void Dependabot_asks_monthly_in_one_pull_request_per_kind_without_major_versions()
    {
        // the base and the file new-app.sh writes into every app (OPS-07, the owner's choice of 2026-11-30)
        foreach (var text in new[] { Repo.Read(".github", "dependabot.yml"), Repo.Read("templates", "app", "dependabot.yml") })
        {
            var kinds = Regex.Split(text, @"(?m)^  - package-ecosystem:\s*").Skip(1).ToArray();
            Assert.Equal(["nuget", "github-actions", "docker"], kinds.Select(k => k.Split('\n')[0].Trim()));
            Assert.All(kinds, k =>
            {
                Assert.Matches(@"interval:\s*monthly", k);
                Assert.Matches(@"update-types:\s*\[""version-update:semver-major""\]", k);
                Assert.Matches(@"groups:\s*\n\s+\w+:\s*\n\s+patterns:\s*\[""\*""\]", k);
            });
        }
        Assert.Contains("templates/app/dependabot.yml\" \"$target/.github/dependabot.yml\"", Repo.Read("scripts", "new-app.sh"));
    }

    [Fact]
    public void Icons_come_in_one_pack_per_page_and_brands_only_with_their_licence()
    {
        // the pack is named once, by the app (BaseAppOptions.IconPack), and an unknown pack stops the start, so a page never mixes packs
        Assert.Contains("options.IconPack is not (\"outline\" or \"filled\")", Repo.Read("src", "Base.Web", "BaseApp.cs"));
        // the catalogue is the one page that shows both: only it draws an icon in a pack of its own choice
        None(Code(), @"\bFilled\s*=\s*(true|false)", "an icon drawn in a pack other than the app's outside the catalogue (KIT-01)", f => f.StartsWith("src/Base.Web/Catalogue/", StringComparison.Ordinal));
        // the brands are three, each only in the sprite as one symbol, and the owner of the paths and the licence are in THIRD-PARTY.md
        Assert.Equal(["brand-github", "brand-instagram", "brand-whatsapp"], IconBrands().Order(StringComparer.Ordinal).ToArray());
        var third = Repo.Read("THIRD-PARTY.md");
        Assert.Contains("brand logos", third);
        Assert.Contains("CC0", third);
        Assert.All(new[] { "WhatsApp", "Instagram", "GitHub" }, n => Assert.Contains(n, third));
        // no SVG pasted into the catalogue by hand: its icons come from the sprite
        Assert.DoesNotMatch(@"(?i)class=""[^""]*\bicon\b[^""]*""[^>]*>\s*<path[^>]*fill=", string.Concat(Files(["src/Base.Web/Catalogue"], "*.cs").Select(File.ReadAllText)));
    }

    private static string[] IconBrands() => [.. Regex.Matches(Repo.Read("src", "Base.Ui", "Kit", "icons.svg"), @"<symbol id=""(brand-[a-z]+)""").Select(m => m.Groups[1].Value)];

    // ---- DIALOG, COLOR ----

    [Fact]
    public void No_browser_dialogs_and_only_the_dialog_host_opens_a_modal()
    {
        None(Scripts(), @"(?<![\w.])(alert|confirm|prompt)\(|window\.(alert|confirm|prompt)\(", "a dialog of the browser (DIALOG-01)");
        // a dialog is a page first (the confirm page); the one script that opens a modal is DialogHost.js (decision 483), which fetches the page's card from the same origin; the blocking kind has its darker scrim in the look
        None(Scripts(), @"\.showModal\(", "a modal dialog opened by script other than the dialog host (DIALOG-01)", except: f => f.EndsWith("DialogHost.js", StringComparison.Ordinal));
        Assert.Matches(@"\.sheet\.blocking::backdrop\s*\{[^}]*var\(--scrim-block\)", Repo.KitCss());
    }

    [Fact]
    public void Dialogs_are_solid_and_close_when_the_page_changes()
    {
        var styles = Repo.KitCss();
        Assert.Matches(@"\.sheet\s*\{[^}]*background:\s*var\(--surface\)", styles);           // solid, never see-through
        Assert.DoesNotMatch(@"\.sheet\s*\{[^}]*(backdrop-filter|--glass)", styles);
        Assert.Matches(@"\.sheet-foot\s*\{", styles);                                          // the buttons stand outside the scrolling body
        // a dialog is a page of its own now, so it closes when the page changes: no script holds one open (the router of 0.x is gone)
        None(Scripts(), @"hashchange|closeDialogs", "a dialog held open by script", except: f => f.EndsWith("BottomSheet.js", StringComparison.Ordinal));       // the bottom sheet (decision 732) is shown by :target, never by script; its script only moves the focus when the address changes
    }

    [Fact]
    public void Selects_are_our_own_dropdown()
    {
        // a choice with search is the custom element over a real select: the roles and keys of a combobox are in its script
        var script = Repo.Read("src", "Base.Ui", "Components", "Dropdown", "Dropdown.js");
        foreach (var word in new[] { "combobox", "listbox", "option", "aria-activedescendant", "Escape", "Home", "ArrowDown" })
            Assert.Contains(word, script);
    }

    [Fact]
    public void The_phone_menu_is_one_floating_pill_of_all_places()
    {
        // SHELL-01 (Lavender crisp): ONE fixed box with every place, swiped sideways with no snapping, static edge fades, and nothing else (the page's actions stand in the top bar)
        var styles = Repo.KitCss();
        var dock = Repo.Read("src", "Base.Ui", "Components", "Dock", "Dock.css");           // the bar's whole look is in its own file (decision 862)
        Assert.Matches(@"\.pill \{[^}]*position:\s*fixed[^}]*max-width:\s*calc\(100vw - 24px\)[^}]*border-radius:\s*var\(--r-btn\)", dock);   // one fixed, round box (the look's button radius), never wider than the screen
        Assert.Matches(@"\.pill > a \{[^}]*flex:\s*none;\s*width:\s*50px", dock); Assert.Matches(@"\.pill \.tab \{[^}]*flex:\s*1 1 0;\s*min-width:\s*var\(--slot", dock);                       // the places share the row from 0, each at least --slot (Dock.js raises it to the name), every place is in the row
        var scroller = Regex.Match(dock, @"\.tabs-scroll\s*\{[^}]*\}").Value;
        Assert.DoesNotContain("scroll-snap", scroller);                                                    // a swipe is free
        Assert.Contains("mask-image", scroller);                                                           // the soft edges are static
        Assert.Matches(@"\.shell-main\s*\{[^}]*calc\(var\(--pill-h\)", styles);                          // the room under the page comes from the pill's height
        Assert.DoesNotMatch(@"\.shell-tabs\s*\{[^}]*(border-top|position:\s*fixed)", dock);              // the flat bar of 1.0 is gone
        var shell = Repo.Read("src", "Base.Ui", "Shell.cs");
        Assert.DoesNotContain("Take(5)", shell);                                                           // every place, not the first five
        Assert.DoesNotContain("pill-act", shell);                                                          // nothing of the page floats above the pill any more (decision of 2026-12-14): its actions stand in the top bar
        Assert.Contains("PopoverTarget", shell);                                                           // the "⋮" of the head is a popover: it opens without script
        var script = Repo.Read("src", "Base.Ui", "Components", "Dock", "Dock.js");
        Assert.True(script.Length < 2400, "the pill's script stays small (look 3D: it also sizes the slots and keys to the names, as the approved phone bar)");
        Assert.DoesNotContain("addEventListener", script);                                                 // it runs once at load and listens to nothing
    }

    [Fact]
    public void Every_step_of_the_look_has_its_rule_block_in_the_tokens_and_sets_only_tokens()
    {
        // COLOR-01: radius, density, elevation and font are named values; tokens.css has one block per value, keyed on the attribute the server writes on <html>
        var tokens = Repo.Read("src", "Base.Ui", "Kit", "tokens.css");
        foreach (var (name, values) in new (string, Enum[])[] { ("radius", [.. Enum.GetValues<Base.Ui.Radius>().Cast<Enum>()]), ("density", [.. Enum.GetValues<Base.Ui.Density>().Cast<Enum>()]),
                     ("elevation", [.. Enum.GetValues<Base.Ui.Elevation>().Cast<Enum>()]), ("font", [.. Enum.GetValues<Base.Ui.Font>().Cast<Enum>()]) })
            foreach (var value in values)
                Assert.Matches($@":root\[data-{name}=""{Base.Ui.Look.Word(value)}""\]", tokens);
        // a block sets variables only (no property, no line), and no colour value is written in one
        foreach (Match block in Regex.Matches(Regex.Replace(tokens, @"/\*.*?\*/", "", RegexOptions.Singleline), @":root\[data-(?:radius|density|elevation|font)=[^{]*\{([^}]*)\}"))
            foreach (var line in block.Groups[1].Value.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                Assert.StartsWith("--", line);
        // the person's density is a checked setting, and a phone keeps its targets (MOBILE-01)
        Assert.Matches(@"OneOf\(""density"", SettingScope\.Person, ""app"", ""compact"", ""normal"", ""airy""\)", Repo.Read("src", "Base.Web", "Settings", "SettingRules.cs"));
        Assert.Matches(@"pointer: coarse[^{]*\{[^}]*--row-h:\s*48px", tokens);
    }

    [Fact]
    public void The_fonts_are_bundled_and_nothing_is_asked_from_another_server()
    {
        // COLOR-01: Inter Tight is a woff2 file of the base, named in @font-face by a relative address; no stylesheet or page names another server for a font
        var tokens = Repo.Read("src", "Base.Ui", "Kit", "tokens.css");
        Assert.Matches(@"@font-face\s*\{[^}]*font-family:\s*""Inter Tight""[^}]*src:\s*url\(""fonts/InterTightVariable\.woff2""\)", tokens);
        Assert.Matches(@"@font-face\s*\{[^}]*font-family:\s*""Manrope""[^}]*src:\s*url\(""fonts/ManropeVariable\.woff2""\)", tokens);
        Assert.Matches(@"@font-face\s*\{[^}]*font-family:\s*""IBM Plex Sans""[^}]*src:\s*url\(""fonts/IBMPlexSansVariable\.woff2""\)", tokens);
        Assert.DoesNotContain("Space Grotesk", tokens);
        foreach (var name in new[] { "InterTightVariable.woff2", "ManropeVariable.woff2", "IBMPlexSansVariable.woff2" })
        {
            var bytes = File.ReadAllBytes(Path.Combine(Repo.Root, "src", "Base.Ui", "Kit", "fonts", name));
            Assert.Equal("wOF2", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
        }
        foreach (var licence in new[] { "InterTight-OFL.txt", "Manrope-OFL.txt", "IBMPlexSans-OFL.txt" }) Assert.Contains("SIL OPEN FONT LICENSE", Repo.Read("src", "Base.Ui", "Kit", "fonts", licence));
        Assert.Contains("font-src 'self'", Base.Service.SecurityHeaders.Csp);
        foreach (var css in Files(["src", "samples", "templates"], "*.css")) Assert.DoesNotMatch(@"@import\s+url\(\s*[""']?https?:|fonts\.(googleapis|gstatic)", File.ReadAllText(css));
    }

    [Fact]
    public void The_look_has_motion_that_never_moves_a_card_and_respects_reduced_motion()
    {
        var styles = Repo.KitCss();
        Assert.DoesNotContain("@keyframes drift", styles);      // the page background stands still (decision 368)
        Assert.DoesNotMatch(@"(?m)^body::before[^\n]*animation:", styles);
        Assert.DoesNotMatch(@"\.(card|panel|tile)[^{]*:(hover|active)\s*\{[^}]*(transform|translate|rotate|scale)", styles);      // no lifting, moving or tilting of a card
    }

    [Fact]
    public void An_app_sets_its_colour_with_one_variable()
    {
        const string literal = @"#[0-9a-fA-F]{3,8}\b|\b(rgb|rgba|hsl|hsla|oklch|oklab|lab|lch|hwb)\(";
        foreach (var css in Files(["samples"], "*.css"))
        {
            var text = Regex.Replace(File.ReadAllText(css), @"/\*.*?\*/", "", RegexOptions.Singleline);
            // exactly one of the two: a colour (any CSS colour, the one place a colour value may stand) or a hue
            var colour = Regex.Matches(text, @"--accent-color:\s*[^;{}]+;");
            var hue = Regex.Matches(text, @"--accent-hue:\s*\d{1,3};");
            // the app's own stylesheet (app.css) sets the colour; the styles that sit beside a page (ItemsPage.css) set none and never redefine a token
            Assert.Equal(Path.GetFileName(css) == "app.css" ? 1 : 0, colour.Count + hue.Count);
            Assert.DoesNotMatch(literal, colour.Count == 1 ? text.Replace(colour[0].Value, "") : text);
            Assert.DoesNotMatch(@"--(?!accent-hue|accent-color|danger-hue)[a-z0-9-]+\s*:", text);        // an app does not redefine tokens (the red of faults may turn by its hue)
        }
        // in the base itself, colour values live in tokens.css; the styles only use the tokens (the white ground of the QR code is the one exception: a scanner needs it)
        var styles = Regex.Replace(Repo.KitCss(), @"/\*.*?\*/|url\(""data:[^""]*""\)", "", RegexOptions.Singleline);
        // the Family Design writes its shadows and overlays as expressions on the shadow colour (oklch(from var(--shc) ...)), on black or white with an alpha, and a few fixed neutrals (the dent of the slider knob, the knob's shadow): no hue of its own
        styles = Regex.Replace(styles, @"oklch\(from var\(--(?:shc|accent-base|danger)\)[^()]*\)|oklch\((?:1 0 0|0 0 0)(?: / [0-9.]+)?\)|oklch\(0\.9[0-9]* 0\.?0*[0-9]* 0\)|oklch\(0\.97[0-9]* 0\)|oklch\(0\.6 0\.2 27 / 0\.1\)|rgba\(255, 255, 255, [0-9.]+\)|rgba\(43, 37, 71, 0\.25\)|oklch\(from var\(--accent-base\) [^()]*(?:\([^()]*\)[^()]*)*\)", "");
        Assert.Equal(["#fff"], Regex.Matches(styles, literal).Select(m => m.Value));
        Assert.Matches(@"\.qr\s*\{[^}]*#fff", styles);
        // the colour reaches the tokens through one place: the person's own (0.5.1), else the app's
        Assert.Matches(@"--accent-base:\s*var\(--accent-person,\s*var\(--accent-color,\s*var\(--accent-from-hue\)\)\)", Repo.Read("src", "Base.Ui", "Kit", "tokens.css"));
        // the person's colour is a checked setting (#rrggbb only), applied before the first paint, and chosen on the settings card
        Assert.Contains("SettingRule.Colour(\"accent\", SettingScope.Person)", Repo.Read("src", "Base.Web", "Settings", "SettingRules.cs"));
        Assert.Contains("--accent-person", Repo.Read("src", "Base.Ui", "PageHost.cs"));          // the colour is a stylesheet of its own, linked before the first paint (/accent/rrggbb.css)
        Assert.Contains("new ColorChoice(", Repo.Read("src", "Base.Web", "Pages", "SettingsPages.cs"));
        None(Files(["samples"], "*.css"), @"--accent-person", "an app sets the person's colour (COLOR-01: it is the person's)");
    }

    [Fact]
    public void The_look_polish_holds_icons_stroke_states_and_the_one_band_on_a_phone()
    {
        // the owner's look direction of 14 Dec (decision 761): a stroke of 2 or more with round ends, no size change by state, one band under the top bar on a phone
        var styles = Repo.KitCss();
        Assert.Matches(@"\n\.icon \{[^}]*stroke-width:\s*2;[^}]*stroke-linecap:\s*round;[^}]*stroke-linejoin:\s*round", styles);
        Assert.DoesNotMatch(@"(^|\n)\.(icon|tab \.icon|btile \.icon)[^{]*\{[^}]*stroke-width:\s*1\.\d", styles);
        Assert.Contains(".btn:hover, a.chip:hover, button.chip:hover", styles);                // the closing layer takes the lift off (a transform sticks out of a clipped row)
        Assert.Matches(@"\.nav-item\[aria-current=""page""\][^{]*\{[^}]*font-weight:\s*560", styles);     // the same weight in every state
        Assert.Contains(".list-bar:not(:has(.list-bar-chips", styles);   // an empty toolbar is not drawn on a phone
        Assert.Contains(".top-filter", styles);
        var tokens = Repo.Read("src", "Base.Ui", "Kit", "tokens.css");
        Assert.Matches(@"--ok:\s*light-dark\(oklch\(0\.5\d 0\.1[5-9]", tokens);                       // a saturated green, no olive
        Assert.Matches(@"--bg:\s*light-dark\([^;]*oklch\(from var\(--accent-base\) 0\.1[0-3]", tokens);  // near-black page in dark
    }

    [Fact]
    public void Buttons_keep_their_shape_and_text_in_the_chrome_cannot_be_selected()
    {
        var styles = Repo.AllCss();
        Assert.DoesNotMatch(@"\.(btn|tile)[^{]*:active\s*\{[^}]*border-radius", styles);      // no change of shape when pressed
        Assert.DoesNotMatch(@"\.btn\s*\{[^}]*transition:[^;}]*border-radius", styles);
        Assert.Matches(@"\.btn \{[^}]*font-weight:\s*600", styles);                             // semibold
        Assert.Matches(@"\.btn\.sm\s*\{[^}]*min-height:\s*40px", styles);                   // the small button, with the 44 px target around it
        Assert.Matches(@":is\(\.sm, \.cmp, \.tbl\)::after\s*\{[^}]*inset:\s*-5px", styles);
        foreach (var sel in new[] { @"\.nav", @"\.tab", @"\.btn", @"\.chip", @"\.table th" }) Assert.Matches(@"(?m)^(?:[^{}\n]*,\s*)?" + sel + @"(?:[^{}\n]*,[^{}\n]*)?\s*\{[^}]*user-select:\s*none", styles);
        Assert.Contains("--hair", Repo.Read("src", "Base.Ui", "Kit", "tokens.css"));
        Assert.Matches(@"\.table td\s*\{[^}]*var\(--hair\)", styles);
    }

    [Fact]
    public void Every_scroller_has_a_position_and_the_page_never_scrolls_sideways()
    {
        // an absolutely placed child (a hidden input, a .sr-only label) is placed against its nearest positioned ancestor; when the scroller between
        // them has no position, the child escapes it and makes the whole page wider than the screen (caddy and todo, 0.5.0; docs/LESSONS.md, MOBILE-02)
        foreach (var file in new[] { "kit.css" })
        {
            var css = Regex.Replace(Repo.KitCss(), @"/\*.*?\*/", "", RegexOptions.Singleline);
            foreach (Match m in Regex.Matches(css, @"([^{}]+)\{([^{}]*)\}"))
                if (Regex.IsMatch(m.Groups[2].Value, @"overflow(-x)?:\s*(auto|scroll)\b"))
                    Assert.True(Regex.IsMatch(m.Groups[2].Value, @"(^|[;\s])position:\s*(relative|absolute|fixed|sticky)"), $"{file}: a scroller without a position: {m.Groups[1].Value.Trim()}");
        }
        var styles = Repo.KitCss();
        Assert.Matches(@"(?m)^html \{[^}]*overflow-x: clip;", styles); Assert.Matches(@"(?m)^body \{[^}]*overflow-x: clip;", styles);                                   // clip, not hidden: sticky bars keep working
        Assert.Matches(@"\.switch \{ position: relative;", styles);                                       // its hidden input stays inside it
    }

    // ---- I18N ----

    /// <summary>The texts of the base and of the start app as the server loads them (a key in one language only stops the load).</summary>
    private static IReadOnlyDictionary<string, Base.Ui.TextSet> LoadTexts() =>
        Base.Ui.Texts.Load(typeof(Base.Ui.Texts).Assembly, typeof(Base.Web.BaseApp).Assembly, typeof(StartApp.StartAppHost).Assembly);

    private static string Words(Base.Ui.TextSet set, string key) => System.Text.Encoding.UTF8.GetString(set.Get(key));

    [Fact]
    public void German_and_English_have_the_same_keys()
    {
        var texts = LoadTexts();
        var german = texts["de"];
        var english = texts["en"];
        Assert.True(german.Keys.Count() > 400, "the texts were not found");
        Assert.Empty(german.Keys.Except(english.Keys));
        Assert.Empty(english.Keys.Except(german.Keys));
        Assert.All(german.Keys, k => Assert.False(string.IsNullOrWhiteSpace(Words(german, k)), k));
        Assert.All(english.Keys, k => Assert.False(string.IsNullOrWhiteSpace(Words(english, k)), k));
        // the same placeholders in both languages
        foreach (var key in german.Keys)
            Assert.Equal(Regex.Matches(Words(german, key), @"\{\w+\}").Select(m => m.Value).Order(), Regex.Matches(Words(english, key), @"\{\w+\}").Select(m => m.Value).Order());
    }

    private static HashSet<string> AllKeys() => [.. LoadTexts()["de"].Keys];

    [Fact]
    public void Every_key_the_code_names_exists()
    {
        // 1.0: the words a person reads are written by the server from keys (I18N-01); every key a component or page names in its code is in the texts, so no page stops at a missing one
        var keys = AllKeys();
        var missing = new List<string>();
        var used = 0;
        foreach (var file in Code())
            foreach (Match m in Regex.Matches(File.ReadAllText(file), @"\bnew T\(""([a-z0-9][a-z0-9._-]*)""(?!\s*\+)|\bh\.T\(""([a-z0-9][a-z0-9._-]*)""(?!\s*\+)"))
            {
                var key = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                used++;
                if (!keys.Contains(key)) missing.Add($"{Rel(file)}: {key}");
            }
        Assert.True(used > 40, "the keys named in the code were not found");
        Assert.True(missing.Count == 0, "texts that are missing (I18N-01):\n" + string.Join("\n", missing.Distinct()));
        // the events of the account history are shown by their code
        var events = Code().SelectMany(f => Regex.Matches(File.ReadAllText(f), @"AuditAsync\([^,]+, ""([a-z_.]+)""").Select(m => m.Groups[1].Value)).Distinct().ToArray();
        Assert.True(events.Length >= 6);
        Assert.All(events, e => Assert.Contains("history." + e, keys));
    }

    [Fact]
    public void Every_error_code_of_the_server_has_a_text()
    {
        var keys = AllKeys();
        var codes = new HashSet<string>();
        foreach (var file in Code())
        {
            var text = File.ReadAllText(file);
            foreach (var pattern in new[]
            {
                @"Error\.(?:Invalid|Conflict|Forbidden|NotFound|Unauthorized)\(""([a-z_.]+)""",      // Error.Invalid("code", ...)
                @"new(?: Error)?\(\s*ErrorKind\.\w+,\s*""([a-z_.]+)""",                                // new Error(ErrorKind.X, "code", ...)
                @"\?\s*""([a-z_.]+)""\s*:\s*""([a-z_.]+)""\s*,",                                        // a choice between two codes
                @"string code = ""([a-z_.]+)""",                                                       // the defaults of Error.NotFound() and friends
                @"(?<!Head|Marked|Hidden)Field\(""\w+"",\s*""([a-z_.]+)""",                                           // Field("user", "code", ...); not new HeadField, MarkedField(name, labelKey, ...) or HiddenField(name, value)
                @"return ""(password\.[a-z_]+)""",                                                     // the password policy
            })
                foreach (Match m in Regex.Matches(text, pattern))
                    foreach (var g in m.Groups.Cast<Group>().Skip(1).Where(g => g.Success)) codes.Add(g.Value);
        }
        Assert.Superset(new HashSet<string> { "auth.failed", "auth.none", "too_many", "too_large", "input", "invalid", "not_found", "forbidden", "setup.code", "password.short", "totp.wrong", "request.refused" }, codes);   // the scan finds the codes there are
        // a code has its words as err.<code> (a notice or a card), as form.error.<code> (at its field), or it is one the error pages speak for by their status (error.<status>.title and .text, ErrorPageTests)
        string[] byStatus = ["auth.none", "forbidden", "not_found", "too_large", "request.refused", "setup.done"];
        var missing = codes.Where(c => !keys.Contains("err." + c) && !keys.Contains("form.error." + c) && !byStatus.Contains(c)).Order().ToArray();
        Assert.True(missing.Length == 0, "error codes without a text err.<code> or form.error.<code> (I18N-02):\n" + string.Join("\n", missing));
        // the codes of single fields
        var fieldCodes = Regex.Matches(Repo.Read("src", "Base.Core", "Validator.cs"), @"(\w+) = ""([a-z_]+)""").Select(m => m.Groups[2].Value).ToArray();
        Assert.Equal(5, fieldCodes.Length);
        Assert.All(fieldCodes, c => Assert.Contains("form.error." + c, keys));
    }

    // ---- KIT, MOBILE ----

    [Fact]
    public void Every_part_of_the_look_is_in_the_catalogue()
    {
        // 1.0: the catalogue is a page of C# examples, and CatalogueTests fails for a public component without an entry (KIT-02). What the files can still show: the look has no colour token that nothing uses,
        var tokens = Regex.Matches(Repo.Read("src", "Base.Ui", "Kit", "tokens.css"), @"^\s*--([a-z0-9-]+):\s*light-dark\(", RegexOptions.Multiline).Select(m => m.Groups[1].Value).ToArray();
        Assert.True(tokens.Length > 30);
        var styles = string.Concat(Files(["src"], "*.css").Where(f => Path.GetFileName(f) != "tokens.css").Select(File.ReadAllText));
        var unused = tokens.Where(t => !styles.Contains($"var(--{t}") && !Repo.Read("src", "Base.Ui", "Kit", "tokens.css").Replace($"--{t}:", "").Contains($"var(--{t}")).ToArray();
        Assert.True(unused.Length == 0, "colour tokens nothing uses: " + string.Join(", ", unused));
        // and the catalogue page names every kind of building block the look has classes for
        var catalogue = string.Concat(Files(["src/Base.Web/Catalogue"], "*.cs").Select(File.ReadAllText));
        Assert.True(Regex.Matches(catalogue, @"\[Example\(").Count >= 20);
    }

    [Fact]
    public void An_app_has_no_worker_list_of_its_own_and_the_page_names_the_manifest_and_the_icon()
    {
        // the worker (SEC-08) is made by the base (ContractPwaTests, PwaTests); the start app keeps no copy of it, of the manifest or of the icons, and its pages link the manifest and the icon
        foreach (var name in new[] { "sw.js", "manifest.webmanifest", "icon.svg", "icon-maskable.svg", "index.html" })
            Assert.Empty(Files(["samples"], name));
        var document = Repo.Read("src", "Base.Ui", "PageDocument.cs");
        Assert.Contains("manifest.webmanifest", document);
        Assert.Contains("apple-touch-icon", document);
    }

    // ---- TEST ----

    [Fact]
    public void An_app_carries_the_check_and_the_walkthrough_and_they_need_no_package()
    {
        // TEST-03, TEST-04: the tools travel inside the copy of the base, so every app has them after its sync
        Assert.Contains("cp -r \"$BASE_SRC/tools\" \"$dest/tools\"", Repo.Read("scripts", "lib.sh"));
        var check = Repo.Read("tools", "check.sh");
        Assert.Contains("echo \"check: green", check);                     // one answer in the last line, and the exit code with it
        Assert.Matches(@"echo ""check: red [^\n]+\n\s+exit 1", check);
        Assert.Contains("return 3", check);                                // a step that cannot run here is skipped and named, not failed
        // CODE-02: the walkthrough drives the browser with .NET alone; it references only the base's own module (for the one-time code, CODE-03)
        var walk = Repo.Read("tools", "walkthrough.cs");
        Assert.DoesNotContain("#:package", walk);
        Assert.Equal(["#:project ../src/Base.Accounts"], Regex.Matches(walk, @"^#:project .+$", RegexOptions.Multiline).Select(m => m.Value.Trim()));
        Assert.DoesNotMatch(@"HMACSHA1|new Random\(", walk);
        // the account of the walkthrough is made on this machine only, and nothing of it is written anywhere
        Assert.Contains("\"localhost\" or \"127.0.0.1\" or \"[::1]\"", walk);
        Assert.DoesNotMatch(@"(WriteLine|WriteAllText|Append)[^\n]*password", walk);
        // pictures stay outside the repository, and only the last run is kept (decision 476)
        var sh = Repo.Read("tools", "walkthrough.sh");
        Assert.Contains("${XDG_DATA_HOME:-$HOME/.local/share}/base-walkthrough", sh);
        Assert.Contains("tail -n +2", sh);
        Assert.Contains("docker rm -f -v", sh);                            // the throwaway database goes with its container
        // the throwaway databases keep their data in memory and are marked, so nothing is left on the disk (decision 476 (4))
        var probe = Repo.Read("tools", "probe-db.sh");
        Assert.Contains("--tmpfs $v", probe);
        Assert.Contains("--label base.probe=$kind --label base.probe.pid=$$", probe);
        Assert.Contains("docker rm -fv", probe);
        foreach (var user in new[] { sh, check, Repo.Read("scripts", "test.sh"), Repo.Read("scripts", "test-new-app.sh"), Repo.Read("scripts", "measure.sh") })
            Assert.Contains("probe_sweep; probe=\"$(probe_args ", user);
    }

    // ---- DOC ----

    [Fact]
    public void The_readme_of_a_new_app_is_a_product_page()
    {
        // DOC-01 to DOC-03: the README that new-app.sh writes says what the app is and does, how to install it and where the rest is, in this order,
        // and has no part of a work log; what a developer needs is its own file (docs/DEVELOPMENT.md), which new-app.sh writes too
        var readme = Repo.Read("templates", "app", "README.md");
        var heads = Regex.Matches(readme, @"^#+ +(.+)$", RegexOptions.Multiline).Select(m => m.Groups[1].Value.Trim()).ToArray();
        Assert.Equal(["{{TITLE}}", "What it does", "Install", "More"], heads);
        Assert.Matches(@"^# \{\{TITLE\}\}\n\n\{\{TITLE\}\} is [^\n]+\.\n", readme);                        // the name and one sentence
        var points = Regex.Matches(readme.Split("## What it does")[1].Split("## Install")[0], @"^- ", RegexOptions.Multiline).Count;
        Assert.InRange(points, 3, 7);
        var install = readme.Split("## Install")[1].Split("## More")[0];
        Assert.Contains("docker compose up -d", install);
        Assert.Contains("setup code", install);
        Assert.Contains("**Update:**", install);
        Assert.Contains("**Backup:**", install);
        Assert.DoesNotMatch(@"(?im)^#+ +(state|status|plan|roadmap|phases?|structure|map|decisions|notes|todo)\b", readme);
        Assert.DoesNotMatch(@"[äöüÄÖÜß]", readme);                                                          // English
        Assert.True(readme.Split('\n').Length <= 150);
        // every link of the README points to a file a new app has
        string[] made = ["docs/DEVELOPMENT.md", "CHANGELOG.md", "base/RULES.md"];
        var links = Regex.Matches(readme, @"\]\(([^)\s#]+)").Select(m => m.Groups[1].Value).ToArray();
        Assert.NotEmpty(links);
        Assert.All(links, l => Assert.Contains(l, made));
        var newApp = Repo.Read("scripts", "new-app.sh");
        Assert.Contains("templates/app/DEVELOPMENT.md\" \"$target/docs/DEVELOPMENT.md\"", newApp);
        Assert.Contains("templates/app/CHANGELOG.md\" \"$target/CHANGELOG.md\"", newApp);
        Assert.Contains("DOC-01", Repo.Read("templates", "CLAUDE.app.md"));
    }

    [Fact]
    public void The_one_piece_of_cryptography_we_wrote_is_web_push_in_one_file_from_the_primitives_of_dotnet_with_the_vectors_of_the_standard_as_its_test()
    {
        // CODE-03 has ONE written exception (decision 403): the Web Push code taken over from JulOS. No other file of the base, of the sample or of the templates names a primitive that makes a key agreement, a signature or a key derivation
        // (AES-GCM of the SecretBox and the hash of a token are the primitives CODE-03 already allows, used by their own classes)
        var primitives = new Regex(@"\b(HKDF|ECDiffieHellman|ECDsa|DeriveRawSecretAgreement|RSA\.Create|DSA\.Create|Rfc2898DeriveBytes|ChaCha20Poly1305)\b");
        var users = Files(["src", "samples", "templates", "tools"], "*.cs").Where(f => primitives.IsMatch(File.ReadAllText(f))).Select(Rel).ToArray();
        // decision 792 adds RFC 8188 itself (Rfc8188.cs, which Web Push and the encrypted backup file sit on) and the recovery key's AES-GCM wrap under HKDF (RecoveryKey.cs, JulOS's file format, the owner's decision)
        Assert.Equal(["src/Base.Accounts/Logic/Rfc8188.cs", "src/Base.Accounts/Logic/WebPush.cs", "src/Base.Web/Backup/RecoveryKey.cs"], users.Order().ToArray());
        // the two coding files use the platform and nothing else (no package, no other file of ours)
        foreach (var file in new[] { "Rfc8188.cs", "WebPush.cs" })
            foreach (Match m in Regex.Matches(File.ReadAllText(Path.Combine(Repo.Root, "src/Base.Accounts/Logic", file)), @"^using ([\w.]+);", RegexOptions.Multiline))
                Assert.StartsWith("System", m.Groups[1].Value);
        // and the vectors of RFC 8188 sections 3.1 and 3.2 are the test of the coding
        var coding = Repo.Read("tests", "Base.Tests", "Rfc8188Tests.cs");
        Assert.Contains("I1BsxtFttlv3u_Oo94xnmwAAEAAA-NAVub2qFgBEuQKRapoZu-IxkIva3MEB1PD-ly8Thjg", coding);
        Assert.Contains("uNCkWiNYzKTnBN9ji3-qWAAAABkCYTHOG8chz_gnvgOqdGYovxyjuqRyJFjEDyoF1Fvkj6hQPdPHI51OEUKEpgz3SsLWIqS_uA", coding);
        // and the vector of RFC 8291 appendix A is the test of it: the whole body of the example, byte for byte
        var test = Repo.Read("tests", "Base.Tests", "WebPushTests.cs");
        Assert.Contains("DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPTpK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN", test);
        Assert.Contains("Encryption_matches_the_test_vector_of_RFC_8291", test);
    }
}
