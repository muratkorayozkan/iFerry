using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

internal static partial class BrowserTransfer
{
    static void ConfigureSequentialUpload(WebApplication app, string route, CenterStore store, string folder, Action<string>? report)
    {
        var gates = Enumerable.Range(0, 32).Select(_ => new SemaphoreSlim(1)).ToArray();
        foreach (var stale in new DirectoryInfo(folder).EnumerateFiles(".*.upload"))
        {
            if (stale.Name.Length == 120 && stale.Name.AsSpan(1, 112).ToString().All(Uri.IsHexDigit) &&
                stale.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-CenterStore.KeepDays))
                try { stale.Delete(); } catch (IOException) { }
        }
        app.MapPost(route + "/video/{fingerprint}", async (string device, string fingerprint, string name, long size,
            long offset, string hash, HttpRequest request, CancellationToken ct) =>
        {
            if (!Digest(fingerprint) || !Digest(hash) || size is < 0 or > 68719476736 ||
                string.IsNullOrWhiteSpace(name) || name.Length > 200 || name != Path.GetFileName(name) ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.TrimEnd(' ', '.') != name ||
                offset < -1 || request.ContentLength is null or < 0 or > ChunkSize)
                return Results.BadRequest();

            var identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{fingerprint.ToUpperInvariant()}\n{size}\n{name}")));
            var destination = store.Destination(folder, device, name);
            var key = device + identity;
            var part = Path.Combine(folder, "." + key + ".upload");
            var receipt = Path.Combine(store.Cache, device, identity + ".sequential");
            var checkpoint = receipt + ".offset";
            var gate = gates[(uint)StringComparer.Ordinal.GetHashCode(key) % (uint)gates.Length];
            await gate.WaitAsync(ct);
            try
            {
                if (File.Exists(receipt))
                {
                    var saved = await File.ReadAllTextAsync(receipt, ct);
                    if (!File.Exists(part) && File.Exists(Path.Combine(folder, saved)))
                        return Results.Json(new { offset = size, done = true });
                }
                if (File.Exists(part) && (!File.Exists(checkpoint) ||
                    File.GetLastWriteTimeUtc(checkpoint) < DateTime.UtcNow.AddDays(-CenterStore.KeepDays)))
                    File.Delete(part);
                long current = 0;
                if (File.Exists(part))
                {
                    if (!long.TryParse(await File.ReadAllTextAsync(checkpoint, ct), out current) ||
                        current < 0 || current > size || current > new FileInfo(part).Length)
                        return Results.Conflict();
                }
                if (offset == -1) return Results.Json(new { offset = current, done = false });
                int length = (int)request.ContentLength.Value;
                if (offset != current || length > size - current || (length == 0 && size != current))
                    return Results.Conflict();
                var chunk = new byte[length];
                await request.Body.ReadExactlyAsync(chunk, ct);
                if (!hash.Equals(Convert.ToHexString(SHA256.HashData(chunk)), StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest();
                await using (var stream = new FileStream(part, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous))
                {
                    stream.SetLength(current);
                    stream.Position = current;
                    try { await stream.WriteAsync(chunk, ct); await stream.FlushAsync(ct); }
                    catch { stream.SetLength(current); throw; }
                }
                current += length;
                Directory.CreateDirectory(Path.GetDirectoryName(receipt)!);
                await File.WriteAllTextAsync(checkpoint + ".tmp", current.ToString(System.Globalization.CultureInfo.InvariantCulture), ct);
                File.Move(checkpoint + ".tmp", checkpoint, true);
                if (current != size)
                {
                    report?.Invoke($"{name} · {current:N0}/{size:N0} {L.T("bayt")}");
                    return Results.Json(new { offset = current, done = false });
                }
                report?.Invoke($"{name} · {L.T("Windows dosyayı kaydediyor…")}");
                for (int suffix = 0; ; suffix++)
                {
                    var filename = suffix == 0 ? name : $"{Path.GetFileNameWithoutExtension(name)} ({suffix}){Path.GetExtension(name)}";
                    var target = Path.Combine(destination, filename);
                    if (File.Exists(target)) continue;
                    await File.WriteAllTextAsync(receipt + ".tmp", Path.GetRelativePath(folder, target), ct);
                    File.Move(receipt + ".tmp", receipt, true);
                    try { File.Move(part, target); }
                    catch (IOException) when (File.Exists(target)) { File.Delete(receipt); continue; }
                    File.Delete(checkpoint);
                    store.Record(device, filename, "Windows’a kaydedildi");
                    report?.Invoke($"{filename} · {L.T("Tamamlandı")}");
                    return Results.Json(new { offset = current, done = true });
                }
            }
            finally { gate.Release(); }
        });
    }
}
