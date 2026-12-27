// Widget manager for the Windows 11 desktop: starts, stops, installs, updates and removes
// the widgets in github.com/MrPretorius/Misc, itself included.
// One file, C# 5, WPF. install.cmd builds it with the compiler that ships with Windows.
//
// How updates work
//     Each widget is one source file. Its installed copy is kept beside the program
//     (%LOCALAPPDATA%\<Id>\<Id>.cs) and compared with the newest one on the main branch.
//     An update downloads that file, builds it with Windows' own compiler, and only then
//     swaps the program. If the build fails or the new program does not stay running,
//     the old one stays or comes back. Settings files are never touched.
//     Nothing is installed or updated until a button is pressed.
//
// What it contacts, without signing in and without sending anything about this PC:
//     api.github.com             the list of changes to each file (60 requests an hour without sign-in)
//         https://docs.github.com/en/rest/commits/commits#list-commits
//         https://docs.github.com/en/rest/using-the-rest-api/rate-limits-for-the-rest-api
//     raw.githubusercontent.com  the files
//
// The list of widgets is widgets.json, so a new widget needs no change to this program.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using Path = System.IO.Path;

namespace WidgetManager
{
    // ----------------------------------------------------------- catalogue

    // Something went wrong that can be told to the user as it is.
    public class Problem : Exception
    {
        public Problem(string message) : base(message) { }
    }

    // One entry of widgets.json, and where that widget lives on this PC.
    public class WidgetInfo
    {
        public string Id, Name, About, Source;
        public string[] References;

        public bool IsManager { get { return Id == "WidgetManager"; } }
        public string Folder { get { return Path.Combine(Places.Local, Id); } }
        public string Program { get { return Path.Combine(Folder, Id + ".exe"); } }
        public string SourceCopy { get { return Path.Combine(Folder, Id + ".cs"); } }
        public string OldProgram { get { return Path.Combine(Folder, Id + ".previous.exe"); } }
        public string OldSource { get { return Path.Combine(Folder, Id + ".previous.cs"); } }
        public string BuildFolder { get { return Path.Combine(Folder, "update"); } }
    }

    public static class Places
    {
        public static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        public static readonly string Folder = Path.Combine(Local, "WidgetManager");
        public static readonly string Catalogue = Path.Combine(Folder, "widgets.json");
    }

    public static class Catalogue
    {
        // Names become paths, a registry value and compiler arguments, so only plain ones are accepted.
        static readonly Regex GoodId = new Regex(@"\A[A-Za-z][A-Za-z0-9]{0,40}\z");
        static readonly Regex GoodSource = new Regex(@"\A[A-Za-z0-9-]+/[A-Za-z0-9]+\.cs\z");
        static readonly string[] KnownReferences =
            { "PresentationCore", "PresentationFramework", "WindowsBase", "System.Xaml", "System.Web.Extensions" };

        public static List<WidgetInfo> Parse(string json)
        {
            var found = new List<WidgetInfo>();
            try
            {
                var root = (IDictionary<string, object>)new JavaScriptSerializer().DeserializeObject(json);
                foreach (IDictionary<string, object> each in (object[])root["widgets"])
                {
                    var info = new WidgetInfo
                    {
                        Id = (string)each["id"], Name = (string)each["name"], About = (string)each["about"], Source = (string)each["source"],
                        References = ((object[])each["references"]).Cast<string>().ToArray()
                    };
                    if (!GoodId.IsMatch(info.Id) || !GoodSource.IsMatch(info.Source) ||
                        info.References.Except(KnownReferences).Any() || found.Exists(f => f.Id == info.Id))
                        throw new Problem("The list of widgets has an entry that is not allowed.");
                    found.Add(info);
                }
            }
            catch (Problem) { throw; }
            catch (Exception e)
            {
                if (e is ArgumentException || e is InvalidOperationException || e is InvalidCastException ||
                    e is KeyNotFoundException || e is NullReferenceException)
                    throw new Problem("The list of widgets could not be read.");
                throw;
            }
            // The manager itself always comes last.
            return found.OrderBy(f => f.IsManager).ToList();
        }
    }

    // -------------------------------------------------------------- GitHub

    public class Change
    {
        public string Commit, Title;
        public DateTime Date;        // local time
    }

    public static class GitHub
    {
        const string Api = "https://api.github.com/repos/MrPretorius/Misc";
        const string Raw = "https://raw.githubusercontent.com/MrPretorius/Misc";
        public const string Page = "https://github.com/MrPretorius/Misc";
        public const int HistoryLength = 20;

        // A file at a given commit never changes, so it is downloaded once.
        static readonly Dictionary<string, byte[]> cache = new Dictionary<string, byte[]>();

        public static string LatestCatalogue() { return Encoding.UTF8.GetString(Get(Raw + "/main/widget-manager/widgets.json")); }

        // The changes to one file, newest first. Empty if the file is not on the main branch.
        public static List<Change> History(string file)
        {
            string json = Encoding.UTF8.GetString(Get(Api + "/commits?sha=main&per_page=" + HistoryLength + "&path=" + Uri.EscapeDataString(file)));
            var changes = new List<Change>();
            try
            {
                foreach (IDictionary<string, object> each in (object[])new JavaScriptSerializer().DeserializeObject(json))
                {
                    var commit = (IDictionary<string, object>)each["commit"];
                    var committer = (IDictionary<string, object>)commit["committer"];
                    changes.Add(new Change
                    {
                        Commit = (string)each["sha"],
                        Title = ((string)commit["message"]).Split('\n')[0].Trim(),
                        Date = DateTime.Parse((string)committer["date"], CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal).ToLocalTime()
                    });
                }
            }
            catch (Exception e)
            {
                if (e is ArgumentException || e is InvalidOperationException || e is InvalidCastException ||
                    e is KeyNotFoundException || e is NullReferenceException || e is FormatException)
                    throw new Problem("GitHub sent an answer that could not be read.");
                throw;
            }
            return changes;
        }

