using DuckDB.NET.Data;
using Npgsql;

namespace Caddy.Statistics;

/// <summary>
/// The one-time move of the statistics of milestone 5 (tables <c>stat_*</c> in PostgreSQL) into the DuckDB file, before migration 017 drops those tables. Everything goes in ONE DuckDB
/// transaction, with its marker; a crash before the commit leaves the file as it was and the move runs again, a crash after it finds the marker. The reader's checkpoint comes along,
/// so the reader neither counts the old lines again nor misses one. On a new installation there are no such tables and nothing happens.
/// </summary>
public static class StatsMover
{
    public const string Marker = "moved_from_postgres";

    /// <summary>The database may still be starting: a few tries, then the start fails (nothing is dropped before the move has succeeded).</summary>
    public static async Task MoveWithRetryAsync(IServiceProvider sp, ILogger log)
    {
        var pg = sp.GetRequiredService<NpgsqlDataSource>(); var store = sp.GetRequiredService<StatsStore>();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var n = await MoveAsync(pg, store, CancellationToken.None);
                if (n > 0) log.LogInformation("Statistics moved from PostgreSQL into {File}: {Rows} rows", store.File, n);
                return;
            }
            catch (Exception e) when (attempt < 30 && e is NpgsqlException or System.Net.Sockets.SocketException or TimeoutException) { log.LogInformation("Waiting for the database before the statistics move ({Attempt})", attempt); await Task.Delay(2000); }
        }
    }

    /// <summary>Returns the number of rows moved (0 when there was nothing to move or it was moved before).</summary>
    public static async Task<long> MoveAsync(NpgsqlDataSource pg, StatsStore store, CancellationToken ct)
    {
        if (await store.MetaAsync(Marker, ct) is not null) return 0;
        await using var conn = await pg.OpenConnectionAsync(ct);
        async Task<bool> Has(string table) { await using var c = new NpgsqlCommand("select to_regclass($1) is not null", conn) { Parameters = { new() { Value = table } } }; return (bool)(await c.ExecuteScalarAsync(ct))!; }
        long moved = 0;
        if (!await Has("stat_hourly")) return 0;
        await store.InTransactionAsync(async w =>
        {
            async Task Copy(string pgSql, string table, Action<NpgsqlDataReader, IDuckDBAppenderRow> row)
            {
                await using var cmd = new NpgsqlCommand(pgSql, conn); await using var r = await cmd.ExecuteReaderAsync(ct);
                using var app = w.CreateAppender(table);
                while (await r.ReadAsync(ct)) { row(r, app.CreateRow()); moved++; }
                app.Close();
            }
            var sums = string.Join(", ", StatsStore.SumColumns);
            void Sums(NpgsqlDataReader r, IDuckDBAppenderRow row, int from) { for (var i = 0; i < StatsStore.SumColumns.Length; i++) row.AppendValue(Convert.ToInt64(r.GetValue(from + i))); row.EndRow(); }
            if (await Has("stat_request"))
                await Copy("select r.at, h.value, r.status, m.value, r.bytes, r.dur, p.value, c.value, r.uaclass, r.page from stat_request r join stat_dict h on h.id = r.host join stat_dict m on m.id = r.method join stat_dict p on p.id = r.path join stat_dict c on c.id = r.client", "requests",
                    (r, row) => row.AppendValue(StatsStore.Ts(r.GetFieldValue<DateTimeOffset>(0))).AppendValue(r.GetString(1)).AppendValue(r.GetInt16(2)).AppendValue(r.GetString(3)).AppendValue(r.GetInt64(4)).AppendValue(r.GetInt32(5))
                        .AppendValue(r.GetString(6)).AppendValue(r.GetString(7)).AppendValue(r.GetInt16(8)).AppendValue(r.GetBoolean(9)).AppendValue(false).AppendValue("").EndRow());
            await Copy($"select s.hour, d.value, {string.Join(", ", StatsStore.SumColumns.Select(c => "s." + c))} from stat_hourly s join stat_dict d on d.id = s.host", "hourly", (r, row) => { row.AppendValue(StatsStore.Ts(r.GetFieldValue<DateTimeOffset>(0))).AppendValue(r.GetString(1)).AppendValue(false).AppendValue(false); Sums(r, row, 2); });
            await Copy($"select s.day, d.value, {string.Join(", ", StatsStore.SumColumns.Select(c => "s." + c))} from stat_daily s join stat_dict d on d.id = s.host", "daily", (r, row) => { row.AppendValue(r.GetFieldValue<DateOnly>(0).ToDateTime(TimeOnly.MinValue)).AppendValue(r.GetString(1)).AppendValue(false).AppendValue(false); Sums(r, row, 2); });
            await Copy("select t.day, t.kind, t.rank, d.value, t.requests, t.bytes, t.millis from stat_daily_top t join stat_dict d on d.id = t.key", "daily_top",
                (r, row) => row.AppendValue(r.GetFieldValue<DateOnly>(0).ToDateTime(TimeOnly.MinValue)).AppendValue(r.GetInt16(1)).AppendValue(false).AppendValue(false).AppendValue(r.GetInt16(2)).AppendValue(r.GetString(3)).AppendValue("").AppendValue(r.GetInt64(4)).AppendValue(r.GetInt64(5)).AppendValue(r.GetInt32(6)).EndRow());
            await using (var cmd = new NpgsqlCommand("select key, value from stat_meta", conn)) await using (var r = await cmd.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct)) StatsStore.Exec(w, "insert or replace into meta (key, value) values (?, ?)", r.GetString(0), r.GetString(1));
            await using (var cmd = new NpgsqlCommand("select head_hash, head_len, byte_offset from log_checkpoints where source = 'access'", conn)) await using (var r = await cmd.ExecuteReaderAsync(ct))
                if (await r.ReadAsync(ct)) StatsStore.Exec(w, "insert or replace into checkpoint (source, head_hash, head_len, byte_offset) values ('access', ?, ?, ?)", Convert.ToHexString(r.GetFieldValue<byte[]>(0)), r.GetInt32(1), r.GetInt64(2));
            StatsStore.Exec(w, "insert or replace into meta (key, value) values (?, ?)", Marker, moved.ToString());
        }, ct);
        return moved;
    }
}
