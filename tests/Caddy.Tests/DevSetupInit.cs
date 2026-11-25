using System.Runtime.CompilerServices;

namespace Caddy.Tests;

internal static class DevSetupInit
{
    /// <summary>The tests use documentation addresses and fakes on plain http: the development setup is on for them, as it is in the test stack. (It never depends on a setting.)</summary>
    [ModuleInitializer] internal static void Run() => Caddy.Dns.DevSetup.IsOn = true;
}
