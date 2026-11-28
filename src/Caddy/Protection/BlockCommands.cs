using Base.Data;

namespace Caddy.Protection;

/// <summary>
/// The way out that needs no sign-in: <c>docker compose exec app dotnet Caddy.dll blocks release-all</c> releases every block and rewrites the guard's file empty
/// (review of milestone 4, point 2). The limiter's own blocks live in the proxy's memory and end with a reload of the proxy; the command says so.
/// </summary>
public static class BlockCommands
{
    public static async Task<int?> RunAsync(string[] args)
    {
        if (args is not ["blocks", "release-all", ..]) return null;
        var connection = Environment.GetEnvironmentVariable("BASE_DB");
        if (connection is null) { Console.Error.WriteLine("BASE_DB is missing (run this inside the app's container)."); return 2; }
        await using var db = Database.Create(connection, Environment.GetEnvironmentVariable("BASE_DB_PASSWORD_FILE"));
        var n = await db.ExecAsync("update blocks set released_at = now() where released_at is null and expires_at > now()", default);
        var error = BlockList.Write(BlockService.DefaultFile, [], TimeProvider.System.GetUtcNow());   // a command line run: no host, the system's clock through TimeProvider (CODE-05)
        Console.WriteLine($"{n} blocks released. The block list file {(error is null ? "is empty now" : "could not be written: " + error)}.");
        Console.WriteLine("Blocks the limiter made by itself live in the proxy's memory: apply once on the Routes page, or restart the proxy, to clear them.");
        return error is null ? 0 : 1;
    }
}
