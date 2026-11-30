using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;

internal static class CenterChecks
{
    internal static async Task Run(string folder)
    {
        using var http = new HttpClient();
        string root = Path.Combine(folder, "settings"), inbox = Path.Combine(folder, "received");
        CenterDevice first, second;
        var chunk = new byte[4 * 1024 * 1024];
        RandomNumberGenerator.Fill(chunk);
        var hash = Convert.ToHexString(SHA256.HashData(chunk));
        var final = new byte[] { 1, 2, 3 };
        var finalHash = Convert.ToHexString(SHA256.HashData(final));
        const int sequentialBlocks = 512;
        var sequentialSize = (long)chunk.Length * sequentialBlocks + final.Length;
        using var expectedSequential = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (int i = 0; i < sequentialBlocks; i++) expectedSequential.AppendData(chunk);
        expectedSequential.AppendData(final);
        var fingerprint = Convert.ToHexString(expectedSequential.GetHashAndReset());
        async Task<HttpResponseMessage> WriteVideo(string url, long offset, byte[] bytes, string digest)
        {
            using var content = new ByteArrayContent(bytes);
            return await http.PostAsync($"{url}/video/{fingerprint}?name=direct.bin&size={sequentialSize}&offset={offset}&hash={digest}", content);
        }
        Guid queued;
        using (var db = new CenterStore(root))
        {
            first = db.Add("Phone A"); second = db.Add("Phone B");
            var app = await BrowserTransfer.StartCenterAsync(IPAddress.Loopback, db, inbox, port: 0);
            try
            {
                var url = app.Urls.Single() + "/" + first.Key;
                var phoneB = app.Urls.Single() + "/" + second.Key;
                Require((await http.GetStringAsync(url)).Contains("Aktarım Merkezi"), "page");
                Require((await http.GetStringAsync(url + "/hash.js")).Contains("sha256"), "hash script");
                using var input = new StringContent("selected");
                using var form = new MultipartFormDataContent();
                form.Add(input, "files", "selected.txt");
                (await http.PostAsync(url, form)).EnsureSuccessStatusCode();
                db.Enqueue(first.Key, [Path.Combine(inbox, "selected.txt")], keepCopy: true);
                File.Delete(Path.Combine(inbox, "selected.txt"));
                queued = db.Items(first.Key).Single().Id;
                Require(await http.GetStringAsync(phoneB + "/outbox") == "{}", "isolated queue");
                Require((await http.GetAsync(phoneB + "/file/" + queued)).StatusCode == HttpStatusCode.NotFound, "isolated file");
                (await http.PostAsync(url + "/parts/" + hash, new ByteArrayContent(chunk))).EnsureSuccessStatusCode();
                using var initial = await WriteVideo(url, 0, chunk, hash);
                initial.EnsureSuccessStatusCode();
                Require(await http.GetStringAsync(phoneB + "/has/" + hash) == "0", "isolated partial");
            }
            finally { await app.StopAsync(); await app.DisposeAsync(); }
        }
        using (var db = new CenterStore(root))
        {
            var app = await BrowserTransfer.StartCenterAsync(IPAddress.Loopback, db, inbox, port: 0);
            try
            {
                var url = app.Urls.Single() + "/" + first.Key;
                var phoneB = app.Urls.Single() + "/" + second.Key;
                Require(await http.GetStringAsync(url + "/has/" + hash) == "1", "restart resume");
                using var probe = await WriteVideo(url, -1, [], hash);
                probe.EnsureSuccessStatusCode();
                Require((await probe.Content.ReadAsStringAsync()).Contains(chunk.Length.ToString()), "sequential checkpoint survived restart");
                using var invalid = await WriteVideo(url, chunk.Length, final, hash);
                Require(invalid.StatusCode == HttpStatusCode.BadRequest, "sequential checksum rejection");
                for (int i = 1; i < sequentialBlocks; i++)
                {
                    using var next = await WriteVideo(url, (long)i * chunk.Length, chunk, hash);
                    next.EnsureSuccessStatusCode();
                }
                var finalOffset = (long)chunk.Length * sequentialBlocks;
                using var commit = await WriteVideo(url, finalOffset, final, finalHash);
                commit.EnsureSuccessStatusCode();
                using var replay = await WriteVideo(url, finalOffset, final, finalHash);
                replay.EnsureSuccessStatusCode();
                using (var direct = File.OpenRead(Path.Combine(inbox, "direct.bin")))
                    Require(Convert.ToHexString(SHA256.HashData(direct)) == fingerprint, "sequential file hash");
                Require(Directory.GetFiles(inbox, "direct*").Length == 1, "no duplicate on lost reply");
                db.Enqueue(first.Key, [Path.Combine(inbox, "direct.bin")]);
                var largeItem = db.Items(first.Key).Single(item => item.Name == "direct.bin");
                var largeUrl = url + "/file/" + largeItem.Id;
                using var prefixRequest = new HttpRequestMessage(HttpMethod.Get, largeUrl);
                prefixRequest.Headers.Range = new(0, chunk.Length - 1);
                using var prefix = await http.SendAsync(prefixRequest);
                Require(prefix.StatusCode == HttpStatusCode.PartialContent && prefix.Headers.ETag is not null, "download prefix and stable validator");
                using var receivedHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                receivedHash.AppendData(await prefix.Content.ReadAsByteArrayAsync());
                using var tailRequest = new HttpRequestMessage(HttpMethod.Get, largeUrl);
                tailRequest.Headers.Range = new(chunk.Length, null);
                tailRequest.Headers.IfRange = new(prefix.Headers.ETag!);
                using var tail = await http.SendAsync(tailRequest, HttpCompletionOption.ResponseHeadersRead);
                Require(tail.StatusCode == HttpStatusCode.PartialContent && tail.Content.Headers.ContentRange?.From == chunk.Length, "resume returned only remaining bytes");
                using var tailStream = await tail.Content.ReadAsStreamAsync();
                var transferBuffer = new byte[1024 * 1024];
                int read;
                while ((read = await tailStream.ReadAsync(transferBuffer)) > 0) receivedHash.AppendData(transferBuffer, 0, read);
                Require(Convert.ToHexString(receivedHash.GetHashAndReset()) == fingerprint, "resumed download 2 GiB+ SHA-256");
                (await http.PostAsync(url + "/saved/" + largeItem.Id, null)).EnsureSuccessStatusCode();
                Require((await http.PostAsync(url + "/parts/" + finalHash, new ByteArrayContent([0]))).StatusCode == HttpStatusCode.BadRequest, "hash rejection");
                (await http.PostAsync(url + "/parts/" + finalHash, new ByteArrayContent(final))).EnsureSuccessStatusCode();
                var parts = Enumerable.Repeat(hash, 256).Append(finalHash).ToArray();
                var manifest = new { name = "recovered.bin", size = (long)chunk.Length * 256 + 3, parts };
                (await http.PostAsJsonAsync(url + "/finish", manifest)).EnsureSuccessStatusCode();
                (await http.PostAsJsonAsync(url + "/finish", manifest)).EnsureSuccessStatusCode();
                Require(Directory.GetFiles(inbox, "recovered*").Length == 1, "idempotent finish");
                using var expected = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                for (int i = 0; i < 256; i++) expected.AppendData(chunk);
                expected.AppendData(final);
                using var result = File.OpenRead(Path.Combine(inbox, "recovered.bin"));
                Require(SHA256.HashData(result).SequenceEqual(expected.GetHashAndReset()), "resumed bytes");
                Require((await http.GetStringAsync(url + "/outbox")).Contains(queued.ToString()), "persistent queue");
                Require(await http.GetStringAsync(url + "/file/" + queued) == "selected", "download");
                (await http.PostAsync(url + "/saved/" + queued, null)).EnsureSuccessStatusCode();
                Require(!(await http.GetStringAsync(url + "/outbox")).Contains(queued.ToString()), "save confirmation");
                db.State(queued, "Bekliyor");
                Require((await http.GetStringAsync(url + "/outbox")).Contains(queued.ToString()), "individual retry");
                Require(db.History.Any(item => item.Status == "Tamamlandı"), "saved history");
                db.Organize(first.Key, true);
                using var organized = new MultipartFormDataContent();
                organized.Add(new StringContent("photo"), "files", "photo.jpg");
                (await http.PostAsync(url, organized)).EnsureSuccessStatusCode();
                Require(File.Exists(Path.Combine(db.Destination(inbox, first.Key, "photo.jpg"), "photo.jpg")), "organized upload");
                db.Revoke(first.Key);
                Require((await http.GetAsync(url)).StatusCode == HttpStatusCode.NotFound, "revoked device");
                Require((await http.GetAsync(phoneB)).IsSuccessStatusCode, "other device remains");
                var activity = $"{phoneB}/activity/{Guid.NewGuid()}";
                (await http.PostAsync(activity + "?done=false", null)).EnsureSuccessStatusCode();
                Require(!BrowserTransfer.TryDrainTransfers(), "update waits for transfer");
                (await http.PostAsync(activity + "?done=true", null)).EnsureSuccessStatusCode();
                await Task.Delay(TimeSpan.FromSeconds(8.2));
                Require(BrowserTransfer.TryDrainTransfers(), "update can proceed after transfer");
                try
                {
                    using var duringInstall = await http.PostAsync(activity + "?done=false", null);
                    Require(duringInstall.StatusCode == HttpStatusCode.ServiceUnavailable, "no new transfers while updating");
                }
                finally { BrowserTransfer.ResumeTransfers(); }
            }
            finally { await app.StopAsync(); await app.DisposeAsync(); }
        }
        Console.WriteLine("PASS center: verified 2 GiB+ sequential recovery, legacy recovery, device isolation, outbox, revocation and deferred-update gate");
    }
    static void Require(bool ok, string label) { if (!ok) throw new Exception(label); }
}
