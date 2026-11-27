using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace PhotoPull;

public partial class MainWindow : Window
{
    static readonly string PrefsFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PhotoPull", "folder.txt");

    static readonly Brush Green = Frozen(Color.FromRgb(0x6C, 0xCB, 0x5F));
    static readonly Brush Amber = Frozen(Color.FromRgb(0xF5, 0xA5, 0x24));
    static readonly Brush Red = Frozen(Color.FromRgb(0xFF, 0x6B, 0x6B));

    readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(2) };
    TransferEngine? _engine;
    string _folder;
    bool _checking;

    public MainWindow()
    {
        var accent = Mix(SystemAccent(), Colors.White, 0.45);   // same as WebCast's dark theme
        Application.Current.Resources["AccentBrush"] = Frozen(accent);
        GlassCard.LiquidEnabled = false;   // flat Windows 11 cards, no glass sheen

        InitializeComponent();
        SourceInitialized += (_, _) => ApplyBackdrop();

        _folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "iPhone");
        try { if (File.Exists(PrefsFile)) _folder = File.ReadAllText(PrefsFile).Trim(); } catch { }
        FolderText.Text = _folder;

        Steps.ItemsSource = new[]
        {
            new { Number = 1, Text = "Plug in your iPhone with a USB cable and unlock it. Tap Trust if asked." },
            new { Number = 2, Text = "Open PhotoPull on the iPhone and tap Start." },
            new { Number = 3, Text = "Click Transfer all. Keep the app open on the phone until it's done." },
        };

        _poll.Tick += (_, _) => CheckPhone();
        _poll.Start();
        CheckPhone();
    }

    // ---------- phone status ----------

    async void CheckPhone()
    {
        if (_engine != null || _checking) return;
        _checking = true;
        var state = await Task.Run(TransferEngine.CheckPhone);
        _checking = false;
        if (_engine != null) return;

        switch (state)
        {
            case PhoneState.NoService:
                SetStatus(Red, "Apple's device service isn't running.");
                SetHero("", "Apple device support is missing", "Install Apple Devices from the Microsoft Store (or iTunes), then reopen PhotoPull.");
                break;
            case PhoneState.NoPhone:
                SetStatus(Red, "No iPhone connected.");
                SetHero("", "Connect your iPhone", "Plug it in with a USB cable and unlock it. Tap Trust on the phone if it asks.");
                break;
            case PhoneState.AppClosed:
                SetStatus(Amber, "iPhone found. Open PhotoPull on it and tap Start.");
                SetHero("", "Open PhotoPull on your iPhone", "Tap Start in the app, then come back here.");
                break;
            case PhoneState.Ready:
                SetStatus(Green, "Connected and ready.");
                SetHero("", "Ready to copy", "Every photo and video on the iPhone will be copied to your folder. Already-copied files are skipped.");
                break;
        }
        GoButton.IsEnabled = state == PhoneState.Ready;
    }

    void SetStatus(Brush dot, string text)
    {
        StatusDot.Fill = dot;
        StatusText.Text = text;
    }

    void SetHero(string icon, string title, string hint)
    {
        HeroIcon.Text = icon;
        HeroTitle.Text = title;
        HeroHint.Text = hint;
    }

    // ---------- transfer ----------

    void Go_Click(object sender, RoutedEventArgs e)
    {
        if (_engine != null)
        {
            _engine.Cancel();
            GoButton.IsEnabled = false;
            GoButton.Content = "Stopping…";
            HeroHint.Text = "Finishing the files in progress…";
            return;
        }
        Start();
    }

    void Start()
    {
        var dest = _folder;
        try { Directory.CreateDirectory(Path.GetDirectoryName(PrefsFile)!); File.WriteAllText(PrefsFile, dest); } catch { }

        var engine = new TransferEngine();
        _engine = engine;
        engine.Log += line => Ui(() => Log(line));
        engine.Phase += phase => Ui(() => SetHero("", phase == "Copying" ? "Copying…" : phase, "Keep PhotoPull open on the iPhone until this finishes."));
        engine.Progress += p => Ui(() => ShowProgress(p));

        GoButton.Content = "Stop";
        GoButton.Style = (Style)FindResource("StandardButton");
        ChangeButton.IsEnabled = false;
        SetStatus((Brush)FindResource("AccentBrush"), "Copying over the cable…");
        Bar.Value = 0;

        Task.Run(() =>
        {
            string summary; bool ok;
            try { (summary, ok) = engine.Run(dest); }
            catch (Exception ex) { summary = ex.Message; ok = false; }
            Ui(() => Finish(engine, summary, ok));
        });
    }

    void Finish(TransferEngine engine, string summary, bool ok)
    {
        _engine = null;
        Log(summary);
        GoButton.Content = "Transfer all";
        GoButton.Style = (Style)FindResource("AccentButton");
        GoButton.IsEnabled = true;
        ChangeButton.IsEnabled = true;
        EtaStat.Text = "—";
        if (engine.Cancelled)
        {
            SetHero("", "Paused", summary);
            SetStatus(Amber, "Paused.");
        }
        else if (ok)
        {
            SetHero("", "All done", summary);
            SetStatus(Green, "Finished.");
            Bar.Value = Bar.Maximum;
        }
        else
        {
            SetHero("", "Some files didn't copy", summary);
            SetStatus(Amber, "Finished with problems.");
        }
        _poll.Stop();   // keep the result on screen; status checks resume after a minute
        var resume = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        resume.Tick += (_, _) => { resume.Stop(); if (_engine == null) { _poll.Start(); CheckPhone(); } };
        resume.Start();
    }

    void ShowProgress(TransferProgress p)
    {
        Bar.Maximum = Math.Max(1, p.Total);
        Bar.Value = p.Done;
        HeroTitle.Text = $"Copying {p.Done:N0} of {p.Total:N0}";
        double pct = p.Total == 0 ? 0 : 100.0 * p.Done / p.Total;
        PercentText.Text = $"{pct:0}%";
        ProgressText.Text = p.Failed > 0 ? $"{p.Failed:N0} skipped" : "Copying originals";
        FilesStat.Text = $"{p.Done:N0}";
        BytesStat.Text = TransferEngine.Fmt(p.Bytes);

        double secs = p.Elapsed.TotalSeconds;
        if (secs > 1 && p.Bytes > 0)
        {
            double speed = p.Bytes / secs;
            SpeedStat.Text = TransferEngine.Fmt((long)speed) + "/s";
            if (p.TotalBytes > p.Bytes)
            {
                var left = TimeSpan.FromSeconds((p.TotalBytes - p.Bytes) / speed);
                EtaStat.Text = left.TotalHours >= 1 ? $"{(int)left.TotalHours}h {left.Minutes}m" : left.TotalMinutes >= 1 ? $"{left.Minutes}m {left.Seconds:00}s" : $"{left.Seconds}s";
            }
        }
    }

    void Log(string line)
    {
        LogBox.AppendText((LogBox.Text.Length > 0 ? Environment.NewLine : "") + $"{DateTime.Now:HH:mm:ss}  {line}");
        LogBox.ScrollToEnd();
    }

    void Ui(Action a) => Dispatcher.BeginInvoke(a);

    // ---------- folder ----------

    void Change_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Where should the photos go?", InitialDirectory = Directory.Exists(_folder) ? _folder : null };
        if (dlg.ShowDialog(this) != true) return;
        _folder = dlg.FolderName;
        FolderText.Text = _folder;
        try { Directory.CreateDirectory(Path.GetDirectoryName(PrefsFile)!); File.WriteAllText(PrefsFile, _folder); } catch { }
    }

    void Open_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_folder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_folder}\"") { UseShellExecute = true });
    }

    // ---------- window chrome (same as WebCast) ----------

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);
    [StructLayout(LayoutKind.Sequential)] struct Margins { public int Left, Right, Top, Bottom; }

    /// Windows 11 Mica behind the window with a dark title bar; solid dark where Mica isn't available.
    void ApplyBackdrop()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        int dark = 1;
        DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));              // DWMWA_USE_IMMERSIVE_DARK_MODE
        int backdrop = 2;                                                    // DWMSBT_MAINWINDOW (Mica)
        bool mica = DwmSetWindowAttribute(hwnd, 38, ref backdrop, sizeof(int)) >= 0;
        var margins = mica ? new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 } : new Margins();
        DwmExtendFrameIntoClientArea(hwnd, ref margins);
        var bg = Color.FromRgb(0x20, 0x20, 0x20);
        if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target)
            target.BackgroundColor = mica ? Colors.Transparent : bg;
        if (!mica) Background = new SolidColorBrush(bg);
    }

    static Color SystemAccent()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
        if (key?.GetValue("AccentColor") is int abgr)
            return Color.FromRgb((byte)(abgr & 0xFF), (byte)((abgr >> 8) & 0xFF), (byte)((abgr >> 16) & 0xFF));
        return Color.FromRgb(0x00, 0x67, 0xC0);
    }

    static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
}
