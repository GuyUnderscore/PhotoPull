using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace PhotoPull;

static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}

record Item(string Id, int R, string Name, long Date, long Size);

sealed class MainForm : Form
{
    const int PhonePort = 47830;
    const int Workers = 4;
    const string ManifestName = ".photopull-done.txt";

    readonly Label _status = new() { AutoSize = false, Dock = DockStyle.Top, Height = 40, Font = new Font("Segoe UI", 12f, FontStyle.Bold), Padding = new Padding(0, 8, 0, 0) };
    readonly TextBox _folder = new() { Dock = DockStyle.Fill };
    readonly Button _browse = new() { Text = "Choose folder…", Dock = DockStyle.Right, Width = 130 };
    readonly Button _open = new() { Text = "Open folder", Dock = DockStyle.Right, Width = 110 };
    static readonly string PrefsFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PhotoPull", "folder.txt");
    readonly Button _go = new() { Text = "Transfer all", Dock = DockStyle.Top, Height = 44, Font = new Font("Segoe UI", 11f, FontStyle.Bold) };
    readonly ProgressBar _bar = new() { Dock = DockStyle.Top, Height = 24 };
    readonly Label _progress = new() { AutoSize = false, Dock = DockStyle.Top, Height = 28 };
    readonly TextBox _log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font("Consolas", 9f) };
    readonly System.Windows.Forms.Timer _poll = new() { Interval = 2000 };

    volatile bool _busy;
    volatile bool _cancel;

    public MainForm()
    {
        Text = "PhotoPull – iPhone photos over USB";
        Width = 720; Height = 520;
        Font = new Font("Segoe UI", 10f);
        Padding = new Padding(12);

        _folder.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "iPhone");
        try { if (File.Exists(PrefsFile)) _folder.Text = File.ReadAllText(PrefsFile).Trim(); } catch { }
        var folderRow = new Panel { Dock = DockStyle.Top, Height = 30 };
        folderRow.Controls.Add(_folder);
        folderRow.Controls.Add(_browse);
        folderRow.Controls.Add(_open);
        var folderLabel = new Label { Text = "Save photos to:", Dock = DockStyle.Top, Height = 22 };
        var gap1 = new Panel { Dock = DockStyle.Top, Height = 10 };
        var gap2 = new Panel { Dock = DockStyle.Top, Height = 10 };

        // Docked controls stack in reverse order of adding.
        Controls.Add(_log);
        Controls.Add(_progress);
        Controls.Add(_bar);
        Controls.Add(gap2);
        Controls.Add(_go);
        Controls.Add(gap1);
        Controls.Add(folderRow);
        Controls.Add(folderLabel);
        Controls.Add(_status);

        _browse.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { SelectedPath = _folder.Text, UseDescriptionForTitle = true, Description = "Where should the photos go?" };
            if (dlg.ShowDialog(this) == DialogResult.OK) _folder.Text = dlg.SelectedPath;
        };
        _open.Click += (_, _) =>
        {
            var dir = _folder.Text.Trim();
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        };
        _go.Click += (_, _) =>
        {
            if (_busy) { _cancel = true; _go.Enabled = false; _go.Text = "Stopping…"; return; }
            StartTransfer();
        };
        _poll.Tick += (_, _) => { if (!_busy) _ = Task.Run(CheckPhone); };
        _poll.Start();
        _ = Task.Run(CheckPhone);
        Log("1. Plug in the iPhone and unlock it (tap Trust if asked).");
        Log("2. Open PhotoPull on the iPhone and tap Start.");
        Log("3. Click Transfer all.");
    }

    // ---------- status ----------

    void CheckPhone()
    {
        string text;
        try
        {
            var devices = UsbMux.UsbDevices();
            if (devices.Count == 0) text = "No iPhone found. Plug it in with the cable and unlock it.";
            else
            {
                using var t = UsbMux.Connect(devices[0], PhonePort);
                text = t != null ? "iPhone connected ✔ Ready to transfer." : "iPhone found. Open PhotoPull on the iPhone and tap Start.";
            }
        }
        catch
        {
            text = "Apple's device service isn't running. Install Apple Devices or iTunes, then reopen this app.";
        }
        var color = text.Contains('✔') ? Color.ForestGreen : text.StartsWith("iPhone found") ? Color.DarkOrange : Color.Firebrick;
        if (!_busy) Ui(() => { _status.Text = text; _status.ForeColor = color; });
    }

    // ---------- transfer ----------

    void StartTransfer()
    {
        var dest = _folder.Text.Trim();
        if (dest.Length == 0) { MessageBox.Show(this, "Choose a folder first."); return; }
        try { Directory.CreateDirectory(Path.GetDirectoryName(PrefsFile)!); File.WriteAllText(PrefsFile, dest); } catch { }
        _busy = true; _cancel = false;
        _status.ForeColor = Color.RoyalBlue;
        _go.Text = "Stop";
        _browse.Enabled = false; _folder.Enabled = false;
        _ = Task.Run(() =>
        {
            try { Transfer(dest); }
            catch (Exception e) { Log("ERROR: " + e.Message); Ui(() => _status.Text = "Transfer failed – see log."); }
            finally
            {
                _busy = false;
                Ui(() => { _go.Text = "Transfer all"; _go.Enabled = true; _browse.Enabled = true; _folder.Enabled = true; });
            }
        });
    }

    void Transfer(string dest)
    {
        Directory.CreateDirectory(dest);
        Ui(() => _status.Text = "Getting the photo list from the iPhone…");

        var devices = UsbMux.UsbDevices();
        if (devices.Count == 0) throw new Exception("No iPhone plugged in.");
        int device = devices[0];

        List<Item> items;
        using (var t = UsbMux.Connect(device, PhonePort) ?? throw new Exception("PhotoPull isn't running on the iPhone. Open it and tap Start."))
        {
            t.ReceiveTimeout = 300_000;   // big libraries take a while to list
            var s = t.GetStream();
            s.Write(Encoding.UTF8.GetBytes("LIST\n"));
            int len = (int)ReadU32(s);
            var json = new byte[len];
            s.ReadExactly(json);
            items = JsonSerializer.Deserialize<List<Item>>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
        }

        var manifestPath = Path.Combine(dest, ManifestName);
        var done = File.Exists(manifestPath) ? new HashSet<string>(File.ReadAllLines(manifestPath)) : new HashSet<string>();
        var todo = items.Where(i => !done.Contains(Key(i))).ToList();
        long totalBytes = todo.Sum(i => i.Size);
        Log($"iPhone has {items.Count} files. {items.Count - todo.Count} already copied, {todo.Count} to copy ({Fmt(totalBytes)}).");
        if (todo.Count == 0) { Ui(() => { _status.Text = "Everything is already copied ✔"; _bar.Value = _bar.Maximum; }); return; }

        var queue = new ConcurrentQueue<Item>(todo);
        var manifestLock = new object();
        using var manifest = new StreamWriter(manifestPath, append: true) { AutoFlush = true };
        int copied = 0, failed = 0;
        long bytes = 0;
        var clock = Stopwatch.StartNew();
        Ui(() => { _bar.Maximum = todo.Count; _bar.Value = 0; _status.Text = "Copying…"; });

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
                                Log($"Skipped {item.Name}: {error}");
                            }
                            break;
                        }
                        catch (Exception e) when (e is IOException or SocketException)
                        {
                            tunnel?.Dispose(); tunnel = null;
                            if (attempt >= 2) { Interlocked.Increment(ref failed); Log($"Failed {item.Name}: {e.Message}"); break; }
                            Thread.Sleep(1000);
                        }
                    }
                    int n = copied + failed;
                    Ui(() =>
                    {
                        _bar.Value = Math.Min(n, _bar.Maximum);
                        double secs = Math.Max(clock.Elapsed.TotalSeconds, 0.1);
                        _progress.Text = $"{n} / {todo.Count} files   {Fmt(Interlocked.Read(ref bytes))} of {Fmt(totalBytes)}   {Fmt((long)(Interlocked.Read(ref bytes) / secs))}/s";
                    });
                }
            }
            finally { tunnel?.Dispose(); }
        }

        var threads = Enumerable.Range(0, Workers).Select(_ => new Thread(Worker) { IsBackground = true }).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());

        string summary = _cancel
            ? $"Stopped. Copied {copied} files this time. Click Transfer all to continue later."
            : $"Done ✔ Copied {copied} files ({Fmt(bytes)}) in {clock.Elapsed:mm\\:ss}." + (failed > 0 ? $" {failed} skipped – see log." : "");
        Log(summary);
        Ui(() => { _status.Text = summary; _status.ForeColor = _cancel ? Color.DarkOrange : Color.ForestGreen; });
    }

    /// Returns null on success or the phone's error message. Throws on connection problems.
    static string? Download(NetworkStream s, Item item, string dest, ref long bytes)
    {
        var when = DateTimeOffset.FromUnixTimeSeconds(item.Date).LocalDateTime;
        var dir = Path.Combine(dest, when.ToString("yyyy-MM"));
        Directory.CreateDirectory(dir);
        var path = UniquePath(dir, Safe(item.Name), item.Size);
        if (path == null) return null;   // same file is already there
        var part = path + ".part";

        s.Write(Encoding.UTF8.GetBytes($"GET\t{item.Id}\t{item.R}\n"));
        var buffer = new byte[1 << 20];
        using (var file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
        {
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
        File.Move(part, path, overwrite: true);
        try { File.SetCreationTime(path, when); File.SetLastWriteTime(path, when); } catch { }
        return null;
    }

    /// A free file name in `dir`; null when an identical-size file with that name is already there.
    static string? UniquePath(string dir, string name, long size)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (int i = 0; ; i++)
        {
            var path = Path.Combine(dir, i == 0 ? name : $"{stem} ({i}){ext}");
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

    static string Fmt(long b) => b switch
    {
        >= 1L << 30 => $"{b / (double)(1L << 30):0.00} GB",
        >= 1L << 20 => $"{b / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{b / 1024.0:0} KB",
        _ => $"{b} B",
    };

    void Log(string line) => Ui(() => _log.AppendText(line + Environment.NewLine));

    void Ui(Action a)
    {
        if (IsDisposed) return;
        try { if (InvokeRequired) BeginInvoke(a); else a(); } catch (ObjectDisposedException) { } catch (InvalidOperationException) { }
    }
}
