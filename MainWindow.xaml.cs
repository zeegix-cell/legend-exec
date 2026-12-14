using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using QuorumAPI;
using COP = QuorumAPI.COP;
using DColor = System.Drawing.Color;

namespace Legend
{
    public partial class MainWindow : Window
    {
        public enum Page { Home, Editor, Hub, Settings }
        Page currentPage = Page.Home;

        Color AccentC = Color.FromRgb(0xF0, 0xF1, 0xF3);
        Color MutedC = Color.FromRgb(0x6E, 0x6E, 0x6E);
        Color TabBgC = Color.FromRgb(0x14, 0x14, 0x14);
        Color TabBgActiveC = Color.FromRgb(0x1A, 0x1A, 0x1A);
        Color TextC = Color.FromRgb(0xE6, 0xE6, 0xE6);
        Color SoftC = Color.FromRgb(0xBD, 0xBD, 0xBD);
        static readonly Color PositiveC = Color.FromRgb(0xE4, 0xE6, 0xEA);
        static readonly Color WarningC = Color.FromRgb(0xE8, 0xA3, 0x3D);
        static readonly Color ErrorC = Color.FromRgb(0xE5, 0x4B, 0x4B);

        sealed class Theme
        {
            public string Name;
            public Color Bg, Panel, Panel2, Line, Text, Soft, Muted, Accent, Blue;
        }

        static readonly Theme[] Themes =
        {
            new Theme
            {
                Name = "Midnight", Bg = C("#0B0B0B"), Panel = C("#101010"), Panel2 = C("#141414"),
                Line = C("#1E1E1E"), Text = C("#E6E6E6"), Soft = C("#BDBDBD"),
                Muted = C("#6E6E6E"), Accent = C("#F0F1F3"), Blue = C("#A9ACB2")
            },
            new Theme
            {
                Name = "Void", Bg = C("#08090D"), Panel = C("#0D0F16"), Panel2 = C("#12151D"),
                Line = C("#1D222C"), Text = C("#E8ECF5"), Soft = C("#B4BDCC"),
                Muted = C("#69738A"), Accent = C("#7FB2FF"), Blue = C("#5B8DEF")
            },
            new Theme
            {
                Name = "Crimson", Bg = C("#0A0708"), Panel = C("#110C0E"), Panel2 = C("#160F12"),
                Line = C("#2A1A20"), Text = C("#F2E9EC"), Soft = C("#C6B4BB"),
                Muted = C("#806A73"), Accent = C("#FF4D6D"), Blue = C("#E5333A")
            },
            new Theme
            {
                Name = "Matrix", Bg = C("#060F0B"), Panel = C("#0A1611"), Panel2 = C("#0E1C16"),
                Line = C("#1A2E24"), Text = C("#E4F5EC"), Soft = C("#AECBB9"),
                Muted = C("#5F7D6B"), Accent = C("#3DFFA2"), Blue = C("#1FBF75")
            },
        };

        static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);

        static Color Mix(Color a, Color b, double t) => Color.FromRgb(
            (byte)(a.R + (b.R - a.R) * t),
            (byte)(a.G + (b.G - a.G) * t),
            (byte)(a.B + (b.B - a.B) * t));

        int themeIndex = -1;
        readonly List<Border> themeCards = new List<Border>();

        static readonly (string Name, string Hex)[] EditorAccents =
        {
            ("Theme", null), ("Blue", "#7FB2FF"), ("Violet", "#9D8CFF"), ("Pink", "#F07CD0"),
            ("Red", "#FF6B6B"), ("Amber", "#FFB454"), ("Mint", "#56D9A0"), ("Cyan", "#45D3E8"),
            ("White", "#F0F1F3")
        };

        int editorAccent;
        readonly List<Border> accentCards = new List<Border>();

        DispatcherTimer smoothTimer;
        ScrollViewer smoothViewer;
        double smoothTarget;

        readonly QuorumModule quorum = new QuorumModule();
        bool quorumReady;
        bool busy;

        class Doc
        {
            public string Name;
            public string Text = "";
            public Button Header;
            public TextBlock Label;
            public SolidColorBrush Bg, Fg;
        }

        readonly List<Doc> docs = new List<Doc>();
        Doc current;
        int counter;

        bool alwaysOnTop = false;
        bool autoAttach = false;
        bool showTerminal = true;
        bool cpuLimiter = false;
        bool hardwareAccel = true;
        bool restoreOnExit = true;
        bool inGameConsole = false;

        string editorText = "";
        bool editorReady;
        int editorFontSize = 13;

        private static readonly HttpClient httpClient = CreateHttpClient();
        private static int hubRequestId;

