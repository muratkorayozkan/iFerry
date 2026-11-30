using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

internal static partial class BrowserTransfer
{
    internal sealed record Manifest(string Name, long Size, string[] Parts);
    static string Resource(string name)
    {
        using var stream = typeof(BrowserTransfer).Assembly.GetManifestResourceStream("iFerry." + name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
    static bool Digest(string value) => value.Length == 64 && value.All(Uri.IsHexDigit);
    internal static async Task<WebApplication> StartCenterAsync(IPAddress ip, CenterStore store, string folder,
        Action<string>? report = null, Action<string>? receiveText = null, int port = 47330)
    {
        Directory.CreateDirectory(folder);
        var (app, _) = CreateSession(ip, port: port);
        const string route = "/{device}";
        var finishing = Enumerable.Range(0, 32).Select(_ => new SemaphoreSlim(1)).ToArray();
        var page = Resource("center.html");
        var hashing = Resource("sha256.min.js");
        var license = Resource("SHA256-LICENSE.txt");
        app.Use(async (context, next) =>
        {
            var key = context.Request.Path.Value?.Split('/').ElementAtOrDefault(1);
            if (key is null || store.Access(key) is not { } access) { context.Response.StatusCode = 404; return; }
            using var revoke = access.Register(context.Abort);
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            await next();
        });
        ConfigureUpload(app, route, folder, report, receiveText, page, store);
        ConfigureSequentialUpload(app, route, store, folder, report);
        app.MapPost(route + "/activity/{id:guid}", (string device, Guid id, bool done) =>
        {
            lock (transferGate)
            {
                var key = device + id.ToString("N");
                if (done) uploadLeases.Remove(key);
                else uploadLeases[key] = System.Diagnostics.Stopwatch.GetTimestamp();
            }
            return Results.NoContent();
        });
        app.MapGet(route + "/hash.js", () => Results.Text(hashing, "application/javascript"));
        app.MapGet(route + "/license", () => Results.Text(license));
        app.MapGet(route + "/outbox", (string device) => Results.Json(store.Items(device)
            .Where(q => q.State is not ("Tamamlandı" or "İptal edildi")).ToDictionary(q => $"{q.Name} · {q.Id:N}", q => q.Id)));
        app.MapGet(route + "/outbox-status", (string device) => Results.Json(store.Items(device)
            .Where(q => q.State != "Tamamlandı").Select(q => new { q.Id, q.Name, q.Size,
                Cancelled = q.State == "İptal edildi",
                Status = L.T(q.State switch { "Aktarılıyor" => "İndiriliyor", "Bekliyor" => "Hazır", _ => q.State }) })));
        app.MapMethods(route + "/file/{id:guid}", ["GET", "HEAD"], async (string device, Guid id, HttpContext ctx) =>
        {
            var q = store.Items(device).FirstOrDefault(item => item.Id == id);
            if (q is null || q.State == "İptal edildi") { await Results.NotFound().ExecuteAsync(ctx); return; }
            var copy = q.Copy is not null && File.Exists(q.Copy);
            var file = new FileInfo(copy ? q.Copy! : q.Path);
            if (!file.Exists || file.Length != q.Size || (!copy && file.LastWriteTimeUtc.Ticks != q.Modified))
            { store.State(id, "Kaynak değişti"); await Results.Conflict().ExecuteAsync(ctx); return; }
            var etag = new Microsoft.Net.Http.Headers.EntityTagHeaderValue($"\"{id:N}-{q.Size:X}-{q.Modified:X}-{(copy ? 1 : 0)}\"");
            ctx.Response.Headers.CacheControl = "private, no-cache";
            if (HttpMethods.IsHead(ctx.Request.Method))
            {
                await Results.File(file.FullName, "application/octet-stream", q.Name, entityTag: etag, enableRangeProcessing: true).ExecuteAsync(ctx);
                return;
            }
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
            if (!store.Active.TryAdd(id, stop)) { await Results.Conflict().ExecuteAsync(ctx); return; }
            using var abort = stop.Token.Register(ctx.Abort);
            try
            {
                store.State(id, "Aktarılıyor");
                await using var input = new QueueDownloadStream(file.OpenRead(), store, q);
                await Results.File(input, "application/octet-stream", q.Name, entityTag: etag, enableRangeProcessing: true).ExecuteAsync(ctx);
                if (store.Items(device).Any(item => item.Id == id && item.State == "İptal edildi")) return;
                store.State(id, !ctx.RequestAborted.IsCancellationRequested && ctx.Response.StatusCode is 200 or 206 && input.EndOffset == q.Size
                    ? "Gönderildi" : "Yeniden dene");
            }
            catch { if (!store.Items(device).Any(item => item.Id == id && item.State == "İptal edildi")) store.State(id, "Yeniden dene"); throw; }
            finally { store.Active.TryRemove(id, out _); store.Progress.TryRemove(id, out _); }
        });
        app.MapPost(route + "/saved/{id:guid}", (string device, Guid id) =>
        {
            var item = store.Items(device).FirstOrDefault(q => q.Id == id);
            if (item is null) return Results.NotFound();
            if (item.State is not ("Gönderildi" or "Tamamlandı")) return Results.Conflict();
            store.State(id, "Tamamlandı");
            report?.Invoke($"{item.Name} · {(L.IsEnglish ? "Saved to iPhone" : "iPhone’a kaydedildi")}");
            return Results.Ok();
        });
        string Part(string device, string hash) => Path.Combine(store.Cache, device, hash.ToUpperInvariant() + ".part");
        app.MapGet(route + "/has/{hash}", (string device, string hash) =>
        {
            if (!Digest(hash)) return Results.BadRequest();
            var path = Part(device, hash);
            if (!File.Exists(path)) return Results.Text("0");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            return Results.Text("1");
        });
        app.MapPost(route + "/parts/{hash}", async (string device, string hash, HttpRequest request, CancellationToken ct) =>
        {
            if (!Digest(hash) || request.ContentLength is null or <= 0 or > ChunkSize) return Results.BadRequest();
            var bytes = new byte[(int)request.ContentLength.Value];
            await request.Body.ReadExactlyAsync(bytes, ct);
            if (!hash.Equals(Convert.ToHexString(SHA256.HashData(bytes)), StringComparison.OrdinalIgnoreCase)) return Results.BadRequest();
            var path = Part(device, hash);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllBytesAsync(temp, bytes, ct);
                File.Move(temp, path, true);
            }
            finally { File.Delete(temp); }
            return Results.Ok();
        });
        app.MapPost(route + "/finish", async (string device, HttpRequest req, CancellationToken ct) =>
        {
            if (req.ContentLength > 8_000_000) return Results.BadRequest();
            var limit = req.HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
            if (limit is { IsReadOnly: false }) limit.MaxRequestBodySize = 8_000_000;
            var m = await req.ReadFromJsonAsync<Manifest>(ct);
            if (m?.Name is null || m.Parts is null || m.Size < 0 || m.Name.Length is 0 or > 200 ||
                m.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || m.Name.TrimEnd(' ', '.') != m.Name ||
                m.Parts.LongLength != (m.Size == 0 ? 0 : 1 + (m.Size - 1) / ChunkSize) || m.Parts.Any(h => h is null || !Digest(h))) return Results.BadRequest();
            var dir = Path.Combine(store.Cache, device);
            Directory.CreateDirectory(dir);
            var receipt = Path.Combine(dir, Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(m))) + ".receipt");
            var finishLock = finishing[(uint)StringComparer.Ordinal.GetHashCode(receipt) % (uint)finishing.Length];
            await finishLock.WaitAsync(ct);
            try
            {
                // Persist the chosen name before the atomic move so a lost reply is safe to retry.
                var temp = Path.Combine(folder, Path.GetFileNameWithoutExtension(receipt) + device + ".upload");
                if (File.Exists(receipt))
                {
                    var previous = await File.ReadAllTextAsync(receipt, ct);
                    if (File.Exists(Path.Combine(folder, previous))) return Results.Text(previous);
                }
                try
                {
                    await using (var dest = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None,
                        1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
                    {
                        var buffer = new byte[ChunkSize];
                        foreach (var hash in m.Parts)
                        {
                            var path = Part(device, hash);
                            if (!File.Exists(path)) return Results.Conflict();
                            await using var part = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                                64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                            int length = (int)Math.Min(ChunkSize, m.Size - dest.Position);
                            if (part.Length != length) return Results.Conflict();
                            var bytes = buffer.AsMemory(0, length);
                            await part.ReadExactlyAsync(bytes, ct);
                            if (!hash.Equals(Convert.ToHexString(SHA256.HashData(bytes.Span)), StringComparison.OrdinalIgnoreCase))
                            { File.Delete(path); return Results.Conflict(); }
                            await dest.WriteAsync(bytes, ct);
                        }
                    }
                    for (int n = 0; ; n++)
                    {
                        string name = n == 0 ? m.Name : $"{Path.GetFileNameWithoutExtension(m.Name)} ({n}){Path.GetExtension(m.Name)}";
                        var target = Path.Combine(store.Destination(folder, device, name), name);
                        if (File.Exists(target)) continue;
                        await File.WriteAllTextAsync(receipt + ".tmp", Path.GetRelativePath(folder, target), ct);
                        File.Move(receipt + ".tmp", receipt, true);
                        try { File.Move(temp, target); store.Record(device, name, "Windows’a kaydedildi"); report?.Invoke($"{name} · {L.T("Tamamlandı")}"); return Results.Text(name); }
                        catch (IOException) when (File.Exists(target)) { File.Delete(receipt); }
                    }
                }
                finally { File.Delete(temp); }
            }
            finally { finishLock.Release(); }
        });
        await ListenAsync(app, "");
        return app;
    }
}
