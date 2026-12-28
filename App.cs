using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using WF = System.Windows.Forms;

[assembly: AssemblyTitle("Display Switcher")]
[assembly: AssemblyProduct("Display Switcher")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace DisplaySwitcher
{
    public static class Program
    {
        public static string Folder; // where the script and icon live

        [STAThread]
        public static void Main(string[] args)
        {
            bool first;
            using (var mutex = new Mutex(true, "DisplaySwitcher.Single", out first))
            using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, "DisplaySwitcher.Show"))
            {
                if (!first) { show.Set(); return; }
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                var win = new SwitcherWindow();
                ThreadPool.RegisterWaitForSingleObject(show, delegate { win.Dispatcher.BeginInvoke(new Action(win.Open)); }, null, -1, false);
                using (var tray = new WF.NotifyIcon())
                {
                    tray.Icon = new System.Drawing.Icon(System.IO.Path.Combine(Folder, "app.ico"), 32, 32);
                    tray.Text = "Display Switcher: zoom and resolution";
                    tray.MouseClick += (s, e) => { if (e.Button == WF.MouseButtons.Left || e.Button == WF.MouseButtons.Right) win.Toggle(); };
                    tray.Visible = true;
                    if (!args.Contains("--tray")) app.Dispatcher.BeginInvoke(new Action(win.Open));
                    app.Run();
                    tray.Visible = false;
                }
            }
        }
    }

    class SwitcherWindow : Window
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "DisplaySwitcher";

        readonly StackPanel body = new StackPanel { Margin = new Thickness(18) };
        readonly ScrollViewer scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        readonly HashSet<string> expanded = new HashSet<string>();
        readonly Choices choices = new Choices(System.IO.Path.Combine(Program.Folder, "settings.txt"));
        bool editing;             // picking which buttons to show
        // Other apps (monitor utilities) can grab focus after a change; hold the panel open so Undo stays reachable.
        readonly DispatcherTimer hold = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        Brush bg, fg, dim, pill, accent, onAccent;
        Style pillStyle;
        Snapshot before;          // resolutions from before the first change; Undo is offered until the panel closes
        string error;
        DateTime hiddenAt = DateTime.MinValue, busyUntil = DateTime.MinValue;
        WF.Screen screen;

        public SwitcherWindow()
        {
            Title = "Display Switcher";
            WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false; Topmost = true; Width = 460; SizeToContent = SizeToContent.Height;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"); FontSize = 13;
            WindowStartupLocation = WindowStartupLocation.Manual;
            scroll.Content = body; Content = scroll;

            SourceInitialized += delegate
            {
                int round = 2;
                Native.DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 33, ref round, 4);
            };
            // Deferred: the real window is resized only after this event, so placing now would use the old height.
            SizeChanged += delegate { Later(Place); };
            DpiChanged += delegate { Later(Place); };
            Deactivated += delegate { if (!hold.IsEnabled && DateTime.Now > busyUntil) HidePanel(); };
            hold.Tick += delegate { hold.Stop(); if (!IsActive) HidePanel(); };
            KeyDown += (s, e) => { if (e.Key == Key.Escape) { if (editing) { editing = false; Rebuild(); } else HidePanel(); } };
            Closing += (s, e) => { e.Cancel = true; HidePanel(); };
            SystemEvents.DisplaySettingsChanged += delegate { Dispatcher.BeginInvoke(new Action(() => { if (IsVisible) { screen = null; Rebuild(); Place(); } })); };
            if (AutoStart) AutoStart = true; // keep the path right if the folder was moved
        }

        public void Toggle()
        {
            if (IsVisible) HidePanel();
            else if ((DateTime.Now - hiddenAt).TotalMilliseconds > 300) Open(); // that click just closed it
        }

        public void Open()
        {
            error = null; editing = false; expanded.Clear();
            screen = WF.Screen.FromPoint(WF.Cursor.Position);
            Rebuild();
            new WindowInteropHelper(this).EnsureHandle();
            Place(); Show(); Activate(); Later(Place);
        }

        public void Quit() { Application.Current.Shutdown(); }

        void HidePanel() { hold.Stop(); before = null; if (IsVisible) { Hide(); hiddenAt = DateTime.Now; } }
        void Later(Action a) { Dispatcher.BeginInvoke(a, DispatcherPriority.Background); }

        // Bottom-right of the screen in real pixels, since WPF units differ between monitors.
        void Place()
        {
            var h = new WindowInteropHelper(this).Handle;
            if (h == IntPtr.Zero) return;
            if (screen == null) screen = WF.Screen.FromHandle(h);
            var a = screen.WorkingArea;
            double scale = VisualTreeHelper.GetDpi(this).DpiScaleY;
            int gap = (int)(12 * scale);
            scroll.MaxHeight = Math.Max(200, (a.Height - 2 * gap) / scale);
            Native.RECT r;
            Native.GetWindowRect(h, out r);
            Native.SetWindowPos(h, IntPtr.Zero, a.Right - (r.r - r.l) - gap, a.Bottom - (r.b - r.t) - gap, 0, 0, 0x15); // no size/z-order/activate
        }

        // ---- actions ----

        void ChangeZoom(Monitor m, int z)
        {
            busyUntil = DateTime.Now.AddSeconds(2);
            error = Displays.SetZoom(m, z) ? null : "Windows refused that zoom level.";
            Rebuild(); Activate();
        }

        void ChangeMode(Monitor m, Mode mode)
        {
            busyUntil = DateTime.Now.AddSeconds(3);
            error = null;
            var snap = before ?? Displays.Capture(); // several changes in a row still undo to the original
            if (Displays.TryMode(m, mode))
            {
                before = snap; hold.Stop(); hold.Start();
                if (!Displays.Keep()) error = "Applied, but Windows could not save it. It may reset after a restart.";
            }
            else error = "This monitor refused " + Label(mode) + ".";
            Rebuild(); Activate();
        }

        void Undo()
        {
            busyUntil = DateTime.Now.AddSeconds(3);
            hold.Stop();
            var s = before; before = null;
            error = Displays.Revert(s) ? null : "Could not fully restore the old resolution. Pick it again above.";
            Rebuild();
        }

        // ---- UI ----

        void Rebuild()
        {
            Theme();
            body.Children.Clear();
            if (editing) AddEditBar();
            foreach (var m in Displays.GetAll()) AddMonitor(m);
            if (before != null) AddUndoBar();
            if (error != null) body.Children.Add(Text(error, 13, accent, new Thickness(0, 0, 0, 12)));
            if (editing) return;
            var footer = new DockPanel();
            var quit = Pill("Quit", false, "Quit Display Switcher", Quit);
            quit.Margin = new Thickness(6, 0, 0, 0);
            DockPanel.SetDock(quit, Dock.Right);
            footer.Children.Add(quit);
            var choose = Pill("Choose options…", false, "Choose options", () => { editing = true; Rebuild(); scroll.ScrollToTop(); });
            choose.Margin = new Thickness(0);
            DockPanel.SetDock(choose, Dock.Right);
            footer.Children.Add(choose);
            var auto = new CheckBox { Content = "Start with Windows", IsChecked = AutoStart, Foreground = dim, VerticalAlignment = VerticalAlignment.Center };
            auto.Checked += delegate { AutoStart = true; };
            auto.Unchecked += delegate { AutoStart = false; };
            footer.Children.Add(auto);
            body.Children.Add(footer);
        }

        void AddMonitor(Monitor m)
        {
            body.Children.Add(Text(m.Name + (m.Primary ? "  (main)" : ""), 16, fg, new Thickness(0, 0, 0, 8), FontWeights.SemiBold));

            if (m.Zooms.Count > 0)
            {
                Section("Zoom (recommended: " + m.RecommendedZoom + "%)");
                var all = m.Zooms.Select(z => z.ToString()).ToList();
                var on = choices.Get(m.Name, "zoom") ?? all;
                var row = Row();
                foreach (int z in m.Zooms)
                {
                    int zoom = z;
                    string name = m.Name + " zoom " + z + "%";
                    if (editing) row.Children.Add(ChoicePill(z + "%", name, m, "zoom", z.ToString(), on));
                    else if (z == m.Zoom || on.Contains(z.ToString()))
                        row.Children.Add(Pill(z + "%", z == m.Zoom, name, () => ChangeZoom(m, zoom)));
                }
            }

            Section("Resolution");
            var res = m.Modes.GroupBy(x => new { x.W, x.H }).Select(g => g.ToList())
                .OrderByDescending(g => g[0].W).ThenByDescending(g => g[0].H).ToList();
            var chosenRes = choices.Get(m.Name, "resolution");
            var resOn = chosenRes ?? CommonResolutions(res);
            bool showAll = expanded.Contains(m.Device);
            var resRow = Row();
            foreach (var g in res)
            {
                var pick = g.FirstOrDefault(x => x.Hz == m.Current.Hz) ?? g.OrderByDescending(x => x.Hz).First();
                string t = pick.W + " × " + pick.H, name = m.Name + " resolution " + t;
                if (editing) resRow.Children.Add(ChoicePill(t, name, m, "resolution", ResKey(pick), resOn));
                else if (showAll || IsCurrent(m, pick) || resOn.Contains(ResKey(pick)))
                    resRow.Children.Add(Pill(t, IsCurrent(m, pick), name, () => ChangeMode(m, pick)));
            }
            // Once the user has chosen their own list, that list is all they see.
            if (!editing && chosenRes == null && resRow.Children.Count < res.Count)
                resRow.Children.Add(Pill("More…", false, m.Name + " more resolutions", () => { expanded.Add(m.Device); Rebuild(); }));

            AddRates(m);
            body.Children.Add(new Border { Height = 1, Background = pill, Margin = new Thickness(0, 6, 0, 14) });
        }

        void AddRates(Monitor m)
        {
            var allHz = m.Modes.Select(x => x.Hz).Distinct().OrderByDescending(x => x).ToList();
            var on = choices.Get(m.Name, "refresh") ?? allHz.Select(x => x.ToString()).ToList();
            if (editing)
            {
                if (allHz.Count < 2) return;
                Section("Refresh rate");
                var all = Row();
                foreach (int hz in allHz) all.Children.Add(ChoicePill(hz + " Hz", m.Name + " refresh " + hz + " Hz", m, "refresh", hz.ToString(), on));
                return;
            }
            // Only rates the current resolution supports; nothing to pick if there is just one.
            var rates = m.Modes.Where(x => IsCurrent(m, x) && (x.Hz == m.Current.Hz || on.Contains(x.Hz.ToString())))
                .OrderByDescending(x => x.Hz).ToList();
            if (rates.Count < 2) return;
            Section("Refresh rate");
            var row = Row();
            foreach (var r in rates)
            {
                var rate = r;
                row.Children.Add(Pill(r.Hz + " Hz", r.Hz == m.Current.Hz, m.Name + " refresh " + r.Hz + " Hz", () => ChangeMode(m, rate)));
            }
        }

        void AddEditBar()
        {
            body.Children.Add(Text("Choose which buttons to show", 16, fg, new Thickness(0, 0, 0, 2), FontWeights.SemiBold));
            body.Children.Add(Text("Click to turn a button on (blue) or off. Your display does not change here.", 12, dim, new Thickness(0, 0, 0, 8)));
            var row = Row();
            row.Children.Add(Pill("Done", true, "Done choosing", () => { editing = false; Rebuild(); scroll.ScrollToTop(); }, true));
            row.Children.Add(Pill("Reset to defaults", false, "Reset to defaults", () => { choices.Clear(); SaveChoices(); }));
        }

        Button ChoicePill(string t, string name, Monitor m, string kind, string value, List<string> on)
        {
            bool shown = on.Contains(value);
            return Pill(t, shown, name + (shown ? " shown" : " hidden"), () =>
            {
                choices.Set(m.Name, kind, shown ? on.Where(v => v != value).ToList() : on.Concat(new[] { value }).ToList());
                SaveChoices();
            }, true);
        }

        void SaveChoices()
        {
            try { choices.Save(); error = null; }
            catch (Exception ex) { error = "Could not save your choices: " + ex.Message; }
            Rebuild();
        }

        // Default list: the six largest that match the monitor's shape, so nothing looks stretched.
        static List<string> CommonResolutions(List<List<Mode>> res)
        {
            if (res.Count == 0) return new List<string>();
            double shape = (double)res[0][0].W / res[0][0].H;
            return res.Where(g => Math.Abs((double)g[0].W / g[0].H - shape) < 0.02).Take(6).Select(g => ResKey(g[0])).ToList();
        }

        static string ResKey(Mode m) { return m.W + "x" + m.H; }

        void AddUndoBar()
        {
            var row = new WrapPanel();
            row.Children.Add(Pill("Undo", false, "Undo resolution", Undo));
            // First in the panel, so it stays visible even when a low resolution makes the panel scroll.
            var bar = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            bar.Children.Add(Text(error == null ? "New resolution kept" : "New resolution applied", 14, fg, new Thickness(0, 0, 0, 8), FontWeights.SemiBold)); bar.Children.Add(row);
            body.Children.Insert(0, bar);
            scroll.ScrollToTop();
        }

        static string Label(Mode m) { return m.W + " × " + m.H + " at " + m.Hz + " Hz"; }
        static bool IsCurrent(Monitor m, Mode x) { return x.W == m.Current.W && x.H == m.Current.H; }

        void Section(string t) { body.Children.Add(Text(t, 12, dim, new Thickness(0, 0, 0, 5))); }

        WrapPanel Row() { var w = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) }; body.Children.Add(w); return w; }

        static TextBlock Text(string t, double size, Brush b, Thickness margin, FontWeight? weight = null)
        {
            return new TextBlock { Text = t, FontSize = size, Foreground = b, Margin = margin, TextWrapping = TextWrapping.Wrap, FontWeight = weight ?? FontWeights.Normal };
        }

        Button Pill(string t, bool selected, string accessibleName, Action click, bool isAction = false)
        {
            var b = new Button { Content = t, Style = pillStyle, Background = selected ? accent : pill, Foreground = selected ? onAccent : fg };
            if (selected) b.FontWeight = FontWeights.SemiBold;
            System.Windows.Automation.AutomationProperties.SetName(b, accessibleName + (selected && !isAction ? " (selected)" : ""));
            b.Click += delegate { if (!selected || isAction) click(); };
            return b;
        }

        void Theme()
        {
            object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
            bool dark = v is int && (int)v == 0;
            bg = B(dark ? "#202020" : "#F9F9F9"); fg = B(dark ? "#FFFFFF" : "#1A1A1A"); dim = B(dark ? "#B4B4B4" : "#5C5C5C");
            pill = B(dark ? "#383838" : "#E6E6E6"); accent = B(dark ? "#60CDFF" : "#005FB8"); onAccent = B(dark ? "#000000" : "#FFFFFF");
            Background = bg;
            if (pillStyle != null) return;
            pillStyle = (Style)XamlReader.Parse(@"
<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Button'>
  <Setter Property='Margin' Value='0,0,6,6'/><Setter Property='Padding' Value='11,6'/><Setter Property='Cursor' Value='Hand'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'>
    <Border x:Name='b' CornerRadius='6' Background='{TemplateBinding Background}' BorderThickness='1' BorderBrush='Transparent' Padding='{TemplateBinding Padding}'>
      <ContentPresenter HorizontalAlignment='Center'/></Border>
    <ControlTemplate.Triggers>
      <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='BorderBrush' Value='#888888'/></Trigger>
      <Trigger Property='IsPressed' Value='True'><Setter TargetName='b' Property='Opacity' Value='0.7'/></Trigger>
    </ControlTemplate.Triggers>
  </ControlTemplate></Setter.Value></Setter>
</Style>");
        }

        static Brush B(string hex) { return (Brush)new BrushConverter().ConvertFromString(hex); }

        static bool AutoStart
        {
            get { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue(RunName) != null; }
            set
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (value) k.SetValue(RunName, "powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -WindowStyle Hidden -File \"" + System.IO.Path.Combine(Program.Folder, "Display Switcher.ps1") + "\" --tray");
                    else k.DeleteValue(RunName, false);
                }
            }
        }
    }
}
