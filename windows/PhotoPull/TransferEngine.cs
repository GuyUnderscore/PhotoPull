using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace PhotoPull;

public record Item(string Id, int R, string Name, long Date, long Size);

public enum PhoneState { NoService, NoPhone, AppClosed, Ready }

public readonly record struct TransferProgress(int Done, int Total, int Failed, long Bytes, long TotalBytes, TimeSpan Elapsed);

/// Copies the iPhone's library over the cable. The phone app (port 47830, reached through Apple's usbmux tunnel)
/// answers "LIST" with every file and "GET id index" with the file's bytes in chunks.
public sealed class TransferEngine
{
    public const int PhonePort = 47830;
    const int Workers = 4;
    const string ManifestName = ".photopull-done.txt";

    public event Action<string>? Log;
    public event Action<string>? Phase;
    public event Action<TransferProgress>? Progress;

    volatile bool _cancel;
    public bool Cancelled => _cancel;
    public void Cancel() => _cancel = true;

    public static PhoneState CheckPhone()
    {
        try
        {
            var devices = UsbMux.UsbDevices();
            if (devices.Count == 0) return PhoneState.NoPhone;
            using var t = UsbMux.Connect(devices[0], PhonePort);
            return t != null ? PhoneState.Ready : PhoneState.AppClosed;
        }
        catch { return PhoneState.NoService; }
    }

    /// Runs the whole transfer; returns a one-line summary. Throws for problems that stop it from starting.
    public (string Summary, bool Ok) Run(string dest)
    {
        Directory.CreateDirectory(dest);
        Phase?.Invoke("Getting the photo list from your iPhone…");

        var devices = UsbMux.UsbDevices();
        if (devices.Count == 0) throw new Exception("No iPhone plugged in.");
        int device = devices[0];

        List<Item> items;
        using (var t = UsbMux.Connect(device, PhonePort) ?? throw new Exception("PhotoPull isn't open on the iPhone. Open it and tap Start."))
        {
            t.ReceiveTimeout = 300_000;   // big libraries take a while to list
            var s = t.GetStream();
            s.Write(Encoding.UTF8.GetBytes("LIST\n"));
            int len = (int)ReadU32(s);
            var json = new byte[len];
            s.ReadExactly(json);
            items = JsonSerializer.Deserialize<List<Item>>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
        }

        // Half-written files from an earlier run that was stopped or crashed.
        foreach (var leftover in Directory.EnumerateFiles(dest, "*.part", SearchOption.AllDirectories))
            try { File.Delete(leftover); } catch { }

        var manifestPath = Path.Combine(dest, ManifestName);
        var done = File.Exists(manifestPath) ? new HashSet<string>(File.ReadAllLines(manifestPath)) : new HashSet<string>();
        var todo = items.Where(i => !done.Contains(Key(i))).ToList();
        long totalBytes = todo.Sum(i => i.Size);
        Log?.Invoke($"iPhone has {items.Count:N0} files. {items.Count - todo.Count:N0} already copied, {todo.Count:N0} to copy ({Fmt(totalBytes)}).");
        if (todo.Count == 0) return ("Everything is already copied.", true);

        var queue = new ConcurrentQueue<Item>(todo);
        var manifestLock = new object();
        using var manifest = new StreamWriter(manifestPath, append: true) { AutoFlush = true };
        int copied = 0, failed = 0;
        long bytes = 0;
        var clock = Stopwatch.StartNew();
        Phase?.Invoke("Copying");
        Progress?.Invoke(new(0, todo.Count, 0, 0, totalBytes, TimeSpan.Zero));

        void Worker()
        {
            TcpClient? tunnel = null;
            try
            {
                while (!_cancel && queue.TryDequeue(out var item))
                {
                    for (int attempt = 0; ; attempt++)
                    {
                        try
                        {
                            tunnel ??= UsbMux.Connect(device, PhonePort) ?? throw new IOException("Lost connection to the iPhone app.");
                            tunnel.ReceiveTimeout = 120_000;
                            string? error = Download(tunnel.GetStream(), item, dest, ref bytes);
                            if (error == null)
                            {
                                lock (manifestLock) manifest.WriteLine(Key(item));
                                Interlocked.Increment(ref copied);
                            }
                            else
                            {
                                Interlocked.Increment(ref failed);
                                Log?.Invoke($"Skipped {item.Name}: {error}");
                            }
                            break;
                        }
                        catch (Exception e) when (e is IOException or SocketException)
                        {
                            tunnel?.Dispose(); tunnel = null;
                            if (attempt >= 2 || _cancel) { Interlocked.Increment(ref failed); Log?.Invoke($"Failed {item.Name}: {e.Message}"); break; }
                            Thread.Sleep(1000);
                        }
                        catch (Exception e)
                        {
                            if (e is not SaveException) { tunnel?.Dispose(); tunnel = null; }   // stream may be mid-file
                            Interlocked.Increment(ref failed);
                            Log?.Invoke($"Failed {item.Name}: {e.Message}");
                            break;
                        }
                    }
                    Progress?.Invoke(new(copied + failed, todo.Count, failed, Interlocked.Read(ref bytes), totalBytes, clock.Elapsed));
                }
            }
            finally { tunnel?.Dispose(); }
        }

        var threads = Enumerable.Range(0, Workers).Select(_ => new Thread(Worker) { IsBackground = true }).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());

