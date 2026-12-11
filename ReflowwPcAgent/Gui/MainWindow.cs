using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Refloww.PcAgent.Gui;

/// <summary>One activity row (a test or a typed command the shop ran).</summary>
public sealed class ActivityItem : INotifyPropertyChanged
{
    public int Id { get; init; }
    public bool Typed { get; init; }
    public string Title { get; init; } = "";
    public DateTime StartedAt { get; init; } = DateTime.Now;

    CmdState _state = CmdState.Running; string _meta = ""; string? _error;
    public CmdState State { get => _state; set { _state = value; On(); On(nameof(Glyph)); On(nameof(GlyphBrush)); On(nameof(IsRunning)); } }
    public string Meta { get => _meta; set { _meta = value; On(); } }
    public string? Error { get => _error; set { _error = value; On(); On(nameof(HasError)); } }
    public bool HasError => !string.IsNullOrEmpty(_error);
    public bool IsRunning => _state == CmdState.Running;
    public string Glyph => _state switch { CmdState.Done => "✓", CmdState.Failed => "✕", CmdState.Stopped => "■", _ => "" };
    public IBrush GlyphBrush => _state switch { CmdState.Done => Pal.Green, CmdState.Failed => Pal.Red, _ => Pal.Muted };
    public FontFamily TitleFont => Typed ? Pal.Mono : FontFamily.Default;
    public string TitleText => Typed ? "> " + Title : Title;

