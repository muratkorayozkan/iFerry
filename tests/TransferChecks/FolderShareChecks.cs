using System.Net;

internal static class FolderShareChecks
{
    internal static async Task Run(string directory)
    {
        var root = Directory.CreateDirectory(Path.Combine(directory, "shared"));
        var child = Directory.CreateDirectory(Path.Combine(root.FullName, "Çekim"));
        File.WriteAllText(Path.Combine(directory, "private.txt"), "outside the share");
        File.WriteAllText(Path.Combine(child.FullName, "a+b.txt"), "original");
        var session = await BrowserTransfer.StartFolderShareAsync(IPAddress.Loopback, root.FullName);
        using var http = new HttpClient();
        string PathUrl(string endpoint, string path) => $"{session.Address}/{endpoint}?path={Uri.EscapeDataString(path)}";
        try
        {
            if (!(await http.GetStringAsync(session.Address)).Contains("setInterval")) throw new Exception("Live folder page");
            using var listing = System.Text.Json.JsonDocument.Parse(await http.GetStringAsync(PathUrl("entries", "Çekim")));
            if (!listing.RootElement.GetProperty("entries").EnumerateArray().Any(item => item.GetProperty("name").GetString() == "a+b.txt") ||
                await http.GetStringAsync(PathUrl("download", "Çekim/a+b.txt")) != "original")
                throw new Exception("Nested file");
            using var range = new HttpRequestMessage(HttpMethod.Get, PathUrl("download", "Çekim/a+b.txt"));
            range.Headers.Range = new(1, 3);
            using var partial = await http.SendAsync(range);
            if (partial.StatusCode != HttpStatusCode.PartialContent || await partial.Content.ReadAsStringAsync() != "rig")
                throw new Exception("Byte range");
            File.WriteAllText(Path.Combine(root.FullName, "new.txt"), "new");
            if (!(await http.GetStringAsync(session.Address + "/entries")).Contains("new.txt")) throw new Exception("New file is missing");
            foreach (var path in new[] { "../private.txt", "..\\private.txt", "C:/private.txt", "private.txt:stream" })
            {
                using var outside = await http.GetAsync(PathUrl("download", path));
                if (outside.StatusCode != HttpStatusCode.NotFound) throw new Exception("Path escaped shared folder");
            }
            using var write = await http.PostAsync(PathUrl("download", "new.txt"), null);
            if (write.IsSuccessStatusCode) throw new Exception("Share allowed writes");
            var noToken = new UriBuilder(session.Address) { Path = "/entries" }.Uri;
            using var denied = await http.GetAsync(noToken);
            if (denied.StatusCode != HttpStatusCode.NotFound) throw new Exception("Share token is required");
        }
        finally { await session.Server.StopAsync(); await session.Server.DisposeAsync(); }
        try { using var closed = await http.GetAsync(session.Address); throw new Exception("Share remained accessible"); }
        catch (HttpRequestException) { }
        Console.WriteLine("PASS live folder: nested entries, range, new files, read-only, path isolation, token and shutdown");
    }
}
