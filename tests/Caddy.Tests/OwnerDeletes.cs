using Base.Data;
using Caddy.Proxy;
using Npgsql;

namespace Caddy.Tests;

internal static class OwnerDeletes
{
    /// <summary>A route goes as when the owner deletes it: the one statement of the page and the tools.</summary>
    public static async Task<bool> OwnerDeletesAsync(this NpgsqlDataSource db, Guid route) => await db.ScalarAsync<long>(RouteInput.DeleteSql, default, new[] { route }, route) == 1;
}