    public event PropertyChangedEventHandler? PropertyChanged;
    void On([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

static class Pal
{
    public static readonly IBrush Bg = Brush.Parse("#F4F5F7");
    public static readonly IBrush Card = Brushes.White;
    public static readonly IBrush Border = Brush.Parse("#E5E7EB");
    public static readonly IBrush Ink = Brush.Parse("#111827");
    public static readonly IBrush Muted = Brush.Parse("#6B7280");
    public static readonly IBrush Faint = Brush.Parse("#9CA3AF");
    public static readonly IBrush Blue = Brush.Parse("#2563EB");
    public static readonly IBrush BlueSoft = Brush.Parse("#EFF6FF");
    public static readonly IBrush Green = Brush.Parse("#16A34A");
    public static readonly IBrush GreenSoft = Brush.Parse("#ECFDF5");
    public static readonly IBrush Red = Brush.Parse("#DC2626");
    public static readonly IBrush RedSoft = Brush.Parse("#FEF2F2");
    public static readonly IBrush Amber = Brush.Parse("#B45309");
    public static readonly IBrush AmberSoft = Brush.Parse("#FFFBEB");
    public static readonly IBrush Header = Brush.Parse("#0F172A");
    public static readonly FontFamily Mono = new("Cascadia Mono, Consolas, Menlo, monospace");
}

public sealed class MainWindow : Window
{
    readonly ObservableCollection<ActivityItem> _items = new();
    readonly Dictionary<int, ActivityItem> _byId = new();

    // Screens
    readonly Panel _host = new();
    Control _connectView = null!, _connectedView = null!, _endedView = null!;

    // Connect screen
    TextBox _shopBox = null!, _codeBox = null!;
    Button _connectBtn = null!;
    TextBlock _connectError = null!;

    // Connected screen
    TextBlock _shopLabel = null!, _ticketLabel = null!, _statusText = null!, _runningText = null!;
    Ellipse _statusDot = null!;
    Border _reconnectBanner = null!;
    TextBlock _emptyText = null!;

    // Ended screen
    TextBlock _endReason = null!, _endSummary = null!;

    CancellationTokenSource? _quit;
    Session? _session;
    bool _closingAfterDisconnect, _closed, _suppressAuto;
    string _lastShop = "";

    public MainWindow(string? shopArg, string? codeArg)
    {
        Title = "Refloww PC Agent";
        Width = 460; Height = 640; MinWidth = 400; MinHeight = 520;
        Background = Pal.Bg;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        try { Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://ReflowwPcAgent/icon.ico"))); } catch { }

        var root = new DockPanel();
        var header = BuildHeader();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        if (App.Rescue)
        {
            // Rescue USB: there is no desktop behind us, so fill the screen and keep the familiar card centred
            Title = "Refloww Rescue";
            WindowState = WindowState.Maximized;
            SystemDecorations = SystemDecorations.None;
            var bar = BuildRescueBar();
            DockPanel.SetDock(bar, Dock.Bottom);
            root.Children.Add(bar);
            _host.Width = 520; _host.HorizontalAlignment = HorizontalAlignment.Center;
        }
        root.Children.Add(_host);
        Content = root;

        _connectView = BuildConnect();
        _connectedView = BuildConnected();
        _endedView = BuildEnded();
        _host.Children.Add(_connectView);
        _host.Children.Add(_connectedView);
        _host.Children.Add(_endedView);
        Show(_connectView);

        var cfg = AgentConfig.Load();
        _shopBox.Text = shopArg ?? (cfg.Shop != null ? Connector.Display(cfg.Shop) : "");
        _suppressAuto = true;
        if (!string.IsNullOrEmpty(codeArg)) _codeBox.Text = codeArg;
        _suppressAuto = false;

        HookEngine();
        Opened += (_, _) =>
        {
            _codeBox.Focus(); // rf-pcdiag-v4 — code first; the shop is found from it
            if (!string.IsNullOrEmpty(shopArg) && !string.IsNullOrEmpty(codeArg)) _ = Connect();
        };
        Closing += OnClosing;
        Closed += (_, _) => _closed = true;
    }

    // ─── Layout helpers ─────────────────────────────────────────────────
    static Border Card(Control child, double pad = 22) => new()
    {
        Background = Pal.Card, CornerRadius = new CornerRadius(14), BorderBrush = Pal.Border, BorderThickness = new Thickness(1),
        Padding = new Thickness(pad), Child = child,
    };

    static TextBlock Label(string t) => new() { Text = t, FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = Pal.Muted, Margin = new Thickness(0, 14, 0, 6) };

    static Button PrimaryButton(string text) => new()
    {
        Content = text, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
        Height = 46, FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White, Background = Pal.Blue,
        CornerRadius = new CornerRadius(10),
    };

    static Button SecondaryButton(string text, IBrush? fg = null) => new()
    {
        Content = text, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Height = 38, Padding = new Thickness(16, 0),
        FontWeight = FontWeight.SemiBold, Foreground = fg ?? Pal.Ink, Background = Brushes.White,
        BorderBrush = Pal.Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
    };

    void Show(Control view)
    {
        foreach (var c in _host.Children) c.IsVisible = c == view;
    }

    Control BuildHeader()
    {
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(new Border
        {
            Width = 26, Height = 26, CornerRadius = new CornerRadius(7), Background = Pal.Blue,
            Child = new TextBlock { Text = "R", Foreground = Brushes.White, FontWeight = FontWeight.Bold, FontSize = 15, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        });
        title.Children.Add(new TextBlock { Text = "Refloww", Foreground = Brushes.White, FontWeight = FontWeight.Bold, FontSize = 16, VerticalAlignment = VerticalAlignment.Center });
        title.Children.Add(new TextBlock { Text = App.Rescue ? "Rescue" : "PC Agent", Foreground = Brush.Parse("#94A3B8"), FontSize = 16, VerticalAlignment = VerticalAlignment.Center });

        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        g.Children.Add(title);
        var ver = new TextBlock { Text = "v" + AgentInfo.Version, Foreground = Brush.Parse("#64748B"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(ver, 1);
        g.Children.Add(ver);
        return new Border { Background = Pal.Header, Padding = new Thickness(20, 14), Child = g };
    }

    // ─── Rescue USB bottom bar: network status + the things a desktop would normally give you ──────────
    TextBlock _netText = null!;
    Ellipse _netDot = null!;

    Control BuildRescueBar()
    {
        _netDot = new Ellipse { Width = 10, Height = 10, Fill = Pal.Faint, VerticalAlignment = VerticalAlignment.Center };
        _netText = new TextBlock { Text = "Checking the network…", FontSize = 13, Foreground = Pal.Muted, VerticalAlignment = VerticalAlignment.Center };
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(_netDot); left.Children.Add(_netText);

        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var cmd = SecondaryButton("Command Prompt"); cmd.Click += (_, _) => Launch("cmd.exe", "");
        var reboot = SecondaryButton("Restart"); reboot.Click += (_, _) => Launch("wpeutil.exe", "reboot");
        var off = SecondaryButton("Shut down"); off.Click += (_, _) => Launch("wpeutil.exe", "shutdown");
        right.Children.Add(cmd); right.Children.Add(reboot); right.Children.Add(off);

        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        g.Children.Add(left); Grid.SetColumn(right, 1); g.Children.Add(right);

        void Tick()
        {
            string ip = "";
            try
            {
                foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up || ni.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback) continue;
                    foreach (var a in ni.GetIPProperties().UnicastAddresses)
                        if (a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !a.Address.ToString().StartsWith("169.254.")) { ip = a.Address.ToString(); break; }
                    if (ip != "") break;
                }
            }
            catch { }
            _netDot.Fill = ip != "" ? Pal.Green : Pal.Red;
            _netText.Text = ip != "" ? "Network connected · " + ip : "No network — plug in an Ethernet cable (Wi-Fi rarely works from a rescue stick)";
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) => Tick();
        Opened += (_, _) => { Tick(); timer.Start(); };
        Closed += (_, _) => timer.Stop();

        return new Border { Background = Brushes.White, BorderBrush = Pal.Border, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(20, 10), Child = g };
    }

    static void Launch(string exe, string args)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, args) { UseShellExecute = false }); } catch { }
    }

    // ─── Connect screen ─────────────────────────────────────────────────
    Control BuildConnect()
    {
        var s = new StackPanel();
        s.Children.Add(new TextBlock { Text = "Connect this computer", FontSize = 20, FontWeight = FontWeight.Bold, Foreground = Pal.Ink });
        s.Children.Add(new TextBlock { Text = "Enter the 6-digit code shown on the repair ticket.", FontSize = 13, Foreground = Pal.Muted, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap });

        s.Children.Add(Label("Shop address (optional — found from the code)")); // rf-pcdiag-v4
        _shopBox = new TextBox { Watermark = "yourshop.refloww.app", FontSize = 14, Height = 40, VerticalContentAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(8) };
        s.Children.Add(_shopBox);

        s.Children.Add(Label("Pairing code"));
        _codeBox = new TextBox
        {
            Watermark = "000000", MaxLength = 6, FontSize = 32, Height = 64, FontFamily = Pal.Mono, LetterSpacing = 10,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(10),
        };
        _codeBox.TextChanged += (_, _) =>
        {
            var t = _codeBox.Text ?? "";
            var digits = new string(t.Where(char.IsDigit).Take(6).ToArray());
            if (digits != t) { _codeBox.Text = digits; _codeBox.CaretIndex = digits.Length; }
            _connectError.IsVisible = false;
            // Auto-connect only when the person typed/pasted the 6th digit (not when prefilled)
            if (digits.Length == 6 && !_suppressAuto && _codeBox.IsKeyboardFocusWithin && _connectBtn.IsEnabled) _ = Connect(); // rf-pcdiag-v4 — shop may be empty; Connect() resolves it
        };
        s.Children.Add(_codeBox);

        _connectError = new TextBlock { Foreground = Pal.Red, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), IsVisible = false };
        s.Children.Add(_connectError);

        _connectBtn = PrimaryButton("Connect");
        _connectBtn.Margin = new Thickness(0, 18, 0, 0);
        _connectBtn.Click += (_, _) => _ = Connect();
        s.Children.Add(_connectBtn);

        var outer = new StackPanel { Margin = new Thickness(20), Spacing = 14 };
        if (!Sys.IsAdmin())
        {
            outer.Children.Add(new Border
            {
                Background = Pal.AmberSoft, BorderBrush = Brush.Parse("#FCD34D"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10),
                Child = new TextBlock
                {
                    Text = OperatingSystem.IsWindows()
                        ? "Not running as administrator. Drive health and some tests will be limited. Close this and right-click → Run as administrator."
                        : "Not running as root. Some tests will be limited.",
                    Foreground = Pal.Amber, FontSize = 12, TextWrapping = TextWrapping.Wrap,
                },
            });
        }
        outer.Children.Add(Card(s));
        outer.Children.Add(new TextBlock
        {
            Text = App.Rescue
                ? "Rescue mode: this PC was started from the Refloww Rescue USB. Type the code from the ticket and the shop console takes it from there."
                : "Your repair shop can run diagnostics only while this window is open and connected. Everything they run is listed here.",
            FontSize = 12, Foreground = Pal.Faint, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 0),
        });

