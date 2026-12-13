using Base.Data;
using Base.Web.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Caddy.Protection;

/// <summary>
/// The way out that needs no sign-in: <c>docker compose exec app dotnet Caddy.dll blocks release-all</c> releases every block and rewrites the guard's file from the table, so the file is empty of blocks but keeps the
/// "always" and "nolimit" lines (review of milestone 4, point 2). The limiter's own blocks live in the proxy's memory and end with a reload of the proxy; the command says so.
/// </summary>
public static class BlockCommands
{
    public static async Task<int?> RunAsync(string[] args)
    {
        if (args is not ["blocks", "release-all", ..]) return null;
        var connection = Environment.GetEnvironmentVariable("BASE_DB");
        if (connection is null) { Console.Error.WriteLine("BASE_DB is missing (run this inside the app's container)."); return 2; }
        await using var db = Database.Create(connection, Environment.GetEnvironmentVariable("BASE_DB_PASSWORD_FILE"));
        var (n, error) = await ReleaseAllAsync(db, BlockService.DefaultFile, TimeProvider.System);   // a command line run: no host, the system's clock through TimeProvider (CODE-05)
        Console.WriteLine($"{n} blocks released. The block list file {(error is null ? "is written without blocks" : "could not be written: " + error)}.");
        Console.WriteLine("Blocks the limiter made by itself live in the proxy's memory: apply once on the Routes page, or restart the proxy, to clear them.");
        return error is null ? 0 : 1;
    }

    /// <summary>The release and the file's rewrite, through the same service the app uses (<see cref="BlockService.ReleaseAllAsync"/>).</summary>
    internal static async Task<(int Released, string? FileError)> ReleaseAllAsync(NpgsqlDataSource db, string file, TimeProvider clock)
    {
        var signIns = new SignIns(db, clock);
        var blocks = new BlockService(db, new SettingsStore(db), clock, NullLogger<BlockService>.Instance, new OwnerAddresses(db, clock, signIns), signIns) { FilePath = file };
        var n = await blocks.ReleaseAllAsync(default);
        return (n, blocks.FileError);
    }
}