        public static byte[] File(string file, string commit)
        {
            string address = Raw + "/" + commit + "/" + file;
            lock (cache)
            {
                byte[] known;
                if (cache.TryGetValue(address, out known)) return known;
            }
            byte[] content = Get(address);
            lock (cache) cache[address] = content;
            return content;
        }

        static byte[] Get(string address)
        {
            var request = (HttpWebRequest)WebRequest.Create(address);
            request.UserAgent = "WidgetManager";         // GitHub refuses requests without one
            request.Timeout = request.ReadWriteTimeout = 20000;
            request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            try
            {
                using (var response = request.GetResponse())
                using (var stream = response.GetResponseStream())
                using (var memory = new MemoryStream())
                {
                    stream.CopyTo(memory);
                    return memory.ToArray();
                }
            }
            catch (WebException e)
            {
                var answer = e.Response as HttpWebResponse;
                int status = answer == null ? 0 : (int)answer.StatusCode;
                if (answer != null) answer.Close();
                if (status == 403 || status == 429) throw new Problem("GitHub's hourly limit is reached. Try again later.");
                if (status == 404) throw new Problem("Not found on GitHub.");
                throw new Problem(status == 0 ? "GitHub could not be reached." : "GitHub answered with error " + status + ".");
            }
            catch (IOException) { throw new Problem("The connection to GitHub was lost."); }
        }
    }

    // ------------------------------------------------------------ this PC

    public enum Version
    {
        Unchecked,        // GitHub has not answered yet
        Current,
        Behind,           // an older version from GitHub
        Unknown,          // installed without a copy of its source
        Different,        // not a version GitHub has had, so it could be newer: never replaced unasked
        NotPublished      // not on the main branch
    }

    public class Widget
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public WidgetInfo Info;
        public bool Installed, Running, StartsWithWindows;
        public Version Version;
        public List<Change> New = new List<Change>();      // what an update brings, newest first
        public string Latest;                               // the newest commit, or null
        public string Step;                                 // what is being done now, or null
        public string Failure;                              // why the last action failed, or null

        public bool UpdateOffered
        {
            get { return Installed && Latest != null && (Version == Version.Behind || Version == Version.Unknown); }
        }

        // ---- state

        public void Look()
        {
            Installed = File.Exists(Info.Program);
            Process[] running = Processes();
            Running = running.Length > 0;
            foreach (Process p in running) p.Dispose();
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                StartsWithWindows = key != null && key.GetValue(Info.Id) != null;
        }

        // Compares the installed source with GitHub's. Runs outside the window's thread.
        public void Check()
        {
            List<Change> history = GitHub.History(Info.Source);
            var version = Version.Unchecked;
            var news = new List<Change>();
            if (history.Count == 0) version = Version.NotPublished;
            else if (File.Exists(Info.Program))
            {
                string mine = File.Exists(Info.SourceCopy) ? Plain(File.ReadAllBytes(Info.SourceCopy)) : null;
                if (mine == null) version = Version.Unknown;
                else
                {
                    int at = history.FindIndex(change => Plain(GitHub.File(Info.Source, change.Commit)) == mine);
                    version = at == 0 ? Version.Current
                        : at > 0 ? Version.Behind
                        : history.Count == GitHub.HistoryLength ? Version.Unknown : Version.Different;
                    news = at >= 0 ? history.GetRange(0, at) : version == Version.Different ? news : history;
                }
            }
            New = news;
            Latest = history.Count == 0 ? null : history[0].Commit;
            Version = version;
        }

        // Git can change line endings on the way to a PC. That is not a different version.
        static string Plain(byte[] source) { return Encoding.UTF8.GetString(source).Replace("\r\n", "\n").TrimStart('\uFEFF'); }

        Process[] Processes()
        {
            int session;
            using (Process me = Process.GetCurrentProcess()) session = me.SessionId;
            var mine = new List<Process>();
            foreach (Process p in Process.GetProcessesByName(Info.Id))
            {
                bool ours;                                   // not those of another user of this PC
                try { ours = p.SessionId == session; }
                catch (InvalidOperationException) { ours = false; }       // it has just ended
                if (ours) mine.Add(p);
                else p.Dispose();
            }
            return mine.ToArray();
        }

        // ---- actions

        public void Start()
        {
            try { Process.Start(new ProcessStartInfo(Info.Program) { UseShellExecute = false, WorkingDirectory = Info.Folder }).Dispose(); }
            catch (System.ComponentModel.Win32Exception e) { throw new Problem("Windows did not start it: " + e.Message); }
        }

        // The widgets save every change at once, so ending them loses nothing.
        public void Stop()
        {
            foreach (Process p in Processes())
                using (p)
                {
                    try
                    {
                        p.Kill();
                        if (!p.WaitForExit(5000)) throw new Problem("It did not stop.");
                    }
                    catch (InvalidOperationException) { }    // it had just ended
                    catch (System.ComponentModel.Win32Exception e) { throw new Problem("Windows did not stop it: " + e.Message); }
                }
        }

