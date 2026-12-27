// Widget manager for Windows 11, in a window of its own: starts, stops, installs, updates and removes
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
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
        public string Panel, PanelArgument;                  // a window of the widget's own that the manager can open, or null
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
        static readonly Regex GoodPanel = new Regex(@"\A[A-Za-z ]{1,24}\z"), GoodArgument = new Regex(@"\A--[a-z]{1,24}\z");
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
                    if (each.ContainsKey("panel"))
                    {
                        var panel = (IDictionary<string, object>)each["panel"];
                        info.Panel = (string)panel["name"];
                        info.PanelArgument = (string)panel["argument"];
                        if (!GoodPanel.IsMatch(info.Panel) || !GoodArgument.IsMatch(info.PanelArgument))
                            throw new Problem("The list of widgets has an entry that is not allowed.");
                    }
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

        public void Start() { Start(""); }

        // A widget that already runs passes the argument on to the one that runs.
        public void Start(string argument)
        {
            try { Process.Start(new ProcessStartInfo(Info.Program, argument) { UseShellExecute = false, WorkingDirectory = Info.Folder }).Dispose(); }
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
        public double Left = double.NaN, Top = double.NaN, Width = 500, Height = 500;
        public bool OnTop, Maximized;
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
                    else if (key == "width" && number) s.Width = n;
                    else if (key == "height" && number) s.Height = n;
                    else if (key == "maximized") s.Maximized = value == "1";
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
                    "width=" + Width.ToString(CultureInfo.InvariantCulture),
                    "height=" + Height.ToString(CultureInfo.InvariantCulture),
                    "maximized=" + (Maximized ? "1" : "0"),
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
        public static readonly Brush Ink = Flat(0x1B, 0x1B, 0x1B), Faded = Flat(0x5D, 0x5D, 0x5D), Red = Flat(0xB3, 0x26, 0x1E),
            Green = Flat(0x2F, 0x9E, 0x4F), Amber = Flat(0xE0, 0x8A, 0x00), Unlit = Flat(0x8A, 0x8A, 0x8A), Line = Flat(0xE0, 0xE0, 0xE0),
            Edge = Flat(0xBD, 0xBD, 0xBD), Ground = Flat(0xF3, 0xF3, 0xF3), Accent = Flat(0x00, 0x5F, 0xB8);
        static readonly FontFamily Body = new FontFamily("Segoe UI Variable Text, Segoe UI, Arial");

        static Brush Flat(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        const string Xmlns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";

        static readonly ControlTemplate Key = (ControlTemplate)XamlReader.Parse(
            "<ControlTemplate " + Xmlns + " TargetType='Button'>" +
            "<Border x:Name='face' CornerRadius='4' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' Padding='{TemplateBinding Padding}'>" +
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
            "<Border x:Name='slot' CornerRadius='11' Background='#FF8A8A8A' BorderBrush='#FF8A8A8A' BorderThickness='1'/>" +
            "<Border x:Name='knob' Width='16' Height='16' CornerRadius='8' HorizontalAlignment='Left' Margin='3,0,3,0' Background='White'/></Grid>" +
            "<ControlTemplate.Triggers>" +
            "<Trigger Property='IsChecked' Value='True'><Setter TargetName='slot' Property='Background' Value='#FF005FB8'/><Setter TargetName='slot' Property='BorderBrush' Value='#FF005FB8'/><Setter TargetName='knob' Property='HorizontalAlignment' Value='Right'/></Trigger>" +
            "<Trigger Property='IsMouseOver' Value='True'><Setter TargetName='slot' Property='Opacity' Value='0.8'/></Trigger>" +
            "<Trigger Property='IsEnabled' Value='False'><Setter TargetName='slot' Property='Opacity' Value='0.4'/></Trigger>" +
            "</ControlTemplate.Triggers></ControlTemplate>");

        public static TextBlock Text(string text, double size, Brush colour)
        {
            return new TextBlock { Text = text, FontSize = size, Foreground = colour, FontFamily = Body, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        }

        public static Button Button(string text, bool strong, Action action)
        {
            var label = Text(text, 12, strong ? Brushes.White : Ink);
            label.FontWeight = FontWeights.SemiBold;
            var button = new Button
            {
                Template = Key, Content = label, Padding = new Thickness(10, 3, 10, 4), Margin = new Thickness(0, 0, 6, 0),
                Background = strong ? Accent : Brushes.White, BorderBrush = strong ? Accent : Edge, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(button, text);
            button.Click += delegate { action(); };
            return button;
        }

        public static ToggleButton Switch(string name, bool on, Action<bool> action)
        {
            var lever = new ToggleButton { Template = Lever, IsChecked = on, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(lever, name);
            lever.Click += delegate { action(lever.IsChecked == true); };
            return lever;
        }

        // The picture in the title bar and on the taskbar: the same as WidgetManager.ico. Drawn here, because an update brings only this file.
        public static ImageSource Icon()
        {
            var picture = new DrawingVisual();
            using (DrawingContext dc = picture.RenderOpen())
            {
                dc.DrawRoundedRectangle(Flat(0x5A, 0x53, 0x46), null, new Rect(3, 5, 58, 54), 9, 9);
                dc.DrawRoundedRectangle(Flat(0xC9, 0xC3, 0xB5), null, new Rect(5, 7, 54, 50), 7, 7);
                dc.DrawRoundedRectangle(Flat(0xF5, 0xEF, 0xDF), null, new Rect(8, 10, 48, 44), 5, 5);
                for (int i = 0; i < 2; i++)
                {
                    double y = 14 + 20 * i;
                    dc.DrawRoundedRectangle(i == 0 ? Green : Unlit, new Pen(Faded, 1.5), new Rect(13, y, 38, 16), 8, 8);
                    dc.DrawEllipse(Brushes.White, new Pen(Faded, 1.2), new Point(i == 0 ? 42 : 22, y + 8), 6, 6);
                }
            }
            var image = new RenderTargetBitmap(256, 256, 384, 384, PixelFormats.Pbgra32);      // 64 units at four times their size
            image.Render(picture);
            image.Freeze();
            return image;
        }
    }

    // -------------------------------------------------------------- window

    public class ManagerWindow : Window
    {
        static readonly TimeSpan CheckEvery = TimeSpan.FromHours(6), RetryAfter = TimeSpan.FromMinutes(10);

        readonly Settings settings = Settings.Load();
        readonly StackPanel rows = new StackPanel();
        readonly ScrollViewer scroller = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        readonly DockPanel footer = new DockPanel { Margin = new Thickness(16, 10, 16, 12) };
        readonly DispatcherTimer lookTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };

        List<Widget> widgets = new List<Widget>();
        string open;                          // the id of the widget whose details are shown
        string removing;                      // the id of the widget that asks "Remove?"
        bool busy, checking;
        DateTime lastCheck = DateTime.MinValue, nextCheck = DateTime.MinValue;
        string checkFailure;

        public ManagerWindow()
        {
            Title = "Widget manager";
            Icon = Look.Icon();
            Background = Look.Ground;
            UseLayoutRounding = true;
            Topmost = settings.OnTop;
            MinWidth = 440;
            MinHeight = 240;
            Content = BuildContent();

            LoadCatalogue();
            Draw();

            Place();
            Closing += delegate { SavePlace(); };
            Loaded += delegate
            {
                lookTimer.Tick += delegate { Tick(); };
                lookTimer.Start();
                CheckForUpdates();
            };
        }

        // ---- the contents

        FrameworkElement BuildContent()
        {
            var bar = new Border { Child = footer, BorderBrush = Look.Line, BorderThickness = new Thickness(0, 1, 0, 0) };
            var content = new DockPanel();
            DockPanel.SetDock(bar, Dock.Bottom);
            rows.Margin = new Thickness(16, 16, 16, 8);
            scroller.Content = rows;
            content.Children.Add(bar);
            content.Children.Add(scroller);
            return content;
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
            if (widget.Installed && widget.Info.Panel != null)
            {
                Button panel = Look.Button(widget.Info.Panel, false, delegate { Do(widget, "Panel"); });
                AutomationProperties.SetName(panel, widget.Info.Panel + " of " + widget.Info.Name);
                panel.IsEnabled = !busy;
                panel.Margin = new Thickness(8, 0, 0, 0);
                DockPanel.SetDock(panel, Dock.Right);
                line.Children.Add(panel);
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

            row.Children.Add(line);
            if (widget.Failure != null)
            {
                TextBlock failure = Look.Text(widget.Failure, 12, Look.Red);
                failure.Margin = new Thickness(22, 0, 0, 9);
                row.Children.Add(failure);
            }
            if (showing) row.Children.Add(Details(widget));
            return new Border
            {
                Child = row, Padding = new Thickness(14, 2, 14, 2), Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(6),
                Background = Brushes.White, BorderBrush = Look.Line, BorderThickness = new Thickness(1)
            };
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
                        settings.OnTop = Topmost = on;
                        settings.Save();
                    }));
                else say("For style and size, right-click the widget itself.");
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
                if (widget.Installed && !widget.Info.IsManager) buttons.Children.Add(Look.Button("Remove...", false, delegate { removing = widget.Info.Id; Draw(); }));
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
                            else if (action == "Panel") widget.Start(widget.Info.PanelArgument);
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

        // ---- position

        // Where it was last time, or in the middle of the screen if it was never placed or that screen is gone.
        void Place()
        {
            var screens = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            Width = Math.Max(MinWidth, Math.Min(settings.Width, screens.Width));
            Height = Math.Max(MinHeight, Math.Min(settings.Height, screens.Height));
            // Enough of the title bar must be in reach to drag the window by.
            if (screens.Contains(new Point(settings.Left + 100, settings.Top + 10)))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = settings.Left;
                Top = settings.Top;
            }
            else WindowStartupLocation = WindowStartupLocation.CenterScreen;
            if (settings.Maximized) WindowState = WindowState.Maximized;
        }

        void SavePlace()
        {
            Rect place = RestoreBounds;          // also right while minimized or maximized
            if (place.IsEmpty) return;
            settings.Left = place.Left;
            settings.Top = place.Top;
            settings.Width = place.Width;
            settings.Height = place.Height;
            settings.Maximized = WindowState == WindowState.Maximized;
            settings.Save();
        }

        // Started again while already running: show this one.
        public void Call()
        {
            if (WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(this);      // to maximized, if it was that
            Activate();
        }
    }

    static class Native
    {
        [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(int process);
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
                    // Windows lets only the program just started come to the front, so it passes that on.
                    Native.AllowSetForegroundWindow(-1);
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
