using System.Text.Json.Nodes;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Web;
using Base.Web.Auth;
using Caddy.Proxy;
using Npgsql;

namespace Caddy.Import;

internal static class ImportEndpoints
{
    public static void MapImport(this IEndpointRouteBuilder app)
    {
        async Task<IResult> Handle(ImportBody body, ImportService import, bool dryRun, HttpContext ctx)
        {
            // the connection is built from fields (never a free connection string: it could carry any driver option), each checked
            var v = new Validator();
            var host = v.Text("host", body.Host, 253);
            if (host.Length > 0 && !(System.Net.IPAddress.TryParse(host, out _) || ProxyValidator.IsUpstreamHost(host))) v.Fail("host", Validator.NotValid);
            var port = body.Port ?? 5432;
            if (port is < 1 or > 65535) v.Fail("port", Validator.OutOfRange);
            var database = v.Text("database", body.Database, 63); var user = v.Text("user", body.User, 63);
            foreach (var (name, value) in new[] { ("database", database), ("user", user) }) if (value.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(value, "^[A-Za-z0-9_.-]+$")) v.Fail(name, Validator.NotValid);
            var password = v.Text("password", body.Password, 200);
            if (password.Any(char.IsControl)) v.Fail("password", Validator.NotValid);
            if (v.Error is { } error) return error.ToHttp();
            var connection = new NpgsqlConnectionStringBuilder { Host = host, Port = port, Database = database, Username = user, Password = password, Timeout = 10, CommandTimeout = 30, Pooling = false };
            return (await import.RunAsync(connection, dryRun, ctx.RequestAborted)).ToHttp(Results.Ok);
        }
        app.MapPost("/api/import/preview", (ImportBody body, ImportService import, HttpContext ctx) => Handle(body, import, true, ctx)).RequireRole(Roles.Admin);
        app.MapPost("/api/import/run", (ImportBody body, ImportService import, HttpContext ctx) => Handle(body, import, false, ctx)).RequireRole(Roles.Admin);
    }
}