        static HttpClient CreateHttpClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Legend/1.0 (Legend catalogue)");
            return client;
        }

        public MainWindow()
        {
            try
            {
                InitializeComponent();

                BuildAccents();
                BuildThemes();
                _ = InitEditorAsync();

                PreviewKeyDown += (s, e) =>
                {
                    if (e.Key == Key.F1) ShowPage(Page.Home);
                    else if (e.Key == Key.F2) ShowPage(Page.Editor);
                    else if (e.Key == Key.F3) ShowPage(Page.Hub);
                    else if (e.Key == Key.F4) ShowPage(Page.Settings);
                    else if (e.Key == Key.F11) ToggleMaximize();
                };
                TitleBar.MouseLeftButtonDown += (s, e) =>
                {
                    if (e.ClickCount == 2) { ToggleMaximize(); return; }
                    if (e.ButtonState == MouseButtonState.Pressed) DragMove();
                };

                Loaded += (s, e) =>
                {
                    Dispatcher.BeginInvoke(new Action(async () => {
                        await LoadScriptBloxScriptsAsync("");
                    }), DispatcherPriority.Loaded);
                };

                InitQuorum();

                AddTab();
                ShowPage(Page.Home, false);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Could not start Legend:\n" + ex.Message, "Legend", MessageBoxButton.OK, MessageBoxImage.Error);
                Close();
            }
        }

        void InitQuorum()
        {
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                string workspace = Path.Combine(baseDir, "Workspace");
                string autoexec = Path.Combine(baseDir, "autoexec");
                Directory.CreateDirectory(workspace);
                Directory.CreateDirectory(autoexec);

                quorum.MsgBoxLogs = false;
                quorum.SetAutoAttach(autoAttach);

                string version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

                try
                {
                    quorum.SetWorkspace(workspace);
                    quorum.SetAutoexecute(autoexec);
                    quorum.SetInfo("Legend", version, "Legend/" + version, "Legend-Fingerprint");
                    quorum.SetAttachNotification("Legend", "Attached.");
                }
                catch (Exception) { }

                QuorumModule.UseOutput(true);
                var logger = QuorumModule.Logger;
                if (logger != null)
                {
                    logger.SetLogSource(COP.LogSource.All);
                    logger.SetTheme(new COP.LogTheme
                    {
                        Info = DColor.FromArgb(0xE6, 0xE6, 0xE6),
                        Success = DColor.FromArgb(0xE4, 0xE6, 0xEA),
                        Warning = DColor.FromArgb(0xE8, 0xA3, 0x3D),
                        Error = DColor.FromArgb(0xE5, 0x4B, 0x4B),
                        System = DColor.FromArgb(0x8A, 0x8A, 0x8A),
                        Log = DColor.FromArgb(0xF0, 0xF1, 0xF3),
                    });
                    logger.SetFormat(new COP.LogFormat
                    {
                        InfoTag = "[INFO]",
                        SuccessTag = "[OK]",
                        WarningTag = "[WARN]",
                        ErrorTag = "[ERR]",
                        SystemTag = "[SYS]",
                        LogTag = "[LOG]",
                    });
                    logger.OnLog += Logger_OnLog;
                    logger.StartRobloxLogWatcher(1000);
                }

                ApplyInternalUI();

                quorumReady = true;
                Log("Legend core loaded. " + quorum.BinDirectory, MutedC);
                SetStatus(QuorumModule.IsRobloxOpen() ? "Not attached" : "Roblox closed", MutedC);
            }
            catch (Exception ex)
            {
                Log("Legend core failed to load: " + ex.Message, ErrorC);
                SetStatus("Module error", ErrorC);
            }
        }

        void ApplyInternalUI()
        {
            try
            {
                var t = Themes[Math.Max(0, themeIndex)];
                var a = EditorAccentColor(t);

                InternalUI.UseInternalUI = inGameConsole;
                InternalUI.SetAccent(a.R / 255f, a.G / 255f, a.B / 255f, 1f);
                InternalUI.SetWindowBg(t.Panel.R / 255f, t.Panel.G / 255f, t.Panel.B / 255f, 0.98f);
                InternalUI.SetTextColor(t.Text.R / 255f, t.Text.G / 255f, t.Text.B / 255f, 1f);
            }
            catch (Exception) { }
        }

        void Logger_OnLog(string message, DColor color)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => AppendLog(message, color)));
                return;
            }
            AppendLog(message, color);
        }

        void AppendLog(string message, DColor color)
        {
            if (LogsBox == null) return;
            var run = new Run(message + Environment.NewLine)
            {
                Foreground = new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B))
            };
            LogsBox.Document.Blocks.Add(new Paragraph(run) { Margin = new Thickness(0) });

            while (LogsBox.Document.Blocks.Count > 800)
                LogsBox.Document.Blocks.Remove(LogsBox.Document.Blocks.FirstBlock);

            LogsBox.ScrollToEnd();
        }

        void Log(string message, Color color) =>
            AppendLog(message, DColor.FromArgb(color.R, color.G, color.B));

        void SetStatus(string text, Color color)
        {
            StatusText.Text = text;
            StatusText.Foreground = new SolidColorBrush(color);
            StatusDot.Fill = new SolidColorBrush(color);
        }

        void ApplyState(QuorumStates state)
        {
            switch (state)
            {
                case QuorumStates.Attached:
                    SetStatus("Attached", PositiveC);
                    Log("Attached.", PositiveC);
                    break;
                case QuorumStates.Attaching:
                    SetStatus("Attaching", WarningC);
                    Log("Attaching...", WarningC);
                    break;
                case QuorumStates.Executed:
                    SetStatus("Attached", PositiveC);
                    Log("Script executed.", PositiveC);
                    break;
                case QuorumStates.NoProcessFound:
                    SetStatus("Roblox closed", WarningC);
                    Log("No Roblox client found.", WarningC);
                    break;
                case QuorumStates.TamperDetected:
                    SetStatus("Tamper detected", ErrorC);
                    Log("Module refused to start: tamper detected.", ErrorC);
                    break;
                case QuorumStates.Error:
                    SetStatus("Error", ErrorC);
                    Log("Operation failed.", ErrorC);
                    break;
                default:
                    SetStatus("Not attached", MutedC);
                    Log("Not attached.", MutedC);
                    break;
            }
        }

        async void BtnInject_Click(object s, RoutedEventArgs e)
        {
            if (!quorumReady || busy) { if (!quorumReady) Log("Legend core is not loaded.", ErrorC); return; }
            busy = true;
            SetStatus("Attaching", WarningC);
            Log("Attaching to Roblox...", SoftC);
            try
            {
                ApplyInternalUI();
                var state = await Task.Run(() => quorum.AttachAPI(true));
                ApplyState(state);
            }
            catch (Exception ex)
            {
                SetStatus("Error", ErrorC);
                Log("Attach failed: " + ex.Message, ErrorC);
            }
            finally { busy = false; }
        }

        async void BtnExecute_Click(object s, RoutedEventArgs e) => await ExecuteEditorScript();

        async Task ExecuteEditorScript()
        {
            string script = editorText;
            if (string.IsNullOrWhiteSpace(script)) { Log("Nothing to execute.", WarningC); return; }
            if (!quorumReady) { Log("Legend core is not loaded.", ErrorC); return; }
            if (busy) { Log("Another operation is still running.", WarningC); return; }

            busy = true;
            Log("Executing script...", SoftC);
            try
            {
                var state = await Task.Run(() => quorum.ExecuteScript(script));
                ApplyState(state);
            }
            catch (Exception ex)
            {
                SetStatus("Error", ErrorC);
                Log("Execute failed: " + ex.Message, ErrorC);
            }
            finally { busy = false; }
        }

        void BtnClearTerminal_Click(object s, RoutedEventArgs e)
        {
            LogsBox.Document.Blocks.Clear();
        }

        void BtnOpenScript_Click(object s, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Lua scripts (*.lua;*.txt)|*.lua;*.txt|All files (*.*)|*.*"
            };
            if (dlg.ShowDialog(this) != true) return;

            string text;
            try { text = File.ReadAllText(dlg.FileName); }
            catch (Exception ex) { Log("Open failed: " + ex.Message, ErrorC); return; }

            if (current == null) AddTab();
            current.Text = text;
            current.Name = Path.GetFileName(dlg.FileName);
            current.Label.Text = current.Name;
            SetEditorText(text);
            ShowPage(Page.Editor);
            Log("Opened " + dlg.FileName, SoftC);
        }

        void BtnSaveScript_Click(object s, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "Lua scripts (*.lua)|*.lua|Text files (*.txt)|*.txt|All files (*.*)|*.*",
                FileName = (current?.Name ?? "script") + ".lua"
            };
            if (dlg.ShowDialog(this) != true) return;

            try
            {
                File.WriteAllText(dlg.FileName, editorText);
                if (current != null)
                {
                    current.Name = Path.GetFileName(dlg.FileName);
                    current.Label.Text = current.Name;
                }
                Log("Saved " + dlg.FileName, SoftC);
            }
            catch (Exception ex) { Log("Save failed: " + ex.Message, ErrorC); }
        }

        void BtnMin_Click(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        void BtnMax_Click(object s, RoutedEventArgs e) => ToggleMaximize();
        void BtnClose_Click(object s, RoutedEventArgs e) => Close();

        void ToggleMaximize() =>
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

        void BtnNavHome_Click(object s, RoutedEventArgs e) => ShowPage(Page.Home);
        void BtnNavCode_Click(object s, RoutedEventArgs e) => ShowPage(Page.Editor);
        void BtnNavHub_Click(object s, RoutedEventArgs e) => ShowPage(Page.Hub);
        void BtnNavSettings_Click(object s, RoutedEventArgs e) => ShowPage(Page.Settings);

        void ShowPage(Page page, bool animate = true)
        {
            bool changed = page != currentPage;
            currentPage = page;

            HomePage.Visibility = page == Page.Home ? Visibility.Visible : Visibility.Collapsed;
            EditorPage.Visibility = page == Page.Editor ? Visibility.Visible : Visibility.Collapsed;
            ScriptHubPage.Visibility = page == Page.Hub ? Visibility.Visible : Visibility.Collapsed;
            SettingsPage.Visibility = page == Page.Settings ? Visibility.Visible : Visibility.Collapsed;

            SetStroke(NavHome, page == Page.Home ? AccentC : MutedC, animate);
            SetStroke(NavCode, page == Page.Editor ? AccentC : MutedC, animate);
            SetStroke(NavHub, page == Page.Hub ? AccentC : MutedC, animate);
            SetStroke(NavSettings, page == Page.Settings ? AccentC : MutedC, animate);

            SetScale(HomeLineScale, page == Page.Home ? 1 : 0, animate);
            SetScale(CodeLineScale, page == Page.Editor ? 1 : 0, animate);
            SetScale(HubLineScale, page == Page.Hub ? 1 : 0, animate);
            SetScale(SettingsLineScale, page == Page.Settings ? 1 : 0, animate);

            if (animate && changed)
            {
                FrameworkElement el = null;
                if (page == Page.Home) el = HomePage;
                else if (page == Page.Editor) el = EditorPage;
                else if (page == Page.Hub) el = ScriptHubPage;
                else if (page == Page.Settings) el = SettingsPage;
                
                if (el != null) Fade(el);
            }

            if (page == Page.Editor) Dispatcher.BeginInvoke(new Action(FocusEditor), DispatcherPriority.Input);
        }

        static void Fade(FrameworkElement el)
        {
            var tt = new TranslateTransform(0, 10);
            el.RenderTransform = tt;
            el.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
            tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(280))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }

        static void SetStroke(Icon icon, Color to, bool animate)
        {
            var target = new SolidColorBrush(to);
            if (!animate) { icon.Stroke = target; return; }

            if (icon.Stroke is SolidColorBrush b && !b.IsFrozen) target.Color = b.Color;
            icon.Stroke = target;
            Anim(target, to, 180);
        }

        void BuildThemes()
        {
            for (int i = 0; i < Themes.Length; i++)
            {
                int index = i;
                var t = Themes[i];

                var card = new Border
                {
                    Width = 124,
                    Height = 56,
                    CornerRadius = new CornerRadius(6),
                    Background = new SolidColorBrush(t.Bg),
                    BorderBrush = new SolidColorBrush(t.Line),
                    BorderThickness = new Thickness(1),
                    Margin = new Thickness(0, 0, 8, 0),
                    Cursor = Cursors.Hand
                };

                var bar = new Border
                {
                    Height = 3,
                    CornerRadius = new CornerRadius(1.5),
                    Background = new SolidColorBrush(t.Accent),
                    Margin = new Thickness(10, 10, 10, 0)
                };

                var name = new TextBlock
                {
                    Text = t.Name,
                    FontSize = 10,
                    Margin = new Thickness(10, 7, 0, 0),
                    Foreground = new SolidColorBrush(t.Soft)
                };

                var stack = new StackPanel();
                stack.Children.Add(bar);
                stack.Children.Add(name);
                card.Child = stack;

                card.MouseLeftButtonUp += (s, e) => ApplyTheme(index);
                themeCards.Add(card);
                ThemeRow.Children.Add(card);
            }

            ApplyTheme(0);
        }

        void ApplyTheme(int index)
        {
            if (index < 0 || index >= Themes.Length) return;
            var t = Themes[index];
            themeIndex = index;

            Resources["Bg"] = new SolidColorBrush(t.Bg);
            Resources["Panel"] = new SolidColorBrush(t.Panel);
            Resources["Panel2"] = new SolidColorBrush(t.Panel2);
            Resources["Line"] = new SolidColorBrush(t.Line);
            Resources["Text"] = new SolidColorBrush(t.Text);
            Resources["Soft"] = new SolidColorBrush(t.Soft);
            Resources["Muted"] = new SolidColorBrush(t.Muted);
            Resources["Accent"] = new SolidColorBrush(t.Accent);
            Resources["BlueAccent"] = new SolidColorBrush(t.Blue);

            AccentC = t.Accent;
            MutedC = t.Muted;
            TextC = t.Text;
            SoftC = t.Soft;
            TabBgC = t.Panel2;
            TabBgActiveC = Mix(t.Panel2, t.Text, 0.07);

            SetStroke(NavHome, currentPage == Page.Home ? AccentC : MutedC, false);
            SetStroke(NavCode, currentPage == Page.Editor ? AccentC : MutedC, false);
            SetStroke(NavHub, currentPage == Page.Hub ? AccentC : MutedC, false);
            SetStroke(NavSettings, currentPage == Page.Settings ? AccentC : MutedC, false);

            foreach (var d in docs)
            {
                d.Bg.BeginAnimation(SolidColorBrush.ColorProperty, null);
                d.Fg.BeginAnimation(SolidColorBrush.ColorProperty, null);
                d.Bg.Color = d == current ? TabBgActiveC : TabBgC;
                d.Fg.Color = d == current ? TextC : SoftC;
            }

            for (int i = 0; i < themeCards.Count; i++)
            {
                themeCards[i].BorderThickness = new Thickness(i == index ? 2 : 1);
                themeCards[i].BorderBrush = new SolidColorBrush(i == index ? t.Accent : Themes[i].Line);
            }

            SyncAccents();
            PushEditorTheme();
            ApplyInternalUI();
        }

        void BuildAccents()
        {
            for (int i = 0; i < EditorAccents.Length; i++)
            {
                int index = i;
                var ring = new Border
                {
                    Width = 28,
                    Height = 28,
                    CornerRadius = new CornerRadius(14),
                    BorderThickness = new Thickness(2),
                    BorderBrush = Brushes.Transparent,
                    Margin = new Thickness(0, 0, 10, 0),
                    Cursor = Cursors.Hand,
                    ToolTip = EditorAccents[i].Name
                };
                ring.Child = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(10) };
                ring.MouseLeftButtonUp += (s, e) => SetEditorAccent(index);
                accentCards.Add(ring);
                AccentRow.Children.Add(ring);
            }

            TxtAccent.Text = EditorAccents[0].Name;
        }

        Color EditorAccentColor(Theme t) => editorAccent <= 0 ? t.Accent : C(EditorAccents[editorAccent].Hex);

        void SyncAccents()
        {
            if (accentCards.Count == 0) return;
            var t = Themes[Math.Max(0, themeIndex)];
            for (int i = 0; i < accentCards.Count; i++)
            {
                var dot = (Border)accentCards[i].Child;
                dot.Background = new SolidColorBrush(i == 0 ? t.Accent : C(EditorAccents[i].Hex));
                accentCards[i].BorderBrush = new SolidColorBrush(i == editorAccent ? t.Text : Colors.Transparent);
            }
        }

        void SetEditorAccent(int index)
        {
            if (index < 0 || index >= EditorAccents.Length) return;
            editorAccent = index;
            TxtAccent.Text = EditorAccents[index].Name;
            SyncAccents();
            PushEditorTheme();
        }

        static void SetScale(ScaleTransform t, double to, bool animate)
        {
            if (animate)
                t.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(200))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            else { t.BeginAnimation(ScaleTransform.ScaleXProperty, null); t.ScaleX = to; }
        }

        static void Anim(SolidColorBrush b, Color to, int ms) =>
            b.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(to, TimeSpan.FromMilliseconds(ms)));

        void BtnAddTab_Click(object s, RoutedEventArgs e) => AddTab();

        Doc AddTab()
        {
            counter++;
            var d = new Doc { Name = "Untitled " + counter };
            d.Bg = new SolidColorBrush(TabBgC);
            d.Fg = new SolidColorBrush(SoftC);
            d.Label = new TextBlock { Text = d.Name, FontSize = 11, Foreground = d.Fg };

            var close = new Button
            {
                Style = (Style)FindResource("IconBtn"),
                Width = 18, Height = 18, Margin = new Thickness(10, 0, 0, 0),
                Content = new Icon { Data = (Geometry)FindResource("I.X"), Width = 9, Height = 9, Thickness = 2.2 }
            };
            close.Click += (s, e) => { e.Handled = true; CloseTab(d); };

            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(d.Label);
            sp.Children.Add(close);

            var scale = new ScaleTransform(0.85, 0.85);
            d.Header = new Button
            {
                Style = (Style)FindResource("TabBtn"),
                Background = d.Bg,
                Content = sp,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = scale,
                Opacity = 0
            };
            d.Header.Click += (s, e) => Activate(d);

            docs.Add(d);
            TabPanel.Children.Add(d.Header);

            var ms = TimeSpan.FromMilliseconds(220);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            d.Header.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, ms));
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.85, 1, ms) { EasingFunction = ease });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.85, 1, ms) { EasingFunction = ease });

            Activate(d);
            Dispatcher.BeginInvoke(new Action(() => d.Header.BringIntoView()), DispatcherPriority.Loaded);
            return d;
        }

        void Activate(Doc d)
        {
            if (current == d) { if (currentPage == Page.Editor) FocusEditor(); return; }

            if (current != null)
            {
                current.Text = editorText;
                Anim(current.Bg, TabBgC, 160);
                Anim(current.Fg, SoftC, 160);
            }
            current = d;
            SetEditorText(d.Text);
            Anim(d.Bg, TabBgActiveC, 160);
            Anim(d.Fg, TextC, 160);

            if (currentPage == Page.Editor) FocusEditor();
        }

        void CloseTab(Doc d)
        {
            int i = docs.IndexOf(d);
            if (i < 0) return;
            bool wasCurrent = current == d;
            docs.RemoveAt(i);

            var h = d.Header;
            h.IsHitTestVisible = false;
            h.ClipToBounds = true;
            double w = h.ActualWidth;
            h.Width = w;

            var ms = TimeSpan.FromMilliseconds(170);
            var wa = new DoubleAnimation(w, 0, ms) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
            wa.Completed += (s, e) => TabPanel.Children.Remove(h);
            h.BeginAnimation(OpacityProperty, new DoubleAnimation(0, ms));
            h.BeginAnimation(WidthProperty, wa);

            if (wasCurrent)
            {
                current = null;
                if (docs.Count > 0) Activate(docs[Math.Min(i, docs.Count - 1)]);
                else AddTab();
            }
        }

        void TabScroll_Wheel(object s, MouseWheelEventArgs e)
        {
            TabScroll.ScrollToHorizontalOffset(TabScroll.HorizontalOffset - e.Delta);
            e.Handled = true;
        }

        void SmoothScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (!(sender is ScrollViewer sv) || sv.ScrollableHeight <= 0) return;
            e.Handled = true;

            if (smoothViewer != sv || smoothTimer == null || !smoothTimer.IsEnabled)
            {
                smoothTarget = sv.VerticalOffset;
                smoothViewer = sv;
            }

            smoothTarget = Math.Max(0, Math.Min(sv.ScrollableHeight, smoothTarget + (e.Delta > 0 ? -110 : 110)));

            if (smoothTimer == null)
            {
                smoothTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
                smoothTimer.Tick += (s2, e2) =>
                {
                    if (smoothViewer == null) { smoothTimer.Stop(); return; }

                    double cur = smoothViewer.VerticalOffset;
                    if (Math.Abs(smoothTarget - cur) < 0.5)
                    {
                        smoothViewer.ScrollToVerticalOffset(smoothTarget);
                        smoothTimer.Stop();
                        return;
                    }
                    smoothViewer.ScrollToVerticalOffset(cur + (smoothTarget - cur) * 0.3);
                };
            }
            smoothTimer.Start();
        }

        async Task InitEditorAsync()
        {
            try
            {
                string data = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Legend", "WebView2");
                Directory.CreateDirectory(data);

                var env = await CoreWebView2Environment.CreateAsync(null, data);
                await EditorView.EnsureCoreWebView2Async(env);

                var core = EditorView.CoreWebView2;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.IsZoomControlEnabled = false;
                core.Settings.IsSwipeNavigationEnabled = false;
                core.Settings.IsPasswordAutosaveEnabled = false;

                string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "Monaco");
                core.SetVirtualHostNameToFolderMapping("legend.monaco", root, CoreWebView2HostResourceAccessKind.Allow);
                core.WebMessageReceived += Editor_WebMessageReceived;
                core.Navigate("https://legend.monaco/host.html");
            }
            catch (Exception ex)
            {
                Log("Editor failed to start: " + ex.Message, ErrorC);
            }
        }

        void Editor_WebMessageReceived(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            string json;
            try { json = e.TryGetWebMessageAsString(); }
            catch { return; }
            if (string.IsNullOrEmpty(json)) return;

            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (!root.TryGetProperty("type", out var typeEl)) return;

                switch (typeEl.GetString())
                {
                    case "ready":
                        editorReady = true;
                        Log("Editor ready.", SoftC);
                        PushEditorTheme();
                        PushEditorFont();
                        SetEditorText(editorText);
                        break;

                    case "change":
                        editorText = root.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
                        if (current != null) current.Text = editorText;
                        break;

                    case "error":
                        Log("Editor: " + (root.TryGetProperty("text", out var err) ? err.GetString() : "unknown"), ErrorC);
                        break;

                    case "run":
                        if (currentPage != Page.Editor) return;
                        _ = ExecuteEditorScript();
                        break;

                    case "key":
                        if (!root.TryGetProperty("key", out var k)) return;
                        switch (k.GetString())
                        {
                            case "F1": ShowPage(Page.Home); break;
                            case "F2": ShowPage(Page.Editor); break;
                            case "F3": ShowPage(Page.Hub); break;
                            case "F4": ShowPage(Page.Settings); break;
                            case "F11": ToggleMaximize(); break;
                        }
                        break;
                }
            }
            catch (Exception ex) { Log("Editor bridge: " + ex.Message, ErrorC); }
        }

        void SetEditorText(string text)
        {
            editorText = text ?? "";
            if (current != null) current.Text = editorText;
            if (!editorReady) return;
            try
            {
                _ = EditorView.CoreWebView2.ExecuteScriptAsync(
                    "legendSetValue(" + JsonSerializer.Serialize(editorText) + ")");
            }
            catch { }
        }

        void FocusEditor()
        {
            if (!editorReady) return;
            try { _ = EditorView.CoreWebView2.ExecuteScriptAsync("legendFocus()"); } catch { }
        }

        void PushEditorFont()
        {
            if (!editorReady) return;
            try { _ = EditorView.CoreWebView2.ExecuteScriptAsync("legendSetFont(" + editorFontSize + ")"); }
            catch { }
        }

        static string Hex(Color c) => "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2");

        void PushEditorTheme()
        {
            if (!editorReady) return;
            var t = Themes[Math.Max(0, themeIndex)];
            string js = "legendSetTheme(" + JsonSerializer.Serialize(new
            {
                bg = Hex(t.Bg),
                panel = Hex(t.Panel),
                panel2 = Hex(t.Panel2),
                line = Hex(t.Line),
                text = Hex(t.Text),
                soft = Hex(t.Soft),
                muted = Hex(t.Muted),
                accent = Hex(EditorAccentColor(t))
            }) + ")";
            try { _ = EditorView.CoreWebView2.ExecuteScriptAsync(js); } catch { }
        }

        void BtnClear_Click(object s, RoutedEventArgs e)
        {
            SetEditorText("");
            FocusEditor();
        }

        async void HubSearchBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                string query = HubSearchBox.Text?.Trim() ?? "";
                await LoadScriptBloxScriptsAsync(query);
            }
        }

        async Task LoadScriptBloxScriptsAsync(string query)
        {
            int requestId = System.Threading.Interlocked.Increment(ref hubRequestId);
            HubCardsPanel.Children.Clear();
            SetHubStatus("");

            try
            {
                string url = string.IsNullOrWhiteSpace(query)
                    ? "https://scriptblox.com/api/script/fetch?page=1&max=20"
                    : $"https://scriptblox.com/api/script/search?q={Uri.EscapeDataString(query)}&page=1&max=20";

                using (var response = await httpClient.GetAsync(url))
                {
                    response.EnsureSuccessStatusCode();
                    string json = await response.Content.ReadAsStringAsync();
                    using (var doc = JsonDocument.Parse(json))
                    {
                        if (requestId != System.Threading.Volatile.Read(ref hubRequestId)) return;

                        var root = doc.RootElement;
                        if (!root.TryGetProperty("result", out var result)
                            || !result.TryGetProperty("scripts", out var scripts)
                            || scripts.ValueKind != JsonValueKind.Array)
                        {
                            string apiMessage = ReadString(root, "message", "Unexpected response from ScriptBlox.");
                            SetHubStatus(apiMessage);
                            return;
                        }

                        if (requestId != System.Threading.Volatile.Read(ref hubRequestId)) return;

                        int count = 0;
                        foreach (var scriptElem in scripts.EnumerateArray())
                        {
                            if (scriptElem.ValueKind != JsonValueKind.Object) continue;

                            string title = ReadString(scriptElem, "title", "Untitled Script");
                            string scriptCode = ReadString(scriptElem, "script", "");
                            string slug = ReadString(scriptElem, "slug", "");
                            string gameName = "Universal Script";
                            string imageUrl = ReadString(scriptElem, "image", "");

                            if (scriptElem.TryGetProperty("game", out var gameElem) && gameElem.ValueKind == JsonValueKind.Object)
                            {
                                gameName = ReadString(gameElem, "name", gameName);
                                if (string.IsNullOrWhiteSpace(imageUrl))
                                    imageUrl = ReadString(gameElem, "imageUrl", "");
                            }

                            CreateScriptCard(title, gameName, imageUrl, scriptCode, slug);
                            count++;
                        }

                        if (count == 0)
                        {
                            SetHubStatus("No scripts found.");
                        }
                        else
                        {
                            SetHubStatus("");
                        }
                    }
                }
            }
            catch (TaskCanceledException)
            {
                if (requestId == System.Threading.Volatile.Read(ref hubRequestId))
                    SetHubStatus("ScriptBlox request timed out. Press Enter to retry.");
            }
            catch (HttpRequestException ex)
            {
                if (requestId == System.Threading.Volatile.Read(ref hubRequestId))
                {
                    SetHubStatus(ex.StatusCode.HasValue
                        ? $"ScriptBlox returned HTTP {(int)ex.StatusCode.Value}. Press Enter to retry."
                        : "Could not reach ScriptBlox. Check the connection and press Enter to retry.");
                }
            }
            catch (JsonException)
            {
                if (requestId == System.Threading.Volatile.Read(ref hubRequestId))
                    SetHubStatus("ScriptBlox returned data that could not be read.");
            }
            catch
            {
                if (requestId == System.Threading.Volatile.Read(ref hubRequestId))
                    SetHubStatus("Could not display ScriptBlox results. Press Enter to retry.");
            }
        }

        void SetHubStatus(string message)
        {
            HubStatus.Text = message;
            HubStatus.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
        }

        static string ReadString(JsonElement element, string propertyName, string fallback)
        {
            return element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? fallback
                : fallback;
        }

        void CreateScriptCard(string title, string gameInfo, string imageUrl, string scriptCode, string slug)
        {
            var cardBorder = new Border
            {
                Width = 420,
                Height = 240,
                Margin = new Thickness(0, 0, 12, 20),
                Background = (Brush)FindResource("Panel"),
                BorderBrush = (Brush)FindResource("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8)
            };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(120) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var imgBorder = new Border
            {
                CornerRadius = new CornerRadius(8, 8, 0, 0),
                Background = new SolidColorBrush(Color.FromRgb(0x22, 0x22, 0x22)),
                ClipToBounds = true
            };

            if (!string.IsNullOrEmpty(imageUrl))
            {
                try
                {
                    var img = new Image
                    {
                        Source = new BitmapImage(new Uri(imageUrl.StartsWith("http") ? imageUrl : "https://scriptblox.com" + imageUrl)),
                        Stretch = Stretch.UniformToFill
                    };
                    imgBorder.Child = img;
                }
                catch
                {
                    imgBorder.Child = new TextBlock { Text = gameInfo, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(Color.FromRgb(0x44, 0x44, 0x44)) };
                }
            }
            else
            {
                imgBorder.Child = new TextBlock { Text = gameInfo, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(Color.FromRgb(0x44, 0x44, 0x44)) };
            }
            Grid.SetRow(imgBorder, 0);
            grid.Children.Add(imgBorder);

            var contentGrid = new Grid { Margin = new Thickness(16, 12, 16, 12) };
            contentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            contentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            contentGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var titleBlock = new TextBlock
            {
                Text = title,
                FontSize = 13,
                Style = (Style)FindResource("Bold"),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetRow(titleBlock, 0);
            contentGrid.Children.Add(titleBlock);

            var infoPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            infoPanel.Children.Add(new TextBlock { Text = gameInfo, FontSize = 11, Foreground = (Brush)FindResource("Muted") });
            infoPanel.Children.Add(new TextBlock { Text = "✔", Foreground = new SolidColorBrush(Color.FromRgb(0xE5, 0x33, 0x3A)), FontSize = 11, Margin = new Thickness(4, 0, 0, 0) });
            Grid.SetRow(infoPanel, 1);
            contentGrid.Children.Add(infoPanel);

            var btnGrid = new Grid { Margin = new Thickness(0, 12, 0, 0) };
            btnGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            btnGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            btnGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var execBtn = new Button
            {
                Style = (Style)FindResource("ActionBtn"),
                Background = new SolidColorBrush(Color.FromRgb(0x15, 0x15, 0x15)),
                Margin = new Thickness(0),
                Height = 32,
                Content = new TextBlock { Text = "LOAD", Foreground = (Brush)FindResource("Text"), Style = (Style)FindResource("Bold"), FontSize = 11 }
            };
            execBtn.Click += (s, e) =>
            {
                if (current != null)
                {
                    current.Text = scriptCode;
                    SetEditorText(scriptCode);
                }
                else
                {
                    var doc = AddTab();
                    doc.Text = scriptCode;
                    SetEditorText(scriptCode);
                }
                ShowPage(Page.Editor);
            };
            Grid.SetColumn(execBtn, 0);
            btnGrid.Children.Add(execBtn);

            var extBtn = new Button
            {
                Style = (Style)FindResource("ActionBtn"),
                Width = 32,
                Padding = new Thickness(0),
                Margin = new Thickness(0),
                Height = 32,
                Content = new Icon { Data = (Geometry)FindResource("I.External"), Width = 14, Height = 14, Stroke = (Brush)FindResource("Text") }
            };
            extBtn.Click += (s, e) =>
            {
                if (!string.IsNullOrEmpty(slug))
                {
                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo($"https://scriptblox.com/script/{Uri.EscapeDataString(slug)}") { UseShellExecute = true }); } catch { }
                }
            };
            Grid.SetColumn(extBtn, 2);
            btnGrid.Children.Add(extBtn);

            Grid.SetRow(btnGrid, 2);
            contentGrid.Children.Add(btnGrid);

            Grid.SetRow(contentGrid, 1);
            grid.Children.Add(contentGrid);

            cardBorder.Child = grid;
            HubCardsPanel.Children.Add(cardBorder);
        }

        void BtnAlwaysOnTop_Click(object sender, RoutedEventArgs e)
        {
            alwaysOnTop = !alwaysOnTop;
            Topmost = alwaysOnTop;
            TxtAlwaysOnTop.Text = alwaysOnTop ? "Enabled" : "Disabled";
            TxtAlwaysOnTop.Foreground = alwaysOnTop ? (Brush)FindResource("Positive") : (Brush)FindResource("Muted");
            TxtAlwaysOnTop.Style = alwaysOnTop ? (Style)FindResource("Bold") : null;
        }

        void BtnAutoAttach_Click(object sender, RoutedEventArgs e)
        {
            autoAttach = !autoAttach;
            TxtAutoAttach.Text = autoAttach ? "Enabled" : "Disabled";
            TxtAutoAttach.Foreground = autoAttach ? (Brush)FindResource("Positive") : (Brush)FindResource("Muted");
            TxtAutoAttach.Style = autoAttach ? (Style)FindResource("Bold") : null;

            if (quorumReady)
            {
                try { quorum.SetAutoAttach(autoAttach); }
                catch (Exception ex) { Log("Auto attach failed: " + ex.Message, ErrorC); }
            }
        }

        void BtnShowTerminal_Click(object sender, RoutedEventArgs e)
        {
            showTerminal = !showTerminal;
            TerminalPanel.Visibility = showTerminal ? Visibility.Visible : Visibility.Collapsed;
            TerminalRow.Height = showTerminal ? new GridLength(150) : new GridLength(0);
            
            TxtShowTerminal.Text = showTerminal ? "Enabled" : "Disabled";
            TxtShowTerminal.Foreground = showTerminal ? (Brush)FindResource("Positive") : (Brush)FindResource("Muted");
            TxtShowTerminal.Style = showTerminal ? (Style)FindResource("Bold") : null;
        }

        void SliderFontSize_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtFontSize == null) return;
            int val = (int)e.NewValue;
            TxtFontSize.Text = val + "px";
            editorFontSize = val;
            PushEditorFont();
        }

        void BtnCpuLimiter_Click(object sender, RoutedEventArgs e)
        {
            cpuLimiter = !cpuLimiter;
            SliderCpu.IsEnabled = cpuLimiter;

            TxtCpuLimiter.Text = cpuLimiter ? "Enabled" : "Disabled";
            TxtCpuLimiter.Foreground = cpuLimiter ? (Brush)FindResource("Positive") : (Brush)FindResource("Muted");
            TxtCpuLimiter.Style = cpuLimiter ? (Style)FindResource("Bold") : null;
        }

        void SliderCpu_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtCpuIntensity == null) return;
            TxtCpuIntensity.Text = (int)e.NewValue + "%";
        }

        void BtnHardwareAccel_Click(object sender, RoutedEventArgs e)
        {
            hardwareAccel = !hardwareAccel;
            TxtHardwareAccel.Text = hardwareAccel ? "Enabled" : "Disabled";
            TxtHardwareAccel.Foreground = hardwareAccel ? (Brush)FindResource("Positive") : (Brush)FindResource("Muted");
            TxtHardwareAccel.Style = hardwareAccel ? (Style)FindResource("Bold") : null;
        }

        void BtnRestoreOnExit_Click(object sender, RoutedEventArgs e)
        {
            restoreOnExit = !restoreOnExit;
            TxtRestoreOnExit.Text = restoreOnExit ? "Enabled" : "Disabled";
            TxtRestoreOnExit.Foreground = restoreOnExit ? (Brush)FindResource("Positive") : (Brush)FindResource("Muted");
            TxtRestoreOnExit.Style = restoreOnExit ? (Style)FindResource("Bold") : null;
        }

        void BtnInGameConsole_Click(object sender, RoutedEventArgs e)
        {
            inGameConsole = !inGameConsole;
            TxtInGameConsole.Text = inGameConsole ? "Enabled" : "Disabled";
            TxtInGameConsole.Foreground = inGameConsole ? (Brush)FindResource("Positive") : (Brush)FindResource("Muted");
            TxtInGameConsole.Style = inGameConsole ? (Style)FindResource("Bold") : null;

            ApplyInternalUI();
            Log(inGameConsole ? "In-game console enabled. Attach to see it." : "In-game console disabled.", SoftC);
        }

        async void BtnUnpatchNow_Click(object sender, RoutedEventArgs e)
        {
            if (!quorumReady) { Log("Legend core is not loaded.", ErrorC); return; }
            if (busy) { Log("Another operation is still running.", WarningC); return; }

            busy = true;
            try
            {
                if (!quorum.HasPatchedInstall())
                {
                    Log("No patched Roblox install to restore.", SoftC);
                    return;
                }

                bool restored = await Task.Run(() => quorum.UnPatch());
                Log(restored ? "Roblox restored to the original binary." : "Nothing restored. Close Roblox and try again.",
                    restored ? PositiveC : WarningC);
            }
            catch (Exception ex) { Log("Restore failed: " + ex.Message, ErrorC); }
            finally { busy = false; }
        }

        void BtnResetSettings_Click(object sender, RoutedEventArgs e)
        {
            if (themeIndex != 0) ApplyTheme(0);
            if (alwaysOnTop) BtnAlwaysOnTop_Click(null, null);
            if (autoAttach) BtnAutoAttach_Click(null, null);
            if (!showTerminal) BtnShowTerminal_Click(null, null);
            if (cpuLimiter) BtnCpuLimiter_Click(null, null);
            if (!hardwareAccel) BtnHardwareAccel_Click(null, null);
            if (!restoreOnExit) BtnRestoreOnExit_Click(null, null);
            if (inGameConsole) BtnInGameConsole_Click(null, null);
            SliderFontSize.Value = 13;
            SliderCpu.Value = 10;
            SetEditorAccent(0);
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        const int DWMWCP_ROUND = 2;

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            try
            {
                int round = DWMWCP_ROUND;
                DwmSetWindowAttribute(new WindowInteropHelper(this).Handle,
                    DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
            }
            catch (Exception) { }
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            base.OnClosing(e);
            if (e.Cancel) return;

            try
            {
                if (quorumReady && restoreOnExit && quorum.HasPatchedInstall())
                    quorum.ShowUnPatchPrompt(new WindowInteropHelper(this).Handle);
            }
            catch (Exception ex) { Log("Restore failed: " + ex.Message, ErrorC); }
        }

        protected override void OnClosed(EventArgs e)
        {
            try { if (quorumReady) quorum.Detach(); } catch (Exception) { }
            base.OnClosed(e);
        }
    }
}
