using System.Diagnostics;
using System.IO;

internal sealed record QueueProgress(Guid Id, string Device, string Name, long Bytes, long Total, double Rate, string Status, bool Receiving)
{
    public string Label
    {
        get
        {
            var direction = Receiving ? (L.IsEnglish ? "Incoming" : "Gelen") : (L.IsEnglish ? "Outgoing" : "Giden");
            var remaining = Rate > 0 && Total > 0 ? $" · ~{TimeSpan.FromSeconds(Math.Min(86399, Math.Max(0, Total - Bytes) / Rate)):hh\\:mm\\:ss}" : "";
            var amount = Total > 0 ? $"{Bytes:N0}/{Total:N0}" : $"{Bytes:N0}";
            return $"{direction} · {Device} · {Name} · {amount} {L.T("bayt")} · {Rate / 1048576:F1} MiB/s{remaining} · {L.T(Status)}";
        }
    }
}

internal sealed class QueueDownloadStream(FileStream source, CenterStore store, Outgoing item) : Stream
{
    readonly Stopwatch clock = Stopwatch.StartNew();
    long sent;
    long lastReport = -250;
    public long EndOffset { get; private set; }
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => source.Length;
    public override long Position { get => source.Position; set => source.Position = value; }
    public override long Seek(long offset, SeekOrigin origin) => source.Seek(offset, origin);
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override int Read(byte[] buffer, int offset, int count) => Count(source.Read(buffer, offset, count));
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        => Count(await source.ReadAsync(buffer, cancellationToken));
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    int Count(int count)
    {
        EndOffset = source.Position;
        sent += count;
        if (clock.ElapsedMilliseconds - lastReport >= 250)
        {
            lastReport = clock.ElapsedMilliseconds;
            store.Progress[item.Id] = new(item.Id, item.Device, item.Name, EndOffset, item.Size,
                sent / Math.Max(.001, clock.Elapsed.TotalSeconds), "Aktarılıyor", false);
        }
        return count;
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) source.Dispose();
        base.Dispose(disposing);
    }
}