        if (_cancel) return ($"Paused after copying {copied:N0} files. Click Transfer all to continue.", true);
        return ($"Copied {copied:N0} files ({Fmt(bytes)}) in {clock.Elapsed:h\\:mm\\:ss}." + (failed > 0 ? $" {failed:N0} skipped — see Activity." : ""), failed == 0);
    }

    // ---------- one file ----------

    static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase);

    /// Returns null on success or the phone's error message. Throws on connection problems.
    static string? Download(NetworkStream s, Item item, string dest, ref long bytes)
    {
        var when = DateTimeOffset.FromUnixTimeSeconds(item.Date).LocalDateTime;
        // Several workers save at once and iPhones reuse names (IMG_0001.HEIC), so claim the name under a lock.
        string? path;
        lock (Reserved)
        {
            path = UniquePath(dest, FileName(item, when), item.Size);
            if (path == null) return null;   // same file is already there
            Reserved.Add(path);
        }
        try { return Save(s, item, path, when, ref bytes); }
        finally { lock (Reserved) Reserved.Remove(path); }
    }

    static string? Save(NetworkStream s, Item item, string path, DateTime when, ref long bytes)
    {
        var part = path + ".part";
        var buffer = new byte[1 << 20];
        using (var file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
        {
            s.Write(Encoding.UTF8.GetBytes($"GET\t{item.Id}\t{item.R}\n"));   // only once the file is open
            while (true)
            {
                uint n = ReadU32(s);
                if (n == 0) break;
                if (n == 0xFFFF_FFFF)
                {
                    var msg = new byte[ReadU32(s)];
                    s.ReadExactly(msg);
                    file.Close();
                    File.Delete(part);
                    return Encoding.UTF8.GetString(msg);
                }
                int left = (int)n;
                while (left > 0)
                {
                    int got = s.Read(buffer, 0, Math.Min(left, buffer.Length));
                    if (got <= 0) throw new IOException("iPhone disconnected.");
                    file.Write(buffer, 0, got);
                    left -= got;
                    Interlocked.Add(ref bytes, got);
                }
            }
        }
        // Antivirus or the search indexer can hold a brand-new file for a moment; wait and retry.
        for (int attempt = 0; ; attempt++)
        {
            try { File.Move(part, path, overwrite: false); break; }
            catch (Exception e) when ((e is IOException or UnauthorizedAccessException) && attempt < 10) { Thread.Sleep(300); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new SaveException($"couldn't save ({e.Message})"); }
        }
        try { File.SetCreationTime(path, when); File.SetLastWriteTime(path, when); } catch { }
        return null;
    }

    /// Some library items have no file name; saving those as "" would target the folder itself.
    static string FileName(Item item, DateTime when)
    {
        var name = Safe(item.Name ?? "").Trim().TrimEnd('.', ' ');
        if (Path.GetFileNameWithoutExtension(name).Length == 0)
            name = $"IMG_{when:yyyyMMdd_HHmmss}_{item.R}{Path.GetExtension(name)}";
        return name;
    }

    /// A free file name in `dir`; null when an identical-size file with that name is already there.
    static string? UniquePath(string dir, string name, long size)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (int i = 0; ; i++)
        {
            var path = Path.Combine(dir, i == 0 ? name : $"{stem} ({i}){ext}");
            if (Reserved.Contains(path)) continue;
            if (!File.Exists(path)) return path;
            if (size > 0 && new FileInfo(path).Length == size) return null;
        }
    }

    static uint ReadU32(Stream s)
    {
        Span<byte> b = stackalloc byte[4];
        s.ReadExactly(b);
        return BinaryPrimitives.ReadUInt32BigEndian(b);
    }

    static string Key(Item i) => i.Id + "\t" + i.R;
    static string Safe(string name) => string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    public static string Fmt(long b) => b switch
    {
        >= 1L << 30 => $"{b / (double)(1L << 30):0.00} GB",
        >= 1L << 20 => $"{b / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{b / 1024.0:0} KB",
        _ => $"{b} B",
    };
}

/// A file problem on the PC (not the cable), so the worker shouldn't reconnect.
public sealed class SaveException(string message) : Exception(message);