        public void SetStartup(bool on)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) key.SetValue(Info.Id, "\"" + Info.Program + "\"");
                else key.DeleteValue(Info.Id, false);
            }
        }

        // Removes the program. The settings stay, so that a later install finds the same places and styles.
        public void Remove()
        {
            Stop();
            SetStartup(false);
            foreach (string file in new[] { Info.Program, Info.SourceCopy, Info.OldProgram, Info.OldSource }) File.Delete(file);
            if (Directory.Exists(Info.BuildFolder)) Directory.Delete(Info.BuildFolder, true);
        }

        // Builds in a folder of its own, so a failure leaves the installed program alone.
        public void Build(byte[] source)
        {
            if (Directory.Exists(Info.BuildFolder)) Directory.Delete(Info.BuildFolder, true);
            Directory.CreateDirectory(Info.BuildFolder);
            string file = Path.Combine(Info.BuildFolder, Info.Id + ".cs"), program = Path.Combine(Info.BuildFolder, Info.Id + ".exe");
            File.WriteAllBytes(file, source);

            string windows = RuntimeEnvironment.GetRuntimeDirectory(), compiler = Path.Combine(windows, "csc.exe");
            if (!File.Exists(compiler)) throw new Problem("The compiler that ships with Windows was not found.");
            var arguments = new StringBuilder("/nologo /target:winexe /optimize+ /out:\"" + program + "\"");
            foreach (string name in Info.References)
            {
                string inWpf = Path.Combine(windows, "WPF", name + ".dll");
                arguments.Append(" /r:\"" + (File.Exists(inWpf) ? inWpf : Path.Combine(windows, name + ".dll")) + "\"");
            }
            arguments.Append(" \"" + file + "\"");

            var start = new ProcessStartInfo(compiler, arguments.ToString())
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, WorkingDirectory = Info.BuildFolder
            };
            using (Process p = Process.Start(start))
            {
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                if (p.ExitCode == 0 && File.Exists(program)) return;
                string error = output.Split('\n').FirstOrDefault(line => line.Contains("error")) ?? "no reason given";
                throw new Problem("It could not be built: " + error.Trim());
            }
        }

        // Puts the built program in place and keeps the old one. A running program can be renamed, not overwritten.
        public void Swap()
        {
            File.Delete(Info.OldProgram);
            File.Delete(Info.OldSource);
            if (File.Exists(Info.Program)) File.Move(Info.Program, Info.OldProgram);
            if (File.Exists(Info.SourceCopy)) File.Move(Info.SourceCopy, Info.OldSource);
            try
            {
                File.Move(Path.Combine(Info.BuildFolder, Info.Id + ".exe"), Info.Program);
                File.Move(Path.Combine(Info.BuildFolder, Info.Id + ".cs"), Info.SourceCopy);
            }
            catch (Exception) { SwapBack(); throw; }
            try { Directory.Delete(Info.BuildFolder, true); }
            catch (IOException) { }                          // cleared by the next build
            catch (UnauthorizedAccessException) { }
        }

        public void SwapBack()
        {
            File.Delete(Info.Program);
            File.Delete(Info.SourceCopy);
            if (File.Exists(Info.OldProgram)) File.Move(Info.OldProgram, Info.Program);
            if (File.Exists(Info.OldSource)) File.Move(Info.OldSource, Info.SourceCopy);
        }
    }

    public class Settings
    {
        public const double MinScale = 0.7, MaxScale = 2;
        public double Left = double.NaN, Top = double.NaN, Scale = 1;
        public bool OnTop;
        static readonly string FilePath = Path.Combine(Places.Folder, "settings.ini");

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                foreach (string line in File.ReadAllLines(FilePath))
                {
                    int eq = line.IndexOf('=');
                    if (eq < 1) continue;
                    string key = line.Substring(0, eq).Trim(), value = line.Substring(eq + 1).Trim();
                    double n;
                    bool number = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out n);
                    if (key == "left" && number) s.Left = n;
                    else if (key == "top" && number) s.Top = n;
                    else if (key == "scale" && number) s.Scale = Math.Max(MinScale, Math.Min(MaxScale, n));
                    else if (key == "ontop") s.OnTop = value == "1";
                }
            }
            catch (IOException) { }                    // first run: no file yet
            catch (UnauthorizedAccessException) { }
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Places.Folder);
                File.WriteAllLines(FilePath, new[]
                {
                    "left=" + Left.ToString(CultureInfo.InvariantCulture),
                    "top=" + Top.ToString(CultureInfo.InvariantCulture),
                    "scale=" + Scale.ToString(CultureInfo.InvariantCulture),
                    "ontop=" + (OnTop ? "1" : "0")
                });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    // --------------------------------------------------------------- looks

    static class Look
    {
        public static readonly Brush Ink = Flat(0x24, 0x20, 0x1B), Faded = Flat(0x5A, 0x53, 0x46), Red = Flat(0xB3, 0x26, 0x1E),
            Green = Flat(0x2F, 0x9E, 0x4F), Amber = Flat(0xE0, 0x8A, 0x00), Unlit = Flat(0x8F, 0x8A, 0x7E), Line = Flat(0xC9, 0xBF, 0xA6);
        public static readonly FontFamily Plate = new FontFamily("Bahnschrift, DIN Alternate, Segoe UI, Arial"), Body = new FontFamily("Segoe UI, Arial");

        static Brush Flat(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        public static Brush Down(params string[] colours)
        {
            var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            for (int i = 0; i < colours.Length; i++)
                brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(colours[i]), i / (double)(colours.Length - 1)));
            brush.Freeze();
            return brush;
        }

        const string Xmlns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";

        static readonly ControlTemplate Key = (ControlTemplate)XamlReader.Parse(
            "<ControlTemplate " + Xmlns + " TargetType='Button'>" +
            "<Border x:Name='face' CornerRadius='3' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' Padding='{TemplateBinding Padding}'>" +
            "<ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/></Border>" +
            "<ControlTemplate.Triggers>" +
            "<Trigger Property='IsMouseOver' Value='True'><Setter TargetName='face' Property='Opacity' Value='0.8'/></Trigger>" +
            "<Trigger Property='IsPressed' Value='True'><Setter TargetName='face' Property='Opacity' Value='0.6'/></Trigger>" +
            "<Trigger Property='IsEnabled' Value='False'><Setter TargetName='face' Property='Opacity' Value='0.4'/></Trigger>" +
            "</ControlTemplate.Triggers></ControlTemplate>");

        // A lever that lies left for off and right for on.
        static readonly ControlTemplate Lever = (ControlTemplate)XamlReader.Parse(
            "<ControlTemplate " + Xmlns + " TargetType='ToggleButton'>" +
            "<Grid Width='44' Height='22' Background='Transparent'>" +
            "<Border x:Name='slot' CornerRadius='11' Background='#FF8F8A7E' BorderBrush='#FF5A5346' BorderThickness='1'/>" +
            "<Border x:Name='knob' Width='16' Height='16' CornerRadius='8' HorizontalAlignment='Left' Margin='3,0,3,0' Background='#FFFFFDF6' BorderBrush='#FF5A5346' BorderThickness='1'/></Grid>" +
            "<ControlTemplate.Triggers>" +
            "<Trigger Property='IsChecked' Value='True'><Setter TargetName='slot' Property='Background' Value='#FF2F9E4F'/><Setter TargetName='knob' Property='HorizontalAlignment' Value='Right'/></Trigger>" +
            "<Trigger Property='IsMouseOver' Value='True'><Setter TargetName='slot' Property='Opacity' Value='0.8'/></Trigger>" +
            "<Trigger Property='IsEnabled' Value='False'><Setter TargetName='slot' Property='Opacity' Value='0.4'/></Trigger>" +
            "</ControlTemplate.Triggers></ControlTemplate>");

        public static TextBlock Text(string text, double size, Brush colour)
        {
            return new TextBlock { Text = text, FontSize = size, Foreground = colour, FontFamily = Body, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        }

        // Nothing here takes the keyboard focus: that would bring the panel in front of the program in use.
        public static Button Button(string text, bool strong, Action action)
        {
            var label = Text(text, 12, strong ? Flat(0xFF, 0xFD, 0xF6) : Ink);
            label.FontWeight = FontWeights.SemiBold;
            var button = new Button
            {
                Template = Key, Content = label, Focusable = false, Padding = new Thickness(10, 3, 10, 4), Margin = new Thickness(0, 0, 6, 0),
                Background = strong ? Ink : Brushes.Transparent, BorderBrush = strong ? Ink : Unlit, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(button, text);
            button.Click += delegate { action(); };
            return button;
        }

        public static ToggleButton Switch(string name, bool on, Action<bool> action)
        {
            var lever = new ToggleButton { Template = Lever, IsChecked = on, Focusable = false, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(lever, name);
            lever.Click += delegate { action(lever.IsChecked == true); };
            return lever;
        }

        public static FrameworkElement Screw(double turn)
        {
            var screw = new Grid { Width = 11, Height = 11, VerticalAlignment = VerticalAlignment.Center };
            screw.Children.Add(new Ellipse { Fill = Down("#FFF7F5EE", "#FF9B9689"), Stroke = Unlit, StrokeThickness = 1 });
            screw.Children.Add(new Rectangle
            {
                Width = 8, Height = 1.4, Fill = Faded, RenderTransformOrigin = new Point(.5, .5), RenderTransform = new RotateTransform(turn),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            });
            return screw;
        }
    }

    // -------------------------------------------------------------- window

    public class ManagerWindow : Window
    {
        static readonly TimeSpan CheckEvery = TimeSpan.FromHours(6), RetryAfter = TimeSpan.FromMinutes(10);

        readonly Settings settings = Settings.Load();
        readonly ScaleTransform zoom = new ScaleTransform(1, 1);
        readonly StackPanel rows = new StackPanel();
        readonly ScrollViewer scroller = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        readonly DockPanel footer = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        readonly DispatcherTimer lookTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        readonly DispatcherTimer lowerTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };

        List<Widget> widgets = new List<Widget>();
        string open;                          // the id of the widget whose details are shown
        string removing;                      // the id of the widget that asks "Remove?"
        bool busy, checking;
        DateTime lastCheck = DateTime.MinValue, nextCheck = DateTime.MinValue;
        string checkFailure;

        IntPtr handle, hook;
        Native.WinEventProc hookProc;         // kept in a field so it is not garbage collected
        bool desktopShown, called;

        public ManagerWindow()
        {
            Title = "Widget manager";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Focusable = false;
            SizeToContent = SizeToContent.WidthAndHeight;
            UseLayoutRounding = true;
            Content = BuildPanel();
            zoom.ScaleX = zoom.ScaleY = settings.Scale;

            LoadCatalogue();
            Draw();

            SourceInitialized += OnSourceReady;
            SizeChanged += delegate { if (IsLoaded) KeepOnScreen(); };
            Loaded += delegate
            {
                if (double.IsNaN(settings.Left) || double.IsNaN(settings.Top)) FirstPlace();
                KeepOnScreen();
                lookTimer.Tick += delegate { Tick(); };
                lookTimer.Start();
                CheckForUpdates();
            };
            lowerTimer.Tick += delegate
            {
                if (IsMouseOver) return;
                lowerTimer.Stop();
                called = false;
                ApplyLayer();
            };
            Closed += delegate { if (hook != IntPtr.Zero) Native.UnhookWinEvent(hook); };
        }

        // ---- the panel

        FrameworkElement BuildPanel()
        {
            var title = new TextBlock
            {
                Text = "WIDGET MANAGER", FontFamily = Look.Plate, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Look.Ink,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            FrameworkElement left = Look.Screw(35), right = Look.Screw(-20);
            DockPanel.SetDock(left, Dock.Left);
            DockPanel.SetDock(right, Dock.Right);
            header.Children.Add(left);
            header.Children.Add(right);
            header.Children.Add(title);

            var body = new DockPanel();
            DockPanel.SetDock(header, Dock.Top);
            DockPanel.SetDock(footer, Dock.Bottom);
            scroller.Content = rows;
            scroller.MaxHeight = Math.Max(200, SystemParameters.WorkArea.Height / settings.Scale - 130);
            body.Children.Add(header);
            body.Children.Add(footer);
            body.Children.Add(scroller);

            var plate = new Border
            {
                Width = 440, Padding = new Thickness(14, 10, 14, 12), CornerRadius = new CornerRadius(8), Child = body,
                Background = Look.Down("#FFF8F3E6", "#FFE9E1CC"), BorderBrush = Look.Down("#FFF7F5EE", "#FF8F8A7E", "#FFD8D3C6"), BorderThickness = new Thickness(5)
            };
            // The shadow is a sibling, so that the text above it stays sharp.
            var shadow = new Border { CornerRadius = new CornerRadius(8), Background = Look.Unlit, Effect = new DropShadowEffect { BlurRadius = 10, ShadowDepth = 3, Direction = 270, Opacity = .45 } };
            var root = new Grid { Margin = new Thickness(10, 7, 10, 13), LayoutTransform = zoom };
            root.Children.Add(shadow);
            root.Children.Add(plate);
            WireMoving(plate);
            return root;
        }

        void Draw()
        {
            rows.Children.Clear();
            foreach (Widget widget in widgets) rows.Children.Add(Row(widget));

            footer.Children.Clear();
            List<Widget> behind = widgets.FindAll(w => w.UpdateOffered);
            Button check = Look.Button(checking ? "Checking..." : "Check now", false, CheckForUpdates);
            check.IsEnabled = !busy && !checking;
            check.Margin = new Thickness(6, 0, 0, 0);
            DockPanel.SetDock(check, Dock.Right);
            footer.Children.Add(check);
            if (behind.Count > 1)
            {
                Button all = Look.Button("Update all " + behind.Count, true, delegate { Do(behind, "Update"); });
                all.IsEnabled = !busy && !checking;
                all.Margin = new Thickness(6, 0, 0, 0);
                DockPanel.SetDock(all, Dock.Right);
                footer.Children.Add(all);
            }
            string note = checkFailure ?? (lastCheck == DateTime.MinValue ? "Not checked yet" : "Checked " + Day(lastCheck) + " " + lastCheck.ToString("HH:mm", CultureInfo.InvariantCulture));
            footer.Children.Add(Look.Text(note, 11.5, checkFailure == null ? Look.Faded : Look.Red));
        }

        static string Day(DateTime date)
        {
            return date.Date == DateTime.Today ? "today" : date.ToString("d MMM", CultureInfo.InvariantCulture);
        }

        FrameworkElement Row(Widget widget)
        {
            var row = new StackPanel();
            var line = new DockPanel { Margin = new Thickness(0, 9, 0, 9), Background = Brushes.Transparent };
            var lamp = new Ellipse
            {
                Width = 12, Height = 12, Margin = new Thickness(0, 0, 10, 0), Stroke = Look.Faded, StrokeThickness = 1,
                Fill = widget.UpdateOffered ? Look.Amber : widget.Running ? Look.Green : Look.Unlit
            };
            line.Children.Add(lamp);

            bool showing = open == widget.Info.Id;
            Button more = Look.Button(showing ? "Less" : "More", false, delegate
            {
                open = showing ? null : widget.Info.Id;
                removing = null;
                Draw();
            });
            more.Margin = new Thickness(8, 0, 0, 0);
            AutomationProperties.SetName(more, (showing ? "Less about " : "More about ") + widget.Info.Name);
            DockPanel.SetDock(more, Dock.Right);
            line.Children.Add(more);

            if (widget.Installed && !widget.Info.IsManager)
            {
                ToggleButton lever = Look.Switch("Run " + widget.Info.Name, widget.Running, on => Do(widget, on ? "Start" : "Stop"));
                lever.IsEnabled = !busy;
                lever.Margin = new Thickness(8, 0, 0, 0);
                DockPanel.SetDock(lever, Dock.Right);
                line.Children.Add(lever);
            }
            if (widget.UpdateOffered || (!widget.Installed && widget.Latest != null))
            {
                Button get = Look.Button(widget.Installed ? "Update" : "Install", true, delegate { Do(widget, "Update"); });
                AutomationProperties.SetName(get, (widget.Installed ? "Update " : "Install ") + widget.Info.Name);
                get.IsEnabled = !busy && !checking;
                get.Margin = new Thickness(8, 0, 0, 0);
                DockPanel.SetDock(get, Dock.Right);
                line.Children.Add(get);
            }

            var words = new StackPanel();
            TextBlock name = Look.Text(widget.Info.Name, 14, Look.Ink);
            name.FontWeight = FontWeights.SemiBold;
            words.Children.Add(name);
            words.Children.Add(Look.Text(widget.Step ?? Status(widget), 12, Look.Faded));
            line.Children.Add(words);

            row.Children.Add(new Border { Height = 1, Background = Look.Line });
            row.Children.Add(line);
            if (widget.Failure != null)
            {
                TextBlock failure = Look.Text(widget.Failure, 12, Look.Red);
                failure.Margin = new Thickness(22, 0, 0, 9);
                row.Children.Add(failure);
            }
            if (showing) row.Children.Add(Details(widget));
            return row;
        }

        static string Status(Widget widget)
        {
            if (!widget.Installed && !widget.Info.IsManager) return "Not installed. " + widget.Info.About;
            string text = widget.Running ? "Running" : "Stopped";
            switch (widget.Version)
            {
                case Version.Current: return text + ", up to date";
                case Version.Behind: return text + ", update from " + Day(widget.New[0].Date);
                case Version.Unknown: return text + ", version not recorded";
                case Version.Different: return text + ", differs from GitHub";
                case Version.NotPublished: return text + ", not on GitHub yet";
                default: return text;
            }
        }

        FrameworkElement Details(Widget widget)
        {
            var details = new StackPanel { Margin = new Thickness(22, 0, 0, 12) };
            Action<string> say = text =>
            {
                TextBlock line = Look.Text(text, 12, Look.Ink);
                line.Margin = new Thickness(0, 0, 0, 4);
                details.Children.Add(line);
            };

            if (widget.New.Count > 0)
            {
                say(widget.Version == Version.Unknown ? "Recent changes:" : "What the update brings:");
                foreach (Change change in widget.New.Take(5))
                    say("- " + change.Title + " (" + Day(change.Date) + ")");
            }
            if (widget.Version == Version.Unknown)
                say("It was installed before versions were recorded. Updating gets the newest one and records it.");
            if (widget.Version == Version.Different)
                say("This copy matches none of the versions on GitHub. It may be newer, so it is left alone unless you replace it.");

            if (widget.Installed)
            {
                details.Children.Add(Setting("Start with Windows", widget.StartsWithWindows, on => Do(widget, on ? "StartupOn" : "StartupOff")));
                if (widget.Info.IsManager)
                    details.Children.Add(Setting("Keep above other windows", settings.OnTop, on =>
                    {
                        settings.OnTop = on;
                        settings.Save();
                        ApplyLayer();
                    }));
                else say("For style and size, right-click the gauge itself.");
            }

            var buttons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            if (removing == widget.Info.Id)
            {
                say("Remove " + widget.Info.Name + "? Its place, size and style are kept for a later install.");
                buttons.Children.Add(Look.Button("Remove", true, delegate { removing = null; Do(widget, "Remove"); }));
                buttons.Children.Add(Look.Button("Keep it", false, delegate { removing = null; Draw(); }));
            }
            else
            {
                if (widget.Version == Version.Different && widget.Latest != null)
                    buttons.Children.Add(Look.Button("Replace with GitHub's", false, delegate { Do(widget, "Update"); }));
                if (widget.Version != Version.NotPublished)
                    buttons.Children.Add(Look.Button("On GitHub", false, delegate { Browse(GitHub.Page + "/tree/main/" + widget.Info.Source.Split('/')[0]); }));
                if (widget.Info.IsManager) buttons.Children.Add(Look.Button("Close manager", false, Close));
                else if (widget.Installed) buttons.Children.Add(Look.Button("Remove...", false, delegate { removing = widget.Info.Id; Draw(); }));
            }
            foreach (Button button in buttons.Children)
            {
                button.IsEnabled = !busy;
                button.Margin = new Thickness(0, 0, 6, 4);
            }
            details.Children.Add(buttons);
            return details;
        }

        FrameworkElement Setting(string text, bool on, Action<bool> action)
        {
            var line = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            ToggleButton lever = Look.Switch(text, on, action);
            lever.IsEnabled = !busy;
            DockPanel.SetDock(lever, Dock.Right);
            line.Children.Add(lever);
            line.Children.Add(Look.Text(text, 12.5, Look.Ink));
            return line;
        }

        static void Browse(string address)
        {
            try { Process.Start(new ProcessStartInfo(address) { UseShellExecute = true }).Dispose(); }
            catch (System.ComponentModel.Win32Exception) { }     // no browser
            catch (NullReferenceException) { }                   // an open browser took the page: there is no new process
        }

        // ---- actions

        void Do(Widget widget, string action) { Do(new List<Widget> { widget }, action); }

        // One thing at a time. The manager comes last in the list, because updating it ends this program.
        async void Do(List<Widget> chosen, string action)
        {
            if (busy) return;
            busy = true;
            foreach (Widget widget in chosen)
            {
                widget.Failure = null;
                try
                {
                    if (action == "Update") await Update(widget);
                    else
                    {
                        widget.Step = action == "Start" ? "Starting..." : action == "Stop" ? "Stopping..." : action == "Remove" ? "Removing..." : null;
                        Draw();
                        await Task.Run(delegate
                        {
                            if (action == "Start") widget.Start();
                            else if (action == "Stop") widget.Stop();
                            else if (action == "Remove") widget.Remove();
                            else widget.SetStartup(action == "StartupOn");
                        });
                        if (action == "Remove") { widget.Version = Version.Unchecked; widget.New = new List<Change>(); }
                    }
                }
                catch (Problem e) { widget.Failure = e.Message; }
                catch (IOException e) { widget.Failure = e.Message; }
                catch (UnauthorizedAccessException e) { widget.Failure = e.Message; }
                catch (System.Security.SecurityException e) { widget.Failure = e.Message; }
                catch (System.ComponentModel.Win32Exception e) { widget.Failure = e.Message; }
                widget.Step = null;
                widget.Look();
                Draw();
            }
            busy = false;
            Draw();
        }

        async Task Update(Widget widget)
        {
            Action<string> step = text => { widget.Step = text; Draw(); };
            step("Downloading...");
            byte[] source = await Task.Run(() => GitHub.File(widget.Info.Source, widget.Latest));
            step("Building...");
            await Task.Run(() => widget.Build(source));

            if (widget.Info.IsManager)
            {
                widget.Swap();
                try { Process.Start(new ProcessStartInfo(widget.Info.Program, "--replace") { UseShellExecute = false }).Dispose(); }
                catch (System.ComponentModel.Win32Exception e)
                {
                    widget.SwapBack();
                    throw new Problem("Windows did not start the new version, so this one stays: " + e.Message);
                }
                Application.Current.Shutdown();
                return;
            }

            bool isNew = !widget.Installed;
            widget.Look();
            bool wasRunning = widget.Running;
            step(isNew ? "Starting..." : "Replacing...");
            string failure = null;
            await Task.Run(delegate
            {
                widget.Stop();
                try
                {
                    widget.Swap();
                    if (!isNew && !wasRunning) return;       // a stopped widget stays stopped
                    widget.Start();
                    Thread.Sleep(3000);
                    widget.Look();
                    if (!widget.Running) throw new Problem("the new version closed again.");
                }
                catch (Exception e)
                {
                    if (!(e is Problem || e is IOException || e is UnauthorizedAccessException)) throw;
                    failure = e.Message;
                    if (File.Exists(widget.Info.OldProgram)) widget.SwapBack();
                    if (wasRunning) widget.Start();
                }
            });
            if (failure != null) throw new Problem(isNew ? "Not started: " + failure : "Not updated, the old version is back: " + failure);
            widget.Version = Version.Current;
            widget.New = new List<Change>();
        }

        // ---- checking

        void LoadCatalogue()
        {
            try { Adopt(Catalogue.Parse(File.ReadAllText(Places.Catalogue))); }
            catch (Problem e) { checkFailure = e.Message; }
            catch (IOException) { }                          // the first check brings it
            catch (UnauthorizedAccessException) { }
        }

        void Adopt(List<WidgetInfo> list)
        {
            widgets = list.ConvertAll(info =>
            {
                Widget widget = widgets.Find(w => w.Info.Id == info.Id) ?? new Widget();
                widget.Info = info;
                widget.Look();
                return widget;
            });
        }

        async void CheckForUpdates()
        {
            if (busy || checking) return;
            checking = true;
            foreach (Widget widget in widgets) widget.Failure = null;
            Draw();
            string failure = null;
            try
            {
                string json = null;
                try { json = await Task.Run(() => GitHub.LatestCatalogue()); }
                catch (Problem) { if (widgets.Count == 0) throw; }       // the saved list will do
                if (json != null)
                {
                    List<WidgetInfo> list = Catalogue.Parse(json);
                    Directory.CreateDirectory(Places.Folder);
                    File.WriteAllText(Places.Catalogue, json);
                    Adopt(list);
                }
                foreach (Widget widget in widgets.ToArray()) await Task.Run(() => widget.Check());
                lastCheck = DateTime.Now;
            }
            catch (Problem e) { failure = e.Message; }
            catch (IOException e) { failure = e.Message; }
            catch (UnauthorizedAccessException e) { failure = e.Message; }
            checkFailure = failure;
            nextCheck = DateTime.Now + (failure == null ? CheckEvery : RetryAfter);
            checking = false;
            Draw();
        }

        // Widgets can also be started, closed or set to start with Windows from their own menus.
        void Tick()
        {
            if (busy) return;
            bool changed = false;
            foreach (Widget widget in widgets)
            {
                bool installed = widget.Installed, running = widget.Running, starts = widget.StartsWithWindows;
                widget.Look();
                changed |= installed != widget.Installed || running != widget.Running || starts != widget.StartsWithWindows;
            }
            // Not while a button is held down: redrawing would lose the click.
            if (changed && Mouse.LeftButton == MouseButtonState.Released) Draw();
            if (DateTime.Now >= nextCheck) CheckForUpdates();
        }

        // ---- position and layer

        // Moved by hand: Windows' own window dragging does not follow the mouse in a window that never becomes active.
        void WireMoving(Border plate)
        {
            Point grabbed = new Point();
            double left = 0, top = 0;
            plate.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
            {
                grabbed = Screen(e);
                left = Left;
                top = Top;
                plate.CaptureMouse();
            };
            plate.MouseMove += delegate(object sender, MouseEventArgs e)
            {
                if (!plate.IsMouseCaptured) return;
                Vector moved = PresentationSource.FromVisual(this).CompositionTarget.TransformFromDevice.Transform(Screen(e) - grabbed);
                Left = left + moved.X;
                Top = top + moved.Y;
            };
            plate.MouseLeftButtonUp += delegate { plate.ReleaseMouseCapture(); };
            plate.LostMouseCapture += delegate(object sender, MouseEventArgs e)
            {
                if (e.OriginalSource != plate || (Left == left && Top == top)) return;
                settings.Left = Left;
                settings.Top = Top;
                settings.Save();
                KeepOnScreen();
            };
            plate.PreviewMouseWheel += delegate(object sender, MouseWheelEventArgs e)
            {
                // Asked from Windows directly, because the panel never has the keyboard focus.
                if (Native.GetAsyncKeyState(Native.VK_CONTROL) >= 0) return;
                e.Handled = true;
                settings.Scale = Math.Max(Settings.MinScale, Math.Min(Settings.MaxScale, settings.Scale * (e.Delta > 0 ? 1.05 : 1 / 1.05)));
                zoom.ScaleX = zoom.ScaleY = settings.Scale;
                scroller.MaxHeight = Math.Max(200, SystemParameters.WorkArea.Height / settings.Scale - 130);
                settings.Save();
            };
        }

        Point Screen(MouseEventArgs e) { return PointToScreen(e.GetPosition(this)); }

        // The first corner of the main screen that no widget covers.
        void FirstPlace()
        {
            Rect area = SystemParameters.WorkArea;
            var taken = new List<Rect>();
            Matrix toUnits = PresentationSource.FromVisual(this).CompositionTarget.TransformFromDevice;
            Native.EnumWindows(delegate(IntPtr window, IntPtr unused)
            {
                Native.RECT r;
                var cls = new StringBuilder(128);
                Native.GetClassName(window, cls, cls.Capacity);
                if (Native.IsWindowVisible(window) && widgets.Exists(w => !w.Info.IsManager && cls.ToString().StartsWith("HwndWrapper[" + w.Info.Id, StringComparison.Ordinal)) &&
                    Native.GetWindowRect(window, out r))
                    taken.Add(new Rect(toUnits.Transform(new Point(r.left, r.top)), toUnits.Transform(new Point(r.right, r.bottom))));
                return true;
            }, IntPtr.Zero);

            double right = area.Right - ActualWidth - 8, bottom = area.Bottom - ActualHeight - 8, top = area.Top + 8, middle = area.Left + (area.Width - ActualWidth) / 2;
            var spots = new[] { new Point(right, top), new Point(right, bottom), new Point(middle, top), new Point(middle, bottom), new Point(area.Left + 8, bottom) };
            Point spot = spots.FirstOrDefault(p => !taken.Exists(t => t.IntersectsWith(new Rect(p, new Size(ActualWidth, ActualHeight)))));
            if (spot == new Point()) spot = spots[2];
            settings.Left = spot.X;
            settings.Top = spot.Y;
            settings.Save();
        }

        // Opening the details makes the panel taller. It moves up if it must, and back when it shrinks.
        void KeepOnScreen()
        {
            Rect area = SystemParameters.WorkArea;
            var everything = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            if (!area.Contains(new Point(settings.Left + ActualWidth / 2, settings.Top + 20))) area = everything;
            Left = Math.Max(area.Left, Math.Min(settings.Left, area.Right - ActualWidth));
            Top = Math.Max(area.Top, Math.Min(settings.Top, area.Bottom - ActualHeight));
        }

        void OnSourceReady(object sender, EventArgs e)
        {
            handle = new WindowInteropHelper(this).Handle;
            // Out of Alt+Tab, and never the active window: a click here does not disturb the program in use,
            // nor the widgets that watch for another program after "Show desktop".
            Native.SetWindowLong(handle, Native.GWL_EXSTYLE, Native.GetWindowLong(handle, Native.GWL_EXSTYLE) | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
            HwndSource.FromHwnd(handle).AddHook(OnMessage);
            hookProc = OnForegroundChanged;
            hook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, hookProc, 0, 0, 0);
            ApplyLayer();
        }

        // Started again while already running: come to the front for a moment.
        public void Call()
        {
            KeepOnScreen();
            called = true;
            ApplyLayer();
            lowerTimer.Stop();
            lowerTimer.Start();
        }

        bool Raised { get { return settings.OnTop || desktopShown || called; } }

        void ApplyLayer()
        {
            const uint flags = Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE;
            if (Raised) Native.SetWindowPos(handle, Native.HWND_TOPMOST, 0, 0, 0, 0, flags);
            else
            {
                Native.SetWindowPos(handle, Native.HWND_NOTOPMOST, 0, 0, 0, 0, flags);
                Native.SetWindowPos(handle, Native.HWND_BOTTOM, 0, 0, 0, 0, flags);
            }
        }

        // "Show desktop" (Win+D) lifts the desktop over ordinary windows. Rise above it until another app is used.
        void OnForegroundChanged(IntPtr hookHandle, uint evt, IntPtr window, int obj, int child, uint thread, uint time)
        {
            if (window == handle || window == IntPtr.Zero) return;
            var name = new StringBuilder(128);
            Native.GetClassName(window, name, name.Capacity);
            string cls = name.ToString();
            if (widgets.Exists(w => cls.StartsWith("HwndWrapper[" + w.Info.Id, StringComparison.Ordinal))) return;
            bool shown = cls == "WorkerW" || cls == "Progman";
            if (shown == desktopShown) return;
            desktopShown = shown;
            ApplyLayer();
        }

        // Keeps the panel at desktop level, and inactive, when it is clicked.
        IntPtr OnMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == Native.WM_MOUSEACTIVATE)
            {
                handled = true;
                return new IntPtr(Native.MA_NOACTIVATE);
            }
            if (msg == Native.WM_WINDOWPOSCHANGING && !Raised)
            {
                var pos = (Native.WINDOWPOS)Marshal.PtrToStructure(l, typeof(Native.WINDOWPOS));
                if ((pos.flags & Native.SWP_NOZORDER) == 0 && pos.hwndInsertAfter != Native.HWND_NOTOPMOST)
                {
                    pos.hwndInsertAfter = Native.HWND_BOTTOM;
                    Marshal.StructureToPtr(pos, l, false);
                }
            }
            return IntPtr.Zero;
        }
    }

    static class Native
    {
        public const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000, VK_CONTROL = 0x11;
        public const int WM_WINDOWPOSCHANGING = 0x46, WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3;
        public const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOZORDER = 4, SWP_NOACTIVATE = 0x10, EVENT_SYSTEM_FOREGROUND = 3;
        public static readonly IntPtr HWND_BOTTOM = new IntPtr(1), HWND_TOPMOST = new IntPtr(-1), HWND_NOTOPMOST = new IntPtr(-2);

        [StructLayout(LayoutKind.Sequential)]
        public struct WINDOWPOS { public IntPtr hwnd, hwndInsertAfter; public int x, y, cx, cy; public uint flags; }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int left, top, right, bottom; }

        public delegate void WinEventProc(IntPtr hook, uint evt, IntPtr window, int obj, int child, uint thread, uint time);
        public delegate bool EnumProc(IntPtr window, IntPtr parameter);

        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr hwnd, int index, int value);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc proc, IntPtr parameter);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
        [DllImport("user32.dll")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint process, uint thread, uint flags);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr hook);
    }

    public static class Program
    {
        // WidgetManager.exe              normal use; if it already runs, that one comes to the front
        // WidgetManager.exe --replace    used after an update: waits for the old version to end
        [STAThread]
        public static void Main(string[] args)
        {
            // Programs built this way start with protocols that GitHub no longer accepts. This adds TLS 1.2.
            // https://learn.microsoft.com/dotnet/framework/network-programming/tls
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;

            using (var call = new EventWaitHandle(false, EventResetMode.AutoReset, "WidgetManager.Call"))
            using (var single = new Mutex(false, "WidgetManager.SingleInstance"))
            {
                bool mine;
                try { mine = single.WaitOne(args.Contains("--replace") ? 15000 : 0); }
                catch (AbandonedMutexException) { mine = true; }      // the other one was ended by force
                if (!mine)
                {
                    call.Set();
                    return;
                }
                var app = new Application();
                var window = new ManagerWindow();
                RegisteredWaitHandle wait = ThreadPool.RegisterWaitForSingleObject(call,
                    delegate { app.Dispatcher.BeginInvoke(new Action(window.Call)); }, null, Timeout.Infinite, false);
                app.Run(window);
                wait.Unregister(null);
                single.ReleaseMutex();
            }
        }
    }
}
