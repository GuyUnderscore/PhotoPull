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

    static readonly Color Accent = Color.FromArgb(0, 103, 192);
    static readonly Color Page = Color.FromArgb(32, 32, 32);
    static readonly Color Card = Color.FromArgb(44, 44, 44);

    readonly Label _status = new() { AutoSize = false, Dock = DockStyle.Top, Height = 34, Font = new Font("Segoe UI Semibold", 12f), TextAlign = ContentAlignment.MiddleLeft };
    readonly TextBox _folder = new() { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle, Font = new Font("Segoe UI", 10.5f), BackColor = Color.FromArgb(58, 58, 58), ForeColor = Color.White };
    readonly Button _browse = Flat("Change…", 100);
    readonly Button _open = Flat("Open folder", 110);
    static readonly string PrefsFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PhotoPull", "folder.txt");
    readonly Button _go = new() { Text = "Transfer all", Dock = DockStyle.Top, Height = 48, Font = new Font("Segoe UI Semibold", 12f), FlatStyle = FlatStyle.Flat, BackColor = Accent, ForeColor = Color.White, Cursor = Cursors.Hand };
    readonly DarkBar _bar = new() { Dock = DockStyle.Top, Height = 10 };
    readonly Label _progress = new() { AutoSize = false, Dock = DockStyle.Top, Height = 30, ForeColor = Color.FromArgb(160, 160, 160), TextAlign = ContentAlignment.MiddleLeft, Text = "Nothing copied yet." };
    readonly TextBox _log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font("Cascadia Mono", 9f), BorderStyle = BorderStyle.None, BackColor = Card, ForeColor = Color.FromArgb(200, 200, 200) };

    static Button Flat(string text, int width) => new()
    {
        Text = text, Dock = DockStyle.Right, Width = width, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(62, 62, 62), ForeColor = Color.White, Cursor = Cursors.Hand,
        FlatAppearance = { BorderColor = Color.FromArgb(85, 85, 85) },
    };

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int on = 1;
        DwmSetWindowAttribute(Handle, 20, ref on, 4);   // dark title bar
    }

    [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int SetWindowTheme(IntPtr hwnd, string? app, string? id);

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        SetWindowTheme(_log.Handle, "DarkMode_Explorer", null);   // dark scrollbar
    }

    static Panel Gap(int h) => new() { Dock = DockStyle.Top, Height = h };
    readonly System.Windows.Forms.Timer _poll = new() { Interval = 2000 };

    volatile bool _busy;
    volatile bool _cancel;

    public MainForm()
    {
        Text = "PhotoPull";
        Width = 760; Height = 600;
        MinimumSize = new Size(560, 480);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 10f);
        BackColor = Page;
        ForeColor = Color.FromArgb(235, 235, 235);
        _go.FlatAppearance.BorderSize = 0;

        _folder.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "iPhone");
        try { if (File.Exists(PrefsFile)) _folder.Text = File.ReadAllText(PrefsFile).Trim(); } catch { }

        // Header band
        var header = new Panel { Dock = DockStyle.Top, Height = 78, BackColor = Color.FromArgb(25, 25, 25), Padding = new Padding(22, 12, 22, 10) };
        header.Controls.Add(new Label { Text = "Copy every photo and video from your iPhone over the USB cable — originals, no iCloud.", Dock = DockStyle.Top, Height = 22, ForeColor = Color.FromArgb(160, 160, 160) });
        header.Controls.Add(new Label { Text = "📷  PhotoPull", Dock = DockStyle.Top, Height = 34, Font = new Font("Segoe UI Semibold", 17f), ForeColor = Color.White });

        // Main card: status, folder, button, progress
        var card = new Panel { Dock = DockStyle.Top, Height = 236, BackColor = Card, Padding = new Padding(20, 14, 20, 10) };
        var folderRow = new Panel { Dock = DockStyle.Top, Height = 30 };
        folderRow.Controls.Add(_folder);
        folderRow.Controls.Add(Gap(0));
        folderRow.Controls.Add(_browse);
        folderRow.Controls.Add(_open);
        var folderLabel = new Label { Text = "Save to", Dock = DockStyle.Top, Height = 24, ForeColor = Color.FromArgb(160, 160, 160) };
        card.Controls.Add(_progress);
        card.Controls.Add(_bar);
        card.Controls.Add(Gap(14));
        card.Controls.Add(_go);
        card.Controls.Add(Gap(16));
        card.Controls.Add(folderRow);
        card.Controls.Add(folderLabel);
        card.Controls.Add(Gap(6));
        card.Controls.Add(_status);

        // Log card
        var logCard = new Panel { Dock = DockStyle.Fill, BackColor = Card, Padding = new Padding(20, 6, 8, 10) };
        logCard.Controls.Add(_log);
        logCard.Controls.Add(new Label { Text = "Activity", Dock = DockStyle.Top, Height = 24, ForeColor = Color.FromArgb(160, 160, 160) });

        var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16) };
        body.Controls.Add(logCard);
        body.Controls.Add(Gap(12));
        body.Controls.Add(card);

        // Docked controls stack in reverse order of adding.
        Controls.Add(body);
        Controls.Add(header);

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
        var color = text.Contains('✔') ? Color.FromArgb(108, 203, 95) : text.StartsWith("iPhone found") ? Color.FromArgb(252, 185, 0) : Color.FromArgb(255, 99, 97);
        if (!_busy) Ui(() => { _status.Text = "●  " + text; _status.ForeColor = color; });
    }

    // ---------- transfer ----------

    void StartTransfer()
    {
        var dest = _folder.Text.Trim();
        if (dest.Length == 0) { MessageBox.Show(this, "Choose a folder first."); return; }
        try { Directory.CreateDirectory(Path.GetDirectoryName(PrefsFile)!); File.WriteAllText(PrefsFile, dest); } catch { }
        _busy = true; _cancel = false;
        _status.ForeColor = Color.FromArgb(96, 205, 255);
        _go.Text = "Stop";
        _go.BackColor = Color.Firebrick;
        _browse.Enabled = false; _folder.Enabled = false;
        _ = Task.Run(() =>
        {
            try { Transfer(dest); }
            catch (Exception e) { Log("ERROR: " + e.Message); Ui(() => _status.Text = "Transfer failed – see log."); }
            finally
            {
                _busy = false;
                Ui(() => { _go.Text = "Transfer all"; _go.BackColor = Accent; _go.Enabled = true; _browse.Enabled = true; _folder.Enabled = true; });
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

        // Half-written files from an earlier run that was stopped or crashed.
        foreach (var leftover in Directory.EnumerateFiles(dest, "*.part", SearchOption.AllDirectories))
            try { File.Delete(leftover); } catch { }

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
                        catch (Exception e)
                        {
                            if (e is not SaveException) { tunnel?.Dispose(); tunnel = null; }   // stream may be mid-file
                            Interlocked.Increment(ref failed);
                            Log($"Failed {item.Name}: {e.Message}");
                            break;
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
        Ui(() => { _status.Text = summary; _status.ForeColor = _cancel ? Color.FromArgb(252, 185, 0) : Color.FromArgb(108, 203, 95); });
    }

    /// Returns null on success or the phone's error message. Throws on connection problems.
    static string? Download(NetworkStream s, Item item, string dest, ref long bytes)
    {
        var when = DateTimeOffset.FromUnixTimeSeconds(item.Date).LocalDateTime;
        var dir = Path.Combine(dest, when.ToString("yyyy-MM"));
        Directory.CreateDirectory(dir);
        // Several workers save at once and iPhones reuse names (IMG_0001.HEIC), so claim the name under a lock.
        string? path;
        lock (Reserved)
        {
            path = UniquePath(dir, FileName(item, when), item.Size);
            if (path == null) return null;   // same file is already there
            Reserved.Add(path);
        }
        try { return Save(s, item, path, when, ref bytes); }
        finally { lock (Reserved) Reserved.Remove(path); }
    }

    static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase);

    /// Some library items have no file name; saving those as "" would target the month folder itself.
    static string FileName(Item item, DateTime when)
    {
        var name = Safe(item.Name ?? "").Trim().TrimEnd('.', ' ');
        if (Path.GetFileNameWithoutExtension(name).Length == 0)
            name = $"IMG_{when:yyyyMMdd_HHmmss}_{item.R}{Path.GetExtension(name)}";
        return name;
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

/// Flat dark progress bar (the Windows one is always light).
sealed class DarkBar : Control
{
    int _max = 100, _value;
    public DarkBar() { DoubleBuffered = true; SetStyle(ControlStyles.ResizeRedraw, true); }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public int Maximum { get => _max; set { _max = Math.Max(1, value); Invalidate(); } }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public int Value { get => _value; set { _value = Math.Clamp(value, 0, _max); Invalidate(); } }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Color.FromArgb(62, 62, 62));
        int w = (int)(Width * (double)_value / _max);
        using var fill = new SolidBrush(Color.FromArgb(0, 120, 212));
        if (w > 0) e.Graphics.FillRectangle(fill, 0, 0, w, Height);
    }
}

/// A file problem on the PC (not the cable), so the worker shouldn't reconnect.
sealed class SaveException(string message) : Exception(message);
