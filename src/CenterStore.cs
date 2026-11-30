using System.IO;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;

internal sealed record CenterDevice(string Name, string Key, bool Organize = false);
internal sealed record TransferEvent(DateTimeOffset Time, string Device, string File, string Status)
{
    public string Label => $"{Time.LocalDateTime:g} · {Device} · {File} · {L.T(Status)}";
}
internal sealed record Outgoing(Guid Id, string Device, string Path, long Size, long Modified, string State, string? Copy = null)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string Label => $"{Name} · {Size:N0} {L.T("bayt")} · {L.T(State)}";
}

internal sealed class CenterStore : IDisposable
{
    internal readonly ConcurrentDictionary<Guid, CancellationTokenSource> Active = new();
    internal readonly ConcurrentDictionary<Guid, QueueProgress> Progress = new();
    internal readonly ConcurrentDictionary<Guid, QueueProgress> Incoming = new();
    internal Outgoing[] Outbox { get { lock (gate) return queue.ToArray(); } }

    internal void Cancel(Guid id)
    {
        if (Outbox.Any(item => item.Id == id)) State(id, "İptal edildi");
        if (Incoming.TryGetValue(id, out var row)) Incoming[id] = row with { Status = "İptal edildi" };
        if (Active.TryGetValue(id, out var request))
            try { request.Cancel(); } catch (ObjectDisposedException) { }
    }
    public const int KeepDays = 7;
    readonly FileStream owner;
    readonly object gate = new();
    readonly string root;
    readonly List<CenterDevice> devices;
    readonly List<Outgoing> queue;
    readonly List<TransferEvent> history;
    readonly Dictionary<string, CancellationTokenSource> lifetimes = [];
    public string Cache => Path.Combine(root, "parts");
    public CenterStore(string root)
    {
        this.root = root;
        Directory.CreateDirectory(Cache);
        owner = new FileStream(Path.Combine(root, "active.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        try
        {
            devices = Load<CenterDevice>("devices");
            foreach (var device in devices) lifetimes.Add(device.Key, new());
            queue = Load<Outgoing>("queue");
            history = Load<TransferEvent>("history");
            for (int i = 0; i < queue.Count; i++)
                if (queue[i].State == "Aktarılıyor") queue[i] = queue[i] with { State = "Yeniden dene" };
            Sweep();
        }
        catch { owner.Dispose(); throw; }
    }
    List<T> Load<T>(string name)
    {
        var path = Path.Combine(root, name + ".json");
        return File.Exists(path) ? JsonSerializer.Deserialize<List<T>>(File.ReadAllBytes(path))! : [];
    }
    void Save<T>(string name, List<T> list)
    {
        var path = Path.Combine(root, name + ".json");
        File.WriteAllBytes(path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(list));
        File.Move(path + ".tmp", path, true);
    }
    public void Sweep()
    {
        foreach (var file in new DirectoryInfo(Cache).EnumerateFiles("*", SearchOption.AllDirectories))
            if (file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-KeepDays))
                try { file.Delete(); } catch (IOException) { }
        lock (gate)
        {
            foreach (var item in queue.Where(item => item.State != "Aktarılıyor" && item.Copy is not null && File.Exists(item.Copy)))
                if (File.GetLastWriteTimeUtc(item.Copy!) < DateTime.UtcNow.AddDays(-KeepDays))
                    try { File.Delete(item.Copy!); } catch (IOException) { }
        }
    }
    public long CopiesSize => Directory.Exists(Path.Combine(root, "copies"))
        ? new DirectoryInfo(Path.Combine(root, "copies")).EnumerateFiles().Sum(file => file.Length) : 0;
    public TransferEvent[] History { get { lock (gate) return history.ToArray(); } }
    public void Record(string key, string file, string status)
    {
        lock (gate)
        {
            var device = devices.Find(d => d.Key == key);
            if (device is null) return;
            var updated = history.Prepend(new TransferEvent(DateTimeOffset.Now, device.Name, file, status)).Take(1000).ToList();
            Save("history", updated);
            history.Clear();
            history.AddRange(updated);
        }
    }
    public void Organize(string key, bool enabled)
    {
        lock (gate)
        {
            var updated = devices.Select(d => d.Key == key ? d with { Organize = enabled } : d).ToList();
            Save("devices", updated);
            devices.Clear();
            devices.AddRange(updated);
        }
    }
    public string Destination(string folder, string key, string name)
    {
        lock (gate)
        {
            var device = devices.Find(d => d.Key == key);
            if (device?.Organize != true) return folder;
            var category = System.IO.Path.GetExtension(name).ToLowerInvariant() switch
            {
                ".jpg" or ".jpeg" or ".png" or ".heic" or ".webp" => "Photos",
                ".mov" or ".mp4" => "Videos",
                ".pdf" or ".docx" or ".xlsx" => "Documents",
                _ => "Other"
            };
            var target = Path.Combine(folder, "Devices", key[..12], category);
            Directory.CreateDirectory(target);
            return target;
        }
    }
    public CenterDevice[] Devices { get { lock (gate) return devices.ToArray(); } }
    public CenterDevice Add(string name)
    {
        lock (gate)
        {
            name = name.Trim();
            if (name.Length is 0 or > 60 || devices.Any(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("Cihaza benzersiz bir ad verin.");
            var device = new CenterDevice(name, Convert.ToHexString(RandomNumberGenerator.GetBytes(24)));
            Save("devices", devices.Append(device).ToList());
            devices.Add(device);
            lifetimes.Add(device.Key, new());
            return device;
        }
    }
    public void Revoke(string key)
    {
        lock (gate)
        {
            Save("devices", devices.Where(d => d.Key != key).ToList());
            devices.RemoveAll(d => d.Key == key);
            if (lifetimes.Remove(key, out var lifetime)) { lifetime.Cancel(); lifetime.Dispose(); }
            Save("queue", queue.Where(q => q.Device != key).ToList());
            queue.RemoveAll(q => q.Device == key);
        }
    }
    public Outgoing[] Items(string key) { lock (gate) return queue.Where(q => q.Device == key).ToArray(); }
    public void Enqueue(string key, IEnumerable<string> paths, bool keepCopy = false)
    {
        lock (gate)
        {
            if (!devices.Any(d => d.Key == key)) throw new InvalidOperationException();
            var pending = new List<Outgoing>();
            try
            {
                foreach (var path in paths)
                {
                    var file = new FileInfo(path);
                    var id = Guid.NewGuid();
                    var copy = keepCopy ? Path.Combine(root, "copies", id.ToString("N")) : null;
                    pending.Add(new Outgoing(id, key, file.FullName, file.Length, file.LastWriteTimeUtc.Ticks, "Bekliyor", copy));
                    if (copy is null) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                    File.Copy(file.FullName, copy);
                    File.SetLastWriteTimeUtc(copy, DateTime.UtcNow);
                }
                Save("queue", queue.Concat(pending).ToList());
                queue.AddRange(pending);
            }
            catch
            {
                foreach (var item in pending)
                    if (item.Copy is not null) File.Delete(item.Copy);
                throw;
            }
        }
    }
    public void State(Guid id, string state)
    {
        lock (gate)
        {
            int i = queue.FindIndex(q => q.Id == id);
            if (i < 0 || queue[i].State == state) return;
            var revised = queue.ToList();
            revised[i] = queue[i] with { State = state };
            Save("queue", revised);
            queue[i] = revised[i];
            if (state != "Aktarılıyor") Record(queue[i].Device, queue[i].Name, state);
        }
    }
    public CancellationToken? Access(string key)
    {
        lock (gate) return lifetimes.TryGetValue(key, out var lifetime) ? lifetime.Token : null;
    }
    public void Dispose()
    {
        foreach (var lifetime in lifetimes.Values) lifetime.Dispose();
        owner.Dispose();
    }
}