        KeyDown += (_, e) => { if (e.Key == Key.Enter && _connectView.IsVisible) _ = Connect(); };
        return new ScrollViewer { Content = outer };
    }

    async Task Connect()
    {
        if (!_connectBtn.IsEnabled) return;
        _connectBtn.IsEnabled = false; _connectBtn.Content = "Connecting…";
        _connectError.IsVisible = false;
        try
        {
            // rf-pcdiag-v4 — shop box empty: the root domain tells us which shop owns the code (one generic agent for every shop)
            if (string.IsNullOrWhiteSpace(_shopBox.Text))
            {
                _connectBtn.Content = "Finding your shop…";
                var found = await Connector.Resolve(_codeBox.Text ?? "", CancellationToken.None);
                if (found == null) { ShowError("Couldn't find a shop for that code. Check the code, or type the shop address (e.g. yourshop.refloww.app)."); return; }
                _shopBox.Text = Connector.Display(found);
            }
            var r = await Connector.Pair(_shopBox.Text ?? "", _codeBox.Text ?? "", CancellationToken.None);
            if (!r.Ok) { ShowError(r.Error ?? "Pairing failed."); return; }

            _lastShop = Connector.Display(r.Shop);
            _shopLabel.Text = _lastShop;
            _ticketLabel.Text = r.Ticket;
            _ticketLabel.IsVisible = r.Ticket != "";
            _items.Clear(); _byId.Clear();
            UpdateRunning();
            SetConnected(true);
            Show(_connectedView);

            _quit = new CancellationTokenSource();
            _session = new Session(r.Api!, _quit);
            var session = _session;
            var reason = await Task.Run(async () => { await session.Run(); return session.EndReason; });
            SessionEnded(reason);
        }
        catch (Exception ex) { ShowError(ex.Message); }
        finally { _connectBtn.IsEnabled = true; _connectBtn.Content = "Connect"; }
    }

    void ShowError(string msg) { _connectError.Text = msg; _connectError.IsVisible = true; _codeBox.SelectAll(); _codeBox.Focus(); }

    // ─── Connected screen ───────────────────────────────────────────────
    Control BuildConnected()
    {
        // Status card
        _statusDot = new Ellipse { Width = 10, Height = 10, Fill = Pal.Green, VerticalAlignment = VerticalAlignment.Center };
        _statusText = new TextBlock { Text = "Connected", FontWeight = FontWeight.Bold, FontSize = 15, Foreground = Pal.Ink, VerticalAlignment = VerticalAlignment.Center };
        var statusRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        statusRow.Children.Add(_statusDot); statusRow.Children.Add(_statusText);

        _shopLabel = new TextBlock { FontSize = 13, Foreground = Pal.Muted };
        _ticketLabel = new TextBlock { FontSize = 13, Foreground = Pal.Ink, FontWeight = FontWeight.SemiBold };
        var info = new StackPanel { Spacing = 3 };
        info.Children.Add(statusRow);
        info.Children.Add(_shopLabel);
        info.Children.Add(_ticketLabel);

        var disconnect = SecondaryButton("Disconnect", Pal.Red);
        disconnect.VerticalAlignment = VerticalAlignment.Center;
        disconnect.Click += (_, _) => _quit?.Cancel();

        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        top.Children.Add(info);
        Grid.SetColumn(disconnect, 1); top.Children.Add(disconnect);

        _reconnectBanner = new Border
        {
            Background = Pal.AmberSoft, CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 8), Margin = new Thickness(0, 14, 0, 0), IsVisible = false,
            Child = new TextBlock { Text = "Connection lost - reconnecting…", Foreground = Pal.Amber, FontSize = 12, FontWeight = FontWeight.SemiBold },
        };
        var statusStack = new StackPanel();
        statusStack.Children.Add(top);
        statusStack.Children.Add(_reconnectBanner);

        // Activity list
        _runningText = new TextBlock { FontSize = 12, Foreground = Pal.Blue, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var actHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(4, 0, 4, 8) };
        actHeader.Children.Add(new TextBlock { Text = "ACTIVITY", FontSize = 11, FontWeight = FontWeight.Bold, Foreground = Pal.Faint, LetterSpacing = 1 });
        Grid.SetColumn(_runningText, 1); actHeader.Children.Add(_runningText);

        var list = new ItemsControl { ItemsSource = _items, ItemTemplate = new FuncDataTemplate<ActivityItem>((_, _) => BuildRow()) };
        _emptyText = new TextBlock
        {
            Text = "Waiting for the shop to run a test…", Foreground = Pal.Faint, FontSize = 13,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 40),
        };
        var listPanel = new Panel();
        listPanel.Children.Add(new ScrollViewer { Content = list, Padding = new Thickness(0, 0, 4, 0) });
        listPanel.Children.Add(_emptyText);
        var listCard = Card(listPanel, 6);

        var footer = new TextBlock
        {
            Text = "Typed commands are approved by a shop manager and logged on the ticket. Click Disconnect or close this window to stop at any time.",
            FontSize = 11, Foreground = Pal.Faint, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 10, 4, 0),
        };

        var dock = new DockPanel { Margin = new Thickness(20) };
        var statusCard = Card(statusStack, 18); statusCard.Margin = new Thickness(0, 0, 0, 16);
        DockPanel.SetDock(statusCard, Dock.Top); dock.Children.Add(statusCard);
        DockPanel.SetDock(actHeader, Dock.Top); dock.Children.Add(actHeader);
        DockPanel.SetDock(footer, Dock.Bottom); dock.Children.Add(footer);
        dock.Children.Add(listCard);
        return dock;
    }

    static Control BuildRow()
    {
        // Glyph or spinner
        var glyph = new TextBlock { FontSize = 14, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        glyph.Bind(TextBlock.TextProperty, new Binding(nameof(ActivityItem.Glyph)));
        glyph.Bind(TextBlock.ForegroundProperty, new Binding(nameof(ActivityItem.GlyphBrush)));
        var spinner = new ProgressBar { IsIndeterminate = true, Width = 18, Height = 4, MinWidth = 18, VerticalAlignment = VerticalAlignment.Center, Foreground = Pal.Blue };
        spinner.Bind(Visual.IsVisibleProperty, new Binding(nameof(ActivityItem.IsRunning)));
        var icon = new Panel { Width = 22, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 10, 0) };
        icon.Children.Add(glyph); icon.Children.Add(spinner);

        var title = new TextBlock { FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = Pal.Ink, TextWrapping = TextWrapping.Wrap };
        title.Bind(TextBlock.TextProperty, new Binding(nameof(ActivityItem.TitleText)));
        title.Bind(TextBlock.FontFamilyProperty, new Binding(nameof(ActivityItem.TitleFont)));
        var meta = new TextBlock { FontSize = 11, Foreground = Pal.Muted };
        meta.Bind(TextBlock.TextProperty, new Binding(nameof(ActivityItem.Meta)));
        var err = new TextBlock { FontSize = 11, Foreground = Pal.Red, TextWrapping = TextWrapping.Wrap };
        err.Bind(TextBlock.TextProperty, new Binding(nameof(ActivityItem.Error)));
        err.Bind(Visual.IsVisibleProperty, new Binding(nameof(ActivityItem.HasError)));
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(title); text.Children.Add(meta); text.Children.Add(err);

        var row = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon); row.Children.Add(text);
        return new Border { Padding = new Thickness(12, 10), BorderBrush = Pal.Border, BorderThickness = new Thickness(0, 0, 0, 1), Child = row };
    }

    // ─── Ended screen ───────────────────────────────────────────────────
    Control BuildEnded()
    {
        var s = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        s.Children.Add(new Border
        {
            Width = 56, Height = 56, CornerRadius = new CornerRadius(28), Background = Pal.BlueSoft, HorizontalAlignment = HorizontalAlignment.Center,
            Child = new TextBlock { Text = "✓", FontSize = 26, FontWeight = FontWeight.Bold, Foreground = Pal.Blue, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        });
        s.Children.Add(new TextBlock { Text = "Session ended", FontSize = 20, FontWeight = FontWeight.Bold, Foreground = Pal.Ink, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 4) });
        _endReason = new TextBlock { FontSize = 13, Foreground = Pal.Muted, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
        _endSummary = new TextBlock { FontSize = 12, Foreground = Pal.Faint, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
        s.Children.Add(_endReason); s.Children.Add(_endSummary);

        var again = SecondaryButton("Connect again");
        again.Click += (_, _) => { _codeBox.Text = ""; Show(_connectView); _codeBox.Focus(); };
        var close = PrimaryButton("Close");
        close.Width = 140; close.Height = 38; close.FontSize = 14;
        close.Click += (_, _) => Close();
        var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 22, 0, 0) };
        btns.Children.Add(again); btns.Children.Add(close);
        s.Children.Add(btns);

        var card = Card(s, 28);
        card.Margin = new Thickness(20); card.VerticalAlignment = VerticalAlignment.Center;
        return card;
    }

    // ─── Engine events ──────────────────────────────────────────────────
    void HookEngine()
    {
        Ui.CommandStarted += (id, text, typed, cwd) => Dispatcher.UIThread.Post(() =>
        {
            var item = new ActivityItem { Id = id, Typed = typed, Title = text };
            item.Meta = item.StartedAt.ToString("h:mm:ss tt") + " · running" + (typed ? " in " + cwd : "");
            _byId[id] = item;
            _items.Insert(0, item);
            UpdateRunning();
        });
        Ui.CommandFinished += (id, st, secs, err) => Dispatcher.UIThread.Post(() =>
        {
            if (!_byId.TryGetValue(id, out var item)) return;
            item.State = st;
            var dur = secs < 60 ? $"{secs:F1}s" : $"{(int)(secs / 60)}m {(int)(secs % 60)}s";
            item.Meta = item.StartedAt.ToString("h:mm:ss tt") + " · " + (st switch { CmdState.Done => "done in " + dur, CmdState.Stopped => "stopped", _ => "failed" });
            if (st == CmdState.Failed) item.Error = err;
            UpdateRunning();
        });
        Ui.ConnectionChanged += (ok, _) => Dispatcher.UIThread.Post(() => SetConnected(ok));
    }

    void UpdateRunning()
    {
        int n = _items.Count(i => i.IsRunning);
        _runningText.Text = n == 0 ? "" : n == 1 ? "1 running" : $"{n} running";
        _emptyText.IsVisible = _items.Count == 0;
    }

    void SetConnected(bool ok)
    {
        _reconnectBanner.IsVisible = !ok;
        _statusDot.Fill = ok ? Pal.Green : Brush.Parse("#F59E0B");
        _statusText.Text = ok ? "Connected" : "Reconnecting…";
    }

    void SessionEnded(string reason)
    {
        _session = null;
        if (_closingAfterDisconnect) { if (!_closed) Close(); return; }
        int done = _items.Count(i => i.State == CmdState.Done);
        _endReason.Text = reason == "Disconnected." ? "You disconnected from " + _lastShop + "." : reason;
        _endSummary.Text = _items.Count == 0 ? "" : $"{_items.Count} test{(_items.Count == 1 ? "" : "s")} run · {done} completed";
        Show(_endedView);
    }

    void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_session == null || _closingAfterDisconnect) return;
        // Disconnect cleanly (tell the shop) before the window goes away
        e.Cancel = true;
        _closingAfterDisconnect = true;
        _quit?.Cancel();
        Title = "Refloww PC Agent - disconnecting…";
        DispatcherTimer.RunOnce(() => { _session = null; if (!_closed) Close(); }, TimeSpan.FromSeconds(6));
    }

#if SCREENSHOT
    // Test hooks for headless screenshots
    public void DemoConnectError(string msg) => ShowError(msg);
    public void DemoConnected(string shop, string ticket, IEnumerable<ActivityItem> items, bool reconnecting = false)
    {
        _shopLabel.Text = shop; _ticketLabel.Text = ticket; _lastShop = shop;
        foreach (var i in items) { _items.Add(i); _byId[i.Id] = i; }
        UpdateRunning(); SetConnected(!reconnecting); Show(_connectedView);
    }
    public void DemoEnded(string reason) => SessionEnded(reason);
    public void DemoCode(string code) { _suppressAuto = true; _codeBox.Text = code; _suppressAuto = false; }
    public void DemoShop(string shop) => _shopBox.Text = shop;
#endif
}
