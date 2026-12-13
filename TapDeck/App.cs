using System.IO;
using System.Net.Sockets;
using System.Reflection;
using System.Windows;
using Microsoft.Win32;
using TapDeck.Services;
using Forms = System.Windows.Forms;

using DeckUpdates;

namespace TapDeck;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        Updater.Init("TapDeck", Paths.DataFolder, args, enabled: Environment.GetEnvironmentVariable("TAPDECK_DATA") is not { Length: > 0 });

        // one TapDeck per Windows user: a second start only brings the first one's window up
        using var mutex = new Mutex(true, @"Local\TapDeck-SingleInstance", out var first);
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\TapDeck-Show");
        if (!first)
        {
            show.Set();
            return;
        }

        var app = new App(startHidden: args.Contains("--tray", StringComparer.OrdinalIgnoreCase), show);
        app.Run();
    }
}

/// <summary>TapDeck: a tray app that serves the deck to paired phones, with a window to set the deck up.</summary>
internal sealed class App : Application
{
    public static string VersionText =>
        Assembly.GetExecutingAssembly().GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0";

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private readonly bool _startHidden;
    private readonly EventWaitHandle _show;
    private Forms.NotifyIcon? _tray;
    private MainWindow? _window;
    private bool _toldAboutTray;

    public static Server? Server { get; private set; }

    /// <summary>Why the server isn't running (port taken), or null.</summary>
    public static string? ServerProblem { get; private set; }

    public App(bool startHidden, EventWaitHandle show)
    {
        _startHidden = startHidden;
        _show = show;
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/TapDeck;component/Theme.xaml") });
        // a new version installs first (and restarts as it); otherwise the start goes on
        Updater.Start(this, e.Args, quiet: _startHidden, then: Begin);
    }

    private void Begin()
    {

        DispatcherUnhandledException += (_, args) =>
        {
            Log.Write(args.Exception, "UI");
            args.Handled = true;
        };

        try
        {
            Server = new Server(Dispatcher);
        }
        catch (SocketException)
        {
            ServerProblem = $"Port {Protocol.Port} is used by another program, so phones can't connect.";
        }

        // pages that show by themselves for the app in front
        FrontApp.Changed += LiveState.FrontChanged;
        DeckStore.Changed += LiveState.FrontChanged;
        FrontApp.Start();

        _window = new MainWindow();
        _window.Closing += (_, args) =>
        {
            if (_exiting) return;
            args.Cancel = true;
            _window.Hide();
            if (!_toldAboutTray)
            {
                _toldAboutTray = true;
                _tray?.ShowBalloonTip(3000, "TapDeck is still running",
                    "Your phones can still use the deck. Open TapDeck again from here, or right-click to exit.", Forms.ToolTipIcon.None);
            }
        };

        CreateTray();
        if (!_startHidden) ShowWindow();
        Updater.AfterStart(() => _window, quit: Quit);

        // another start of TapDeck asks this one to show its window
        var waiter = new Thread(() =>
        {
            while (true)
            {
                try { _show.WaitOne(); }
                catch (ObjectDisposedException) { return; }
                Dispatcher.BeginInvoke(ShowWindow);
            }
        }) { IsBackground = true, Name = "TapDeck show" };
        waiter.Start();
    }

    private bool _exiting;

    private void CreateTray()
    {
        var iconStream = GetResourceStream(new Uri("pack://application:,,,/Assets/icon.ico"))!.Stream;
        var menu = new Forms.ContextMenuStrip();
        TrayMenu.Style(menu);
        menu.Items.Add(TrayMenu.Item("Open TapDeck", TrayMenu.OpenGlyph, (_, _) => ShowWindow()));
        menu.Items.Add(TrayMenu.Item("Pair a phone…", TrayMenu.PhoneGlyph, (_, _) => { ShowWindow(); _window?.OpenPairing(); }));
        menu.Items.Add(TrayMenu.Item("Settings…", "\uE713", (_, _) => { ShowWindow(); _window?.ShowSettings(); }));
        menu.Items.Add(TrayMenu.Separator());
        menu.Items.Add(TrayMenu.Item("Exit", TrayMenu.ExitGlyph, (_, _) => Quit()));
        TrayMenu.Fit(menu);

        _tray = new Forms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(iconStream, Forms.SystemInformation.SmallIconSize),
            Text = "TapDeck",
            ContextMenuStrip = menu,
            Visible = true
        };
        _tray.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left) ShowWindow();
        };
    }

    public void ShowWindow()
    {
        if (_window is null) return;
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    public void Quit()
    {
        _exiting = true;
        Server?.Dispose();
        FrontApp.Stop();
        Pairing.Stop();
        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.Dispose();
        }
        _window?.Close();
        Shutdown();
    }

    /// <summary>Gives a window Windows' dark title bar (to match TapDeck's dark look).</summary>
    public static void DarkTitleBar(Window window) => window.SourceInitialized += (_, _) =>
    {
        try
        {
            var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            var on = DeckUpdates.Theme.TitleBarDark;
            DwmSetWindowAttribute(handle, 20, ref on, sizeof(int));   // DWMWA_USE_IMMERSIVE_DARK_MODE
        }
        catch { }
    };

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    // ---------- start with Windows ----------

    public static bool StartsWithWindows
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return key?.GetValue("TapDeck") is string;
            }
            catch { return false; }
        }
        set
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunKey);
                if (value && Environment.ProcessPath is { } exe && File.Exists(exe))
                    key.SetValue("TapDeck", $"\"{exe}\" --tray");
                else
                    key.DeleteValue("TapDeck", throwOnMissingValue: false);
            }
            catch { }
        }
    }
}
