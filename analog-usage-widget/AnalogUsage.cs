// Analogue Claude usage gauges for the Windows 11 desktop.
// One file, C# 5, WPF. install.cmd builds it with the compiler that ships with Windows.
//
// Where the numbers come from: the widget runs your own Claude Code with
//     claude -p "/usage" --output-format stream-json --verbose
// and reads the "usage_report" it prints. Claude Code handles the sign-in, so the
// widget never sees a token or password. /usage is answered without calling a model.
// Format: https://code.claude.com/docs/en/agent-sdk/typescript

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Microsoft.Win32;

namespace AnalogUsage
{
    // ---------------------------------------------------------------- data

    public class Meter
    {
        public double Percent;
        public DateTime? ResetsAt;   // local time

        public bool Expired(DateTime now) { return ResetsAt.HasValue && ResetsAt.Value <= now; }
    }

    public class UsageResult
    {
        public Meter Session;
        public Meter Weekly;
        public string Problem;       // null when both meters could be looked up
    }

    public static class UsageParser
    {
        // Reads the line-by-line JSON that Claude Code prints.
        public static UsageResult Parse(string output)
        {
            var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            IDictionary<string, object> report = null;

            foreach (string line in (output ?? "").Split('\n'))
            {
                string text = line.Trim();
                if (!text.StartsWith("{") || text.IndexOf("\"usage_report\"", StringComparison.Ordinal) < 0) continue;
                try
                {
                    var message = json.DeserializeObject(text) as IDictionary<string, object>;
                    report = Child(message, "usage_report") ?? report;
                }
                catch (ArgumentException) { }          // a cut-off line
                catch (InvalidOperationException) { }
            }

            if (report == null)
                return new UsageResult { Problem = "No plan usage. Run \"claude update\", then \"claude\" and sign in with your plan." };

            var limits = Child(report, "rate_limits");
            object rows;
            if (limits == null || !limits.TryGetValue("limits", out rows) || !(rows is IEnumerable))
                return new UsageResult { Problem = "Claude could not fetch your usage just now. Trying again shortly." };

            var result = new UsageResult();
            foreach (object item in (IEnumerable)rows)
            {
                var row = item as IDictionary<string, object>;
                if (row == null) continue;
                object kind;
                row.TryGetValue("kind", out kind);
                if ("session".Equals(kind)) result.Session = ReadMeter(row);
                else if ("weekly_all".Equals(kind)) result.Weekly = ReadMeter(row);
            }
            if (result.Session == null && result.Weekly == null)
                result.Problem = "Your plan reported no session or weekly limit.";
            return result;
        }

        static IDictionary<string, object> Child(IDictionary<string, object> parent, string key)
        {
            object value;
            return parent != null && parent.TryGetValue(key, out value) ? value as IDictionary<string, object> : null;
        }

        static Meter ReadMeter(IDictionary<string, object> row)
        {
            object percent, resets;
            if (!row.TryGetValue("percent", out percent) || percent == null || percent is string) return null;
            var meter = new Meter
            {
                Percent = Math.Max(0, Math.Min(100, Convert.ToDouble(percent, CultureInfo.InvariantCulture)))
            };
            DateTimeOffset when;
            if (row.TryGetValue("resets_at", out resets) && resets is string &&
                DateTimeOffset.TryParse((string)resets, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out when))
                meter.ResetsAt = when.LocalDateTime;
            return meter;
        }
    }

    public static class ClaudeCode
    {
        const int TimeoutMs = 60000;
        const string Arguments =
            "-p \"/usage\" --output-format stream-json --verbose --no-session-persistence --strict-mcp-config --setting-sources \"\"";

        public static string Find(string configured)
        {
            if (!string.IsNullOrEmpty(configured) && File.Exists(configured)) return configured;

            var folders = new List<string>();
            folders.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".local\bin"));
            folders.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WinGet\Links"));
            folders.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"));
            folders.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'));

            foreach (string folder in folders)
                foreach (string name in new[] { "claude.exe", "claude.cmd" })
                {
                    try
                    {
                        string path = Path.Combine(folder.Trim().Trim('"'), name);
                        if (Path.IsPathRooted(path) && File.Exists(path)) return path;
                    }
                    catch (ArgumentException) { }      // a malformed PATH entry
                }
            return null;
        }

        // Both streams are drained at once, so a full pipe can never stall Claude Code.
        static Task<string> ReadAll(StreamReader reader)
        {
            return Task.Factory.StartNew(delegate { return reader.ReadToEnd(); }, TaskCreationOptions.LongRunning);
        }

        // Blocking; call it from a background thread.
        public static UsageResult ReadUsage(string configured, string workFolder)
        {
            string exe = Find(configured);
            if (exe == null)
                return new UsageResult { Problem = "Claude Code is not installed. See README.txt, step 1." };

            bool script = exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);
            var start = new ProcessStartInfo
            {
                FileName = script ? Path.Combine(Environment.SystemDirectory, "cmd.exe") : exe,
                Arguments = script ? "/d /s /c \"\"" + exe + "\" " + Arguments + "\"" : Arguments,
                WorkingDirectory = workFolder,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            // An API key would take the place of the plan sign-in and hide the plan limits.
            start.EnvironmentVariables.Remove("ANTHROPIC_API_KEY");
            start.EnvironmentVariables.Remove("ANTHROPIC_AUTH_TOKEN");

            try
            {
                using (var process = Process.Start(start))
                {
                    process.StandardInput.Close();
                    Task<string> output = ReadAll(process.StandardOutput);
                    Task<string> errors = ReadAll(process.StandardError);
                    if (!process.WaitForExit(TimeoutMs))
                    {
                        try { process.Kill(); } catch (InvalidOperationException) { }
                        return new UsageResult { Problem = "Claude Code took too long to answer. Trying again shortly." };
                    }
                    if (!Task.WaitAll(new Task[] { output, errors }, 5000))
                        return new UsageResult { Problem = "Claude Code did not finish its answer. Trying again shortly." };
                    return UsageParser.Parse(output.Result);
                }
            }
            catch (Exception error)
            {
                return new UsageResult { Problem = "Claude Code could not start: " + error.Message };
            }
        }
    }

    // ------------------------------------------------------------ settings

    public class Settings
    {
        public const double MinScale = 0.5, MaxScale = 2.5;
        public double Left = double.NaN, Top = double.NaN, Scale = 1.0;
        public bool OnTop;
        public string ClaudePath = "", Style = "ivory";

        public static readonly string Folder =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AnalogUsage");
        static readonly string FilePath = Path.Combine(Folder, "settings.ini");

        public static double ClampScale(double scale) { return Math.Max(MinScale, Math.Min(MaxScale, scale)); }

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
                    else if (key == "scale" && number) s.Scale = ClampScale(n);
                    else if (key == "ontop") s.OnTop = value == "1";
                    else if (key == "style") s.Style = value;
                    else if (key == "claude") s.ClaudePath = value;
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
                Directory.CreateDirectory(Folder);
                File.WriteAllLines(FilePath, new[]
                {
                    "left=" + Left.ToString(CultureInfo.InvariantCulture),
                    "top=" + Top.ToString(CultureInfo.InvariantCulture),
                    "scale=" + Scale.ToString(CultureInfo.InvariantCulture),
                    "ontop=" + (OnTop ? "1" : "0"),
                    "style=" + Style,
                    "claude=" + ClaudePath
                });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    // -------------------------------------------------------------- gauges

    // What one dial should show. Percent == null parks the needle just below zero,
    // like an unpowered instrument.
    public class Reading
    {
        public double? Percent;
        public string Note = "";
    }

    // A style of widget. To add one, implement this and list it in WidgetWindow, or add a DrawnGauge.
    public interface IInstrument
    {
        void Show(Reading session, Reading weekly);
    }

    // Parts that every style shares.
    public abstract class Gauge : Canvas
    {
        protected void Place(UIElement element, double left, double top)
        {
            SetLeft(element, left);
            SetTop(element, top);
            Children.Add(element);
        }

        protected static UIElement Needle(string shape, RotateTransform turn, double cx, double cy, Brush brush, double dx, double dy)
        {
            // The shape is drawn pointing straight up from (cx, cy).
            turn.CenterX = cx;
            turn.CenterY = cy;
            var group = new TransformGroup();
            group.Children.Add(turn);
            group.Children.Add(new TranslateTransform(dx, dy));
            return new System.Windows.Shapes.Path { Data = Geometry.Parse(shape), Fill = brush, RenderTransform = group, IsHitTestVisible = false };
        }

        protected static void Swing(double angle, params RotateTransform[] turns)
        {
            var swing = new DoubleAnimation(angle, TimeSpan.FromSeconds(1.6))
            {
                EasingFunction = new ElasticEase { EasingMode = EasingMode.EaseOut, Oscillations = 2, Springiness = 7 }
            };
            foreach (var turn in turns) turn.BeginAnimation(RotateTransform.AngleProperty, swing);
        }

        protected static string Digits(double? percent, char pad)
        {
            return percent.HasValue
                ? Math.Round(percent.Value, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture).PadLeft(3, pad)
                : "---";
        }
    }

    // ---- style 1: two gauges with an ivory dial, nickel rim and red zone

    public class IvoryPair : StackPanel, IInstrument
    {
        readonly IvoryGauge session = new IvoryGauge("SESSION"), weekly = new IvoryGauge("WEEKLY");

        public IvoryPair()
        {
            Orientation = Orientation.Horizontal;
            Children.Add(session);
            Children.Add(weekly);
        }

        public void Show(Reading sessionNow, Reading weeklyNow)
        {
            session.Show(sessionNow);
            weekly.Show(weeklyNow);
        }
    }

    // The fixed parts of the instrument: bezel, dial, scale and lettering.
    public class GaugeFace : FrameworkElement
    {
        public const double Size = 240, C = Size / 2;
        public static readonly FontFamily Lettering = new FontFamily("Bahnschrift, DIN Alternate, Segoe UI, Arial");
        static readonly Color Ink = Color.FromRgb(0x24, 0x20, 0x1B);
        static readonly Color Red = Color.FromRgb(0xB3, 0x26, 0x1E);
        readonly string label;

        public GaugeFace(string label) { this.label = label; Width = Height = Size; }

        // 0 % sits at lower left, 100 % at lower right, 270 degrees apart.
        public static double Angle(double percent) { return -135 + percent * 2.7; }

        static Point At(double percent, double radius)
        {
            double a = Angle(percent) * Math.PI / 180;
            return new Point(C + radius * Math.Sin(a), C - radius * Math.Cos(a));
        }

        static Brush Linear(double angle, params object[] stops)
        {
            var b = new LinearGradientBrush { StartPoint = new Point(0, 0) };
            double r = angle * Math.PI / 180;
            b.EndPoint = new Point(Math.Cos(r), Math.Sin(r));
            for (int i = 0; i < stops.Length; i += 2)
                b.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString((string)stops[i]), Convert.ToDouble(stops[i + 1])));
            b.Freeze();
            return b;
        }

        static void Arc(DrawingContext dc, Pen pen, double from, double to, double radius)
        {
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(At(from, radius), false, false);
                c.ArcTo(At(to, radius), new Size(radius, radius), 0, Angle(to) - Angle(from) > 180, SweepDirection.Clockwise, true, false);
            }
            dc.DrawGeometry(null, pen, g);
        }

        static void Text(DrawingContext dc, string s, double size, FontWeight weight, Color color, double x, double y)
        {
#pragma warning disable 618
            var t = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(Lettering, FontStyles.Normal, weight, FontStretches.Normal), size, new SolidColorBrush(color));
#pragma warning restore 618
            dc.DrawText(t, new Point(x - t.Width / 2, y - t.Height / 2));
        }

        protected override void OnRender(DrawingContext dc)
        {
            var centre = new Point(C, C);

            // Nickel bezel: a bright outer ring, a dark groove and a reversed inner ring.
            dc.DrawEllipse(Linear(50, "#FFFDFBF4", 0, "#FFB9B4A8", .3, "#FF6E6A61", .62, "#FFD9D4C7", 1), new Pen(new SolidColorBrush(Color.FromRgb(0x3A, 0x37, 0x31)), 1), centre, 114, 114);
            dc.DrawEllipse(Linear(50, "#FF5A564D", 0, "#FF8F8A7E", .5, "#FFF4F0E4", 1), null, centre, 105, 105);
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0x1B, 0x19, 0x16)), null, centre, 100, 100);

            // Aged ivory dial, darker toward the rim where the bezel shades it.
            var ivory = new RadialGradientBrush { GradientOrigin = new Point(.45, .4) };
            ivory.GradientStops.Add(new GradientStop(Color.FromRgb(0xF6, 0xEE, 0xD8), 0));
            ivory.GradientStops.Add(new GradientStop(Color.FromRgb(0xEC, 0xE1, 0xC4), .72));
            ivory.GradientStops.Add(new GradientStop(Color.FromRgb(0xC2, 0xB2, 0x8D), 1));
            dc.DrawEllipse(ivory, null, centre, 98, 98);

            // Scale.
            Arc(dc, new Pen(new SolidColorBrush(Red), 6), 80, 100, 88);
            Arc(dc, new Pen(new SolidColorBrush(Ink), 1.2), 0, 100, 91);
            for (int p = 0; p <= 100; p += 2)
            {
                bool major = p % 10 == 0;
                var pen = new Pen(new SolidColorBrush(Ink), major ? 2.4 : 1);
                dc.DrawLine(pen, At(p, 91), At(p, major ? 78 : 84));
            }
            for (int p = 0; p <= 100; p += 20)
            {
                Point at = At(p, 64);
                Text(dc, p.ToString(CultureInfo.InvariantCulture), 17, FontWeights.SemiBold, p >= 80 ? Red : Ink, at.X, at.Y);
            }

            Text(dc, label, 12.5, FontWeights.SemiBold, Ink, C, C - 38);
            Text(dc, "% USED", 9, FontWeights.Normal, Ink, C, C - 24);

            // Two dial screws.
            foreach (double x in new[] { C - 32, C + 32 })
            {
                var at = new Point(x, C);
                dc.DrawEllipse(Linear(50, "#FFEFE9DA", 0, "#FF8A8375", 1), new Pen(new SolidColorBrush(Color.FromRgb(0x6A, 0x62, 0x52)), .6), at, 3.2, 3.2);
                dc.DrawLine(new Pen(new SolidColorBrush(Color.FromRgb(0x4A, 0x44, 0x3A)), .9), new Point(x - 2, C - 1.6), new Point(x + 2, C + 1.6));
            }
        }
    }

    public class IvoryGauge : Gauge
    {
        readonly RotateTransform needleTurn = new RotateTransform(GaugeFace.Angle(-3));
        readonly RotateTransform shadowTurn = new RotateTransform(GaugeFace.Angle(-3));
        // Slim pointer with a round counterweight behind the hub.
        const string NeedleShape = "M 119.2,35 L 120.8,35 L 123.6,120 L 122.4,142 A 5.5,5.5 0 1 1 117.6,142 L 116.4,120 Z";
        readonly TextBlock[] drums = new TextBlock[3];
        readonly TextBlock caption;

        public IvoryGauge(string label)
        {
            const double c = GaugeFace.C;
            Width = Height = GaugeFace.Size;

            // The static face is drawn once and cached, so the needle can move cheaply over it.
            Children.Add(new GaugeFace(label)
            {
                Effect = new DropShadowEffect { BlurRadius = 9, ShadowDepth = 3, Opacity = .5, Direction = 290 },
                CacheMode = new BitmapCache(2.5)
            });

            // Drum counter with the exact percentage.
            var counter = new Border
            {
                Width = 53, Height = 23, CornerRadius = new CornerRadius(2),
                Background = Brushes.Black, BorderThickness = new Thickness(1.5),
                BorderBrush = new LinearGradientBrush(Color.FromRgb(0x6A, 0x62, 0x52), Color.FromRgb(0xF8, 0xF2, 0xE0), 90)
            };
            var cells = new StackPanel { Orientation = Orientation.Horizontal };
            for (int i = 0; i < 3; i++)
            {
                drums[i] = new TextBlock
                {
                    FontFamily = GaugeFace.Lettering, FontSize = 16, FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromRgb(0xF3, 0xEC, 0xD9)),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                };
                var curve = new LinearGradientBrush { EndPoint = new Point(0, 1) };
                curve.GradientStops.Add(new GradientStop(Color.FromRgb(0x08, 0x08, 0x08), 0));
                curve.GradientStops.Add(new GradientStop(Color.FromRgb(0x46, 0x42, 0x3C), .45));
                curve.GradientStops.Add(new GradientStop(Color.FromRgb(0x08, 0x08, 0x08), 1));
                cells.Children.Add(new Border { Width = 16, Height = 20, Margin = new Thickness(i == 0 ? 0 : 1, 0, 0, 0), Background = curve, Child = drums[i] });
            }
            counter.Child = cells;
            Place(counter, c - 26.5, c + 30);

            caption = new TextBlock
            {
                HorizontalAlignment = HorizontalAlignment.Center, FontFamily = GaugeFace.Lettering, FontSize = 10.5,
                Foreground = new SolidColorBrush(Color.FromRgb(0x24, 0x20, 0x1B))
            };
            Place(new Border { Width = 110, Child = caption }, c - 55, c + 59);

            Children.Add(Needle(NeedleShape, shadowTurn, c, c, new SolidColorBrush(Color.FromArgb(0x48, 0, 0, 0)), 2.5, 3.5));
            Children.Add(Needle(NeedleShape, needleTurn, c, c, new SolidColorBrush(Color.FromRgb(0x1E, 0x1B, 0x17)), 0, 0));

            var hub = new System.Windows.Shapes.Ellipse
            {
                Width = 24, Height = 24, Stroke = new SolidColorBrush(Color.FromRgb(0x14, 0x12, 0x10)), StrokeThickness = 1,
                Fill = new RadialGradientBrush(Color.FromRgb(0x8D, 0x86, 0x7A), Color.FromRgb(0x22, 0x1F, 0x1B)) { GradientOrigin = new Point(.32, .28) }
            };
            Place(hub, c - 12, c - 12);

            // Reflection across the top of the glass.
            var glass = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 28,104 A 94,94 0 0 1 212,104 C 170,74 80,70 28,104 Z"),
                Fill = new LinearGradientBrush(Color.FromArgb(0x70, 255, 255, 255), Color.FromArgb(0x08, 255, 255, 255), 90),
                IsHitTestVisible = false
            };
            Children.Add(glass);
            }

        public void Show(Reading now)
        {
            Swing(GaugeFace.Angle(now.Percent ?? -3), needleTurn, shadowTurn);
            string digits = Digits(now.Percent, ' ');
            for (int i = 0; i < 3; i++) drums[i].Text = digits[i].ToString();
            caption.Text = now.Note;
        }
    }

    // ---- style 2: one white classic-car gauge, two in one. The big dial and
    //      odometer show the session, the small half-dial shows the week

    public class ClassicFace : FrameworkElement
    {
        public const double Size = 240, C = Size / 2, SmallY = C + 61;
        static readonly FontFamily Lettering = new FontFamily("Arial");
        static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x16));

        public ClassicFace() { Width = Height = Size; }

        public static double Angle(double percent) { return -135 + percent * 2.7; }
        public static double SmallAngle(double percent) { return -90 + percent * 1.8; }

        static Point At(double cy, double angle, double radius)
        {
            double a = angle * Math.PI / 180;
            return new Point(C + radius * Math.Sin(a), cy - radius * Math.Cos(a));
        }

        static void Arc(DrawingContext dc, double cy, double from, double to, double radius, double width)
        {
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(At(cy, from, radius), false, false);
                c.ArcTo(At(cy, to, radius), new Size(radius, radius), 0, to - from > 180, SweepDirection.Clockwise, true, false);
            }
            dc.DrawGeometry(null, new Pen(Ink, width), g);
        }

        static void Line(DrawingContext dc, double cy, double angle, double r1, double r2, double width)
        {
            dc.DrawLine(new Pen(Ink, width), At(cy, angle, r1), At(cy, angle, r2));
        }

        // Lettering that leans with the scale when turn is not zero.
        static void Text(DrawingContext dc, string s, double size, FontWeight weight, Point at, double turn)
        {
#pragma warning disable 618
            var t = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(Lettering, FontStyles.Normal, weight, FontStretches.Normal), size, Ink);
#pragma warning restore 618
            dc.PushTransform(new RotateTransform(turn, at.X, at.Y));
            dc.DrawText(t, new Point(at.X - t.Width / 2, at.Y - t.Height / 2));
            dc.Pop();
        }

        static Brush Polish(params object[] stops)
        {
            var b = new LinearGradientBrush { StartPoint = new Point(.15, 0), EndPoint = new Point(.85, 1) };
            for (int i = 0; i < stops.Length; i += 2)
                b.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString((string)stops[i]), Convert.ToDouble(stops[i + 1])));
            return b;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var centre = new Point(C, C);

            // Stepped, polished rim.
            dc.DrawEllipse(Polish("#FFF4F3EF", 0, "#FFA5A29B", .22, "#FFE9E7E1", .45, "#FF7F7C75", .75, "#FFD8D5CE", 1), new Pen(new SolidColorBrush(Color.FromRgb(0x55, 0x53, 0x4E)), .8), centre, 114, 114);
            dc.DrawEllipse(Polish("#FF8B8881", 0, "#FFFFFFFF", .3, "#FF9C9992", .6, "#FFFBFAF7", 1), new Pen(new SolidColorBrush(Color.FromRgb(0x77, 0x74, 0x6D)), .6), centre, 109.5, 109.5);
            dc.DrawEllipse(Polish("#FFE8E6E0", 0, "#FF8E8B84", .5, "#FFF6F5F1", 1), new Pen(new SolidColorBrush(Color.FromRgb(0x6A, 0x67, 0x61)), .6), centre, 104.5, 104.5);

            // White dial inside a pale grey inner wall.
            dc.DrawEllipse(Polish("#FFB9BDC0", 0, "#FFDDE0E2", .5, "#FFF0F2F3", 1), null, centre, 101, 101);
            var white = new RadialGradientBrush();
            white.GradientStops.Add(new GradientStop(Color.FromRgb(0xFF, 0xFF, 0xFF), 0));
            white.GradientStops.Add(new GradientStop(Color.FromRgb(0xFA, 0xFB, 0xFB), .85));
            white.GradientStops.Add(new GradientStop(Color.FromRgb(0xE6, 0xE9, 0xEA), 1));
            dc.DrawEllipse(white, null, centre, 96, 96);

            // Main scale: two double rings joined like a ladder.
            foreach (double r in new[] { 77.0, 74, 62, 59 }) Arc(dc, C, -135, 135, r, .9);
            for (int p = 0; p <= 100; p += 2)
            {
                double a = Angle(p);
                if (p % 10 == 0)
                {
                    Line(dc, C, a, 58.6, 77.4, 1.2);
                    Text(dc, p.ToString(CultureInfo.InvariantCulture), 11.5, FontWeights.Normal, At(C, a, 85.5), a);
                }
                else Line(dc, C, a, 59, 62, 1.6);
            }

            Text(dc, "SESSION", 11, FontWeights.Normal, new Point(C, C - 26), 0);

            // Small half-dial.
            foreach (double r in new[] { 35.0, 33, 28, 26.4 }) Arc(dc, SmallY, -90, 90, r, .6);
            for (int p = 0; p <= 100; p += 5)
            {
                double a = SmallAngle(p);
                if (p % 20 == 0)
                {
                    Line(dc, SmallY, a, 26.2, 35.2, .8);
                    Text(dc, p.ToString(CultureInfo.InvariantCulture), 7.5, FontWeights.Normal, At(SmallY, a, 40), a);
                }
                else Line(dc, SmallY, a, 26.4, 28, 1.2);
            }
            Text(dc, "WEEKLY", 7.5, FontWeights.Normal, new Point(C, SmallY - 12), 0);

            // Stop pin beside the zero mark.
            dc.DrawEllipse(Ink, null, At(C, -128, 51), 2.4, 2.4);
        }
    }

    public class ClassicGauge : Gauge, IInstrument
    {
        const double C = ClassicFace.C, Y = ClassicFace.SmallY;
        // Fine tip, broad flat tail.
        const string MainShape = "M 119.4,46 L 120.6,46 L 124,120 L 125.6,147 L 114.4,147 L 116,120 Z";
        const string SmallShape = "M 119.6,149 L 120.4,149 L 121.8,181 L 122.2,189 L 117.8,189 L 118.2,181 Z";

        readonly RotateTransform mainTurn = new RotateTransform(ClassicFace.Angle(-3)), mainShadow = new RotateTransform(ClassicFace.Angle(-3));
        readonly RotateTransform smallTurn = new RotateTransform(ClassicFace.SmallAngle(-3));
        readonly TextBlock[] wheels = new TextBlock[3];
        readonly TextBlock sessionNote = Lettering(7.5, FontWeights.Normal), weeklyNote = Lettering(7.5, FontWeights.Normal);
        readonly TextBlock weeklyPercent = Lettering(9, FontWeights.Bold);

        public ClassicGauge()
        {
            // One gauge does the work of two, so it is drawn larger.
            LayoutTransform = new ScaleTransform(1.4, 1.4);
            Width = Height = ClassicFace.Size;
            Children.Add(new ClassicFace()
            {
                Effect = new DropShadowEffect { BlurRadius = 9, ShadowDepth = 3, Opacity = .5, Direction = 290 },
                CacheMode = new BitmapCache(3.5)
            });

            // Odometer: three black wheels, then a white one that carries the % sign.
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            for (int i = 0; i < 4; i++)
            {
                bool sign = i == 3;
                var text = new TextBlock
                {
                    Text = sign ? "%" : "", FontFamily = new FontFamily("Arial"), FontSize = 12.5,
                    Foreground = sign ? Brushes.Black : Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                };
                if (!sign) wheels[i] = text;
                row.Children.Add(new Border
                {
                    Width = sign ? 14 : 11, Height = 15, Child = text, Margin = new Thickness(i == 0 ? 0 : .8, 0, 0, 0),
                    Background = sign ? Brushes.White : new SolidColorBrush(Color.FromRgb(0x10, 0x10, 0x12))
                });
            }
            Place(new Border { Child = row, BorderBrush = Brushes.Black, BorderThickness = new Thickness(.8), Background = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x58)) }, C - 25.5, C - 51);

            PlaceText(sessionNote, C - 19);
            PlaceText(weeklyPercent, Y + 8);
            PlaceText(weeklyNote, Y + 18);

            var black = new SolidColorBrush(Color.FromRgb(0x12, 0x12, 0x14));
            Children.Add(Needle(SmallShape, smallTurn, C, Y, black, 0, 0));
            Place(Hub(9), C - 4.5, Y - 4.5);
            Children.Add(Needle(MainShape, mainShadow, C, C, new SolidColorBrush(Color.FromArgb(0x38, 0, 0, 0)), 2, 3));
            Children.Add(Needle(MainShape, mainTurn, C, C, black, 0, 0));
            Place(Hub(15), C - 7.5, C - 7.5);
        }

        static TextBlock Lettering(double size, FontWeight weight)
        {
            return new TextBlock
            {
                HorizontalAlignment = HorizontalAlignment.Center, FontFamily = new FontFamily("Arial"), FontSize = size, FontWeight = weight,
                Foreground = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x16))
            };
        }

        void PlaceText(TextBlock text, double top)
        {
            Place(new Border { Width = 100, Child = text }, C - 50, top);
        }

        static UIElement Hub(double size)
        {
            return new System.Windows.Shapes.Ellipse
            {
                Width = size, Height = size,
                Fill = new RadialGradientBrush(Color.FromRgb(0x6C, 0x6E, 0x72), Color.FromRgb(0x0E, 0x0E, 0x10)) { GradientOrigin = new Point(.35, .3) }
            };
        }

        public void Show(Reading session, Reading weekly)
        {
            Swing(ClassicFace.Angle(session.Percent ?? -3), mainTurn, mainShadow);
            Swing(ClassicFace.SmallAngle(weekly.Percent ?? -3), smallTurn);
            string digits = Digits(session.Percent, '0');
            for (int i = 0; i < 3; i++) wheels[i].Text = digits[i].ToString();
            sessionNote.Text = session.Note;
            weeklyPercent.Text = weekly.Percent.HasValue ? Digits(weekly.Percent, ' ').Trim() + "%" : "";
            weeklyNote.Text = weekly.Note;
        }
    }

    // The lettering and marks of a drawn style's dial, in per cent.
    public class DialScale
    {
        public class Mark
        {
            public double At;
            public bool Major;
            public string Text;      // null for a plain line
        }

        public readonly string Label;
        public string Unit = "% USED";
        public int Digits = 3;
        public bool Tenths;
        public double RedFrom = 80;
        public readonly List<Mark> Marks = new List<Mark>();

        public DialScale(string label)
        {
            Label = label;
            for (int p = 0; p <= 100; p += 2)
                Marks.Add(new Mark { At = p, Major = p % 10 == 0, Text = p % 20 == 0 ? p.ToString(CultureInfo.InvariantCulture) : null });
        }
    }

    // Puts a drawn style on show: one gauge for the session, one for the week.
    public class DrawnPair : StackPanel, IInstrument
    {
        readonly DrawnGauge session, weekly;

        // Null when the name is not one of the drawn styles.
        public static DrawnPair Create(string style)
        {
            DrawnGauge session = DrawnGauge.Create(style, new DialScale("SESSION"));
            return session == null ? null : new DrawnPair(session, DrawnGauge.Create(style, new DialScale("WEEKLY")));
        }

        DrawnPair(DrawnGauge session, DrawnGauge weekly)
        {
            this.session = session;
            this.weekly = weekly;
            Orientation = Orientation.Horizontal;
            Children.Add(session);
            Children.Add(weekly);
        }

        public void Show(Reading sessionNow, Reading weeklyNow)
        {
            session.Show(sessionNow.Percent, sessionNow.Percent, sessionNow.Note);
            weekly.Show(weeklyNow.Percent, weeklyNow.Percent, weeklyNow.Note);
        }
    }

    // ---- the drawn styles: steampunk, dieselpunk, industrial, modern, funky and futuristic
    //
    // This part, down to "end of the drawn styles", is the same in AnalogUsage.cs and AnalogPerformance.cs.

    // Drawing helpers. Angles are in degrees, clockwise from the top.
    static class Ink
    {
        public const double C = 120;       // centre of a 240 x 240 gauge

        public static double Angle(double percent) { return -135 + percent * 2.7; }

        public static Point At(double angle, double radius) { return At(new Point(C, C), angle, radius); }

        public static Point At(Point centre, double angle, double radius)
        {
            double a = angle * Math.PI / 180;
            return new Point(centre.X + radius * Math.Sin(a), centre.Y - radius * Math.Cos(a));
        }

        static Color Parse(string colour) { return (Color)ColorConverter.ConvertFromString(colour); }

        public static Brush Flat(string colour)
        {
            var brush = new SolidColorBrush(Parse(colour));
            brush.Freeze();
            return brush;
        }

        public static Pen Pen(string colour, double width)
        {
            var pen = new Pen(Flat(colour), width);
            pen.Freeze();
            return pen;
        }

        // Stops are pairs: a colour, then its place from 0 to 1.
        static T Stops<T>(T brush, object[] stops) where T : GradientBrush
        {
            for (int i = 0; i < stops.Length; i += 2)
                brush.GradientStops.Add(new GradientStop(Parse((string)stops[i]), Convert.ToDouble(stops[i + 1])));
            brush.Freeze();
            return brush;
        }

        // Light falling from the upper left.
        public static Brush Slope(params object[] stops)
        {
            return Stops(new LinearGradientBrush { StartPoint = new Point(.15, .05), EndPoint = new Point(.85, .95) }, stops);
        }

        public static Brush Down(params object[] stops)
        {
            return Stops(new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) }, stops);
        }

        public static Brush Round(params object[] stops)
        {
            return Stops(new RadialGradientBrush { GradientOrigin = new Point(.38, .32) }, stops);
        }

        public static void Disc(DrawingContext dc, Brush fill, Pen edge, double radius)
        {
            dc.DrawEllipse(fill, edge, new Point(C, C), radius, radius);
        }

        public static void Arc(DrawingContext dc, Pen pen, double from, double to, double radius)
        {
            if (to - from < .01) return;
            var shape = new StreamGeometry();
            using (var c = shape.Open())
            {
                c.BeginFigure(At(from, radius), false, false);
                c.ArcTo(At(to, radius), new Size(radius, radius), 0, to - from > 180, SweepDirection.Clockwise, true, false);
            }
            dc.DrawGeometry(null, pen, shape);
        }

        public static void Line(DrawingContext dc, Pen pen, double angle, double inner, double outer)
        {
            dc.DrawLine(pen, At(angle, inner), At(angle, outer));
        }

        // A piece of a ring.
        public static Geometry Sector(double from, double to, double inner, double outer)
        {
            var shape = new StreamGeometry();
            using (var c = shape.Open())
            {
                bool large = to - from > 180;
                c.BeginFigure(At(from, outer), true, true);
                c.ArcTo(At(to, outer), new Size(outer, outer), 0, large, SweepDirection.Clockwise, true, false);
                c.LineTo(At(to, inner), true, false);
                c.ArcTo(At(from, inner), new Size(inner, inner), 0, large, SweepDirection.Counterclockwise, true, false);
            }
            shape.Freeze();
            return shape;
        }

        public static Geometry Polygon(params Point[] points)
        {
            var shape = new StreamGeometry();
            using (var c = shape.Open())
            {
                c.BeginFigure(points[0], true, true);
                for (int i = 1; i < points.Length; i++) c.LineTo(points[i], true, true);
            }
            shape.Freeze();
            return shape;
        }

        public static Geometry Hexagon(Point centre, double radius, double turn)
        {
            var points = new Point[6];
            for (int i = 0; i < 6; i++) points[i] = At(centre, turn + i * 60, radius);
            return Polygon(points);
        }

        // A spoked cogwheel. Tooth number one points up.
        public static Geometry Cog(Point centre, int teeth, double radius)
        {
            const double Half = 1.9;            // half the height of a tooth
            var points = new List<Point>();
            double step = 360.0 / teeth;
            for (int i = 0; i < teeth; i++)
            {
                points.Add(At(centre, (i - .32) * step, radius - Half));
                points.Add(At(centre, (i - .17) * step, radius + Half));
                points.Add(At(centre, (i + .17) * step, radius + Half));
                points.Add(At(centre, (i + .32) * step, radius - Half));
            }
            Geometry shape = Polygon(points.ToArray());
            double hole = radius * .2, reach = radius * .55;
            for (int i = 0; i < 5; i++)
                shape = Geometry.Combine(shape, new EllipseGeometry(At(centre, i * 72 + 36, reach), hole, hole), GeometryCombineMode.Exclude, null);
            shape.Freeze();
            return shape;
        }

        public static void Text(DrawingContext dc, string text, FontFamily family, double size, FontWeight weight, Brush fill, Point at, double turn)
        {
#pragma warning disable 618
            var t = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(family, FontStyles.Normal, weight, FontStretches.Normal), size, fill);
#pragma warning restore 618
            dc.PushTransform(new RotateTransform(turn, at.X, at.Y));
            dc.DrawText(t, new Point(at.X - t.Width / 2, at.Y - t.Height / 2));
            dc.Pop();
        }

        // A slotted screw head.
        public static void Screw(DrawingContext dc, Point at, double radius, Brush metal, Pen edge, double turn)
        {
            dc.DrawEllipse(metal, edge, at, radius, radius);
            dc.DrawLine(new Pen(edge.Brush, radius * .3), At(at, turn, radius * .75), At(at, turn + 180, radius * .75));
        }
    }

    // A part that never moves, drawn by the function it is given.
    public class Painted : FrameworkElement
    {
        readonly Action<DrawingContext> paint;
        public Painted(Action<DrawingContext> paint) { this.paint = paint; Width = Height = 2 * Ink.C; }
        protected override void OnRender(DrawingContext dc) { paint(dc); }
    }

    // A part that is redrawn as the needle moves. It is given the needle's angle.
    public class Following : FrameworkElement
    {
        static readonly DependencyProperty AngleProperty = DependencyProperty.Register("Angle", typeof(double), typeof(Following),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
        readonly Action<DrawingContext, double> paint;

        public Following(RotateTransform needle, Action<DrawingContext, double> paint)
        {
            this.paint = paint;
            Width = Height = 2 * Ink.C;
            IsHitTestVisible = false;
            System.Windows.Data.BindingOperations.SetBinding(this, AngleProperty, new System.Windows.Data.Binding("Angle") { Source = needle });
        }

        protected override void OnRender(DrawingContext dc) { paint(dc, (double)GetValue(AngleProperty)); }
    }

    // A liquid crystal display with seven-segment digits.
    public class SegmentDisplay : FrameworkElement
    {
        // Which segments make each digit: top, upper right, lower right, bottom, lower left, upper left, middle.
        static readonly int[] Shapes = { 0x3F, 0x06, 0x5B, 0x4F, 0x66, 0x6D, 0x7D, 0x07, 0x7F, 0x6F };
        const double Cell = 14, DigitWidth = 9.5, DigitHeight = 17;
        readonly int cells;
        string text = "";

        public SegmentDisplay(int cells) { this.cells = cells; Width = cells * Cell + 9; Height = 25; }

        public string Text
        {
            set { if (text != value) { text = value; InvalidateVisual(); } }
        }

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRoundedRectangle(Ink.Down("#FF9DAA94", 0, "#FFC3CDB6", 1), Ink.Pen("#FF2B2E2C", 2), new Rect(0, 0, Width, Height), 2, 2);
            Brush on = Ink.Flat("#FF1B211A"), off = Ink.Flat("#141B211A");
            string plain = text.Replace(".", "").PadLeft(cells);
            int point = text.IndexOf('.') < 0 ? -1 : cells - (text.Length - text.IndexOf('.'));
            for (int i = 0; i < cells; i++)
            {
                double x = 6 + i * Cell, y = 4;
                char c = plain[i];
                int lit = c >= '0' && c <= '9' ? Shapes[c - '0'] : c == '-' ? 0x40 : 0;
                for (int s = 0; s < 7; s++) dc.DrawGeometry((lit >> s & 1) == 1 ? on : off, null, Segment(s, x, y));
                if (i == point) dc.DrawRectangle(on, null, new Rect(x + DigitWidth + 1.2, y + DigitHeight - 2, 2, 2));
            }
        }

        static Geometry Segment(int s, double x, double y)
        {
            const double T = 1.1, Gap = .4, Mid = DigitHeight / 2;      // T: half the thickness of a segment
            if (s == 0 || s == 3 || s == 6)
            {
                double cy = y + (s == 0 ? T : s == 3 ? DigitHeight - T : Mid), l = x + T + Gap, r = x + DigitWidth - T - Gap;
                return Ink.Polygon(new Point(l, cy), new Point(l + T, cy - T), new Point(r - T, cy - T), new Point(r, cy), new Point(r - T, cy + T), new Point(l + T, cy + T));
            }
            double cx = x + (s == 1 || s == 2 ? DigitWidth - T : T);
            double top = y + (s == 1 || s == 5 ? T : Mid) + Gap, bottom = y + (s == 1 || s == 5 ? Mid : DigitHeight - T) - Gap;
            return Ink.Polygon(new Point(cx, top), new Point(cx + T, top + T), new Point(cx + T, bottom - T), new Point(cx, bottom), new Point(cx - T, bottom - T), new Point(cx - T, top + T));
        }
    }

    // What the drawn styles share. Each style draws its face, places its moving parts and shows the readings.
    public abstract class DrawnGauge : Gauge
    {
        protected const double C = Ink.C;
        protected readonly DialScale Scale;
        protected readonly RotateTransform Turn = new RotateTransform(Ink.Angle(-3), C, C);
        readonly RotateTransform shadowTurn = new RotateTransform(Ink.Angle(-3), C, C);

        // Saved names and menu names, in menu order.
        public static readonly string[,] Names =
        {
            { "steampunk", "Steampunk" }, { "dieselpunk", "Dieselpunk" }, { "industrial", "Industrial" },
            { "modern", "Modern" }, { "funky", "Funky" }, { "futuristic", "Futuristic" }
        };

        // Null when the name is not one of these styles.
        public static DrawnGauge Create(string style, DialScale scale)
        {
            switch (style)
            {
                case "steampunk": return new SteampunkGauge(scale);
                case "dieselpunk": return new DieselpunkGauge(scale);
                case "industrial": return new IndustrialGauge(scale);
                case "modern": return new ModernGauge(scale);
                case "funky": return new FunkyGauge(scale);
                case "futuristic": return new FuturisticGauge(scale);
                default: return null;
            }
        }

        protected DrawnGauge(DialScale scale)
        {
            Scale = scale;
            Width = Height = 2 * C;
        }

        // Position: 0 to 100 around the dial, or null to park the needle. Figure: the number to print.
        public void Show(double? position, double? figure, string caption)
        {
            double angle = Ink.Angle(position ?? -3);
            Swing(angle, Turn, shadowTurn);
            Update(angle, position, figure, caption);
        }

        protected abstract void Update(double angle, double? position, double? figure, string caption);

        protected bool HasRedZone { get { return Scale.RedFrom < 100; } }
        protected bool InRedZone(double? position) { return HasRedZone && position >= Scale.RedFrom; }

        // The fixed face is drawn once and kept as a picture, so the needle can move cheaply over it.
        protected void AddFace(Action<DrawingContext> paint)
        {
            Children.Add(new Painted(paint)
            {
                Effect = new DropShadowEffect { BlurRadius = 9, ShadowDepth = 3, Opacity = .5, Direction = 290 },
                CacheMode = new BitmapCache(3)
            });
        }

        protected void AddNeedle(string shape, Brush fill, Brush edge, double edgeWidth)
        {
            Children.Add(Needle(shape, shadowTurn, C, C, Ink.Flat("#50000000"), 2, 3));
            var needle = (System.Windows.Shapes.Path)Needle(shape, Turn, C, C, fill, 0, 0);
            needle.Stroke = edge;
            needle.StrokeThickness = edgeWidth;
            needle.StrokeLineJoin = PenLineJoin.Round;
            Children.Add(needle);
        }

        // A line of text, centred on the gauge at height y.
        protected TextBlock AddText(string family, double size, FontWeight weight, string colour, double y)
        {
            var text = new TextBlock
            {
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                FontFamily = new FontFamily(family), FontSize = size, FontWeight = weight, Foreground = Ink.Flat(colour)
            };
            double height = size * 1.6;
            Place(new Border { Width = 160, Height = height, Child = text, IsHitTestVisible = false }, C - 80, y - height / 2);
            return text;
        }

        // Mechanical number wheels.
        protected TextBlock[] AddDrums(double top, string family, FontWeight weight, string colour, Brush drum, Brush frame)
        {
            int count = Scale.Digits;
            double each = count > 3 ? 14 : 16, width = count * (each + 1) + 3;
            var drums = new TextBlock[count];
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            for (int i = 0; i < count; i++)
            {
                drums[i] = new TextBlock
                {
                    FontFamily = new FontFamily(family), FontSize = 15, FontWeight = weight, Foreground = Ink.Flat(colour),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                };
                row.Children.Add(new Border { Width = each, Margin = new Thickness(i == 0 ? 0 : 1, 0, 0, 0), Background = drum, Child = drums[i] });
            }
            Place(new Border
            {
                Width = width + 1, Height = 22, Background = Brushes.Black, BorderBrush = frame,
                BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(2), Child = row
            }, C - (width + 1) / 2, top);
            return drums;
        }

        protected static void Turnover(TextBlock[] drums, double? figure)
        {
            string text = figure.HasValue ? Whole(figure.Value).PadLeft(drums.Length) : new string('-', drums.Length);
            for (int i = 0; i < drums.Length; i++) drums[i].Text = text[i].ToString();
        }

        static string Whole(double figure)
        {
            return Math.Round(figure, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);
        }

        // The figure as text, with tenths where the scale has them and there is room.
        protected string Figure(double? figure, double tenthsBelow)
        {
            if (!figure.HasValue) return "--";
            return Scale.Tenths && figure < tenthsBelow - .05 ? figure.Value.ToString("0.0", CultureInfo.InvariantCulture) : Whole(figure.Value);
        }

        protected string FriendlyLabel { get { return Scale.Label.Substring(0, 1) + Scale.Label.Substring(1).ToLowerInvariant(); } }
        protected string FriendlyUnit { get { return Scale.Unit.Replace("USED", "used").Replace("MBIT/S", "Mbit/s"); } }
    }

    // Riveted brass, an enamel ring and open clockwork that the needle drives.
    public class SteampunkGauge : DrawnGauge
    {
        const string Serif = "Georgia";
        const string Even = "Cambria, Caladea, Georgia";      // Georgia's own digits differ in height
        const int CentreTeeth = 18;

        // Two cogs in mesh with the one on the needle's shaft: direction from the centre, teeth.
        static readonly double[,] Train = { { 52, 13 }, { -58, 11 } };
        readonly RotateTransform[] train = new RotateTransform[2];
        readonly TextBlock[] drums;
        readonly TextBlock caption;

        static double CogRadius(double teeth) { return teeth * 1.18; }

        // The angle of a cog that keeps its teeth in the gaps of the centre one.
        static double Meshed(int cog, double centreAngle)
        {
            double direction = Train[cog, 0], teeth = Train[cog, 1];
            return direction + 180 - 180 / teeth + (direction - centreAngle) * CentreTeeth / teeth;
        }

        public SteampunkGauge(DialScale scale) : base(scale)
        {
            AddFace(PaintFace);

            Brush brass = Ink.Slope("#FFF3D48A", 0, "#FFB9852F", .5, "#FF75501A", 1), copper = Ink.Slope("#FFF0A981", 0, "#FFAE5B34", .55, "#FF6B3018", 1);
            for (int i = 0; i < 2; i++)
            {
                Point at = Ink.At(Train[i, 0], CogRadius(CentreTeeth) + CogRadius(Train[i, 1]));
                train[i] = new RotateTransform(Meshed(i, Turn.Angle), at.X, at.Y);
                AddCog(at, (int)Train[i, 1], copper, train[i]);
            }
            AddCog(new Point(C, C), CentreTeeth, brass, Turn);

            drums = AddDrums(154, Even, FontWeights.Bold, "#FFF7E7C1", Ink.Down("#FF120B06", 0, "#FF5A3D22", .45, "#FF120B06", 1),
                Ink.Down("#FFF3D48A", 0, "#FFB9852F", .4, "#FF5E3D12", 1));
            caption = AddText(Even, 9, FontWeights.Bold, "#FF3A2412", 201);
            // A blued steel spade hand.
            AddNeedle("M 120,33 L 122,47 C 131,55 128,65 121.6,64 L 123,120 L 121.8,137 A 5.5,5.5 0 1 1 118.2,137 L 117,120 L 118.4,64 C 112,65 109,55 118,47 Z",
                Ink.Flat("#FF1D3557"), Ink.Flat("#FF0C1626"), .7);
            Place(new Painted(dc => Ink.Screw(dc, new Point(C, C), 9, Ink.Round("#FFFFF0BE", 0, "#FFC08A32", .6, "#FF6A4514", 1), Ink.Pen("#FF3A240A", 1), 35)) { IsHitTestVisible = false }, 0, 0);
        }

        void AddCog(Point at, int teeth, Brush metal, RotateTransform turn)
        {
            Children.Add(new System.Windows.Shapes.Path
            {
                Data = Ink.Cog(at, teeth, CogRadius(teeth)), Fill = metal, Stroke = Ink.Flat("#FF2A1808"), StrokeThickness = .7,
                RenderTransform = turn, IsHitTestVisible = false
            });
        }

        void PaintFace(DrawingContext dc)
        {
            // Brass rim with domed rivets, then a copper lip.
            Ink.Disc(dc, Ink.Slope("#FFFBE9B4", 0, "#FFC59339", .3, "#FF6E4917", .68, "#FFE2BA68", 1), Ink.Pen("#FF38230A", 1.2), 114);
            Ink.Disc(dc, Ink.Slope("#FF5F3D12", 0, "#FFB9852F", .5, "#FFF8E2A4", 1), null, 100);
            Ink.Disc(dc, Ink.Slope("#FFE79A6E", 0, "#FF7A3A1E", 1), Ink.Pen("#FF38230A", .8), 98);
            for (int i = 0; i < 12; i++)
            {
                Point at = Ink.At(i * 30 + 15, 107);
                dc.DrawEllipse(Ink.Flat("#70301C06"), null, new Point(at.X + 1, at.Y + 1.4), 4.4, 4.4);
                dc.DrawEllipse(Ink.Round("#FFFFF3CB", 0, "#FFC9973F", .55, "#FF6A4514", 1), Ink.Pen("#FF4A3010", .5), at, 4, 4);
            }

            // Aged enamel ring around the open movement.
            Ink.Disc(dc, Ink.Round("#FFF8EBCB", 0, "#FFEBD7AC", .75, "#FFC7A56C", 1), null, 95);
            Ink.Disc(dc, Ink.Round("#FF4A3220", 0, "#FF2A1A0E", .6, "#FF100904", 1), Ink.Pen("#FFB9852F", 2.4), 55);

            if (HasRedZone) dc.DrawGeometry(Ink.Flat("#FFA8321C"), null, Ink.Sector(Ink.Angle(Scale.RedFrom), Ink.Angle(100), 87, 92));
            Ink.Arc(dc, Ink.Pen("#FF3A2412", 1), -135, 135, 92);
            Ink.Arc(dc, Ink.Pen("#FF3A2412", .7), -135, 135, 87);
            foreach (var mark in Scale.Marks)
            {
                double a = Ink.Angle(mark.At);
                Ink.Line(dc, Ink.Pen("#FF3A2412", mark.Major ? 2.2 : .8), a, mark.Major ? 82 : 87, 92);
                if (mark.Text == null) continue;
                Ink.Text(dc, mark.Text, new FontFamily(Serif), 15, FontWeights.Bold, Ink.Flat("#FF3A2412"), Ink.At(a, 70), 0);
            }
            Ink.Text(dc, Scale.Label, new FontFamily(Serif), 10.5, FontWeights.Bold, Ink.Flat("#FF3A2412"), new Point(C, 187), 0);
        }

        protected override void Update(double angle, double? position, double? figure, string text)
        {
            for (int i = 0; i < 2; i++) Swing(Meshed(i, angle), train[i]);
            Turnover(drums, figure);
            caption.Text = text;
        }
    }

    // A black cockpit instrument on a bolted gunmetal flange, with luminous paint.
    public class DieselpunkGauge : DrawnGauge
    {
        const string Poster = "Impact, Arial Black";
        readonly TextBlock[] drums;
        readonly TextBlock caption;

        public DieselpunkGauge(DialScale scale) : base(scale)
        {
            AddFace(PaintFace);
            drums = AddDrums(145, Poster, FontWeights.Normal, "#FFF0E4B4", Ink.Down("#FF050505", 0, "#FF3C3D38", .45, "#FF050505", 1),
                Ink.Down("#FF23241F", 0, "#FF8B8C7E", 1));
            caption = AddText("Arial", 8.5, FontWeights.Bold, "#FFD9CFA0", 194);
            AddNeedle("M 120,30 L 125.5,58 L 123.5,120 L 126,136 L 114,136 L 116.5,120 L 114.5,58 Z", Ink.Flat("#FFF08A1D"), Ink.Flat("#FF3A1C02"), .8);
            Place(new Painted(delegate(DrawingContext dc)
            {
                var centre = new Point(C, C);
                dc.DrawEllipse(Ink.Slope("#FF8A8D80", 0, "#FF2A2B27", 1), Ink.Pen("#FF0B0B0A", 1), centre, 13, 13);
                dc.DrawGeometry(Ink.Slope("#FF3A3C36", 0, "#FF8D9082", 1), Ink.Pen("#FF0B0B0A", .8), Ink.Hexagon(centre, 8, 15));
            }) { IsHitTestVisible = false }, 0, 0);
        }

        static Geometry Flange(double half, double cut)
        {
            double a = C - half, b = C + half;
            return Ink.Polygon(new Point(a + cut, a), new Point(b - cut, a), new Point(b, a + cut), new Point(b, b - cut),
                new Point(b - cut, b), new Point(a + cut, b), new Point(a, b - cut), new Point(a, a + cut));
        }

        void PaintFace(DrawingContext dc)
        {
            // Flange with a machined edge and a slotted bolt in each corner.
            dc.DrawGeometry(Ink.Slope("#FF9A9D8E", 0, "#FF5B5E54", .35, "#FF34362F", 1), Ink.Pen("#FF11120F", 1.2), Flange(111, 30));
            dc.DrawGeometry(Ink.Slope("#FF565950", 0, "#FF6A6D61", .5, "#FF3C3E37", 1), Ink.Pen("#FF23251F", .8), Flange(106, 28));
            for (int i = 0; i < 4; i++)
            {
                Point at = Ink.At(45 + i * 90, 117);
                dc.DrawEllipse(Ink.Flat("#90000000"), null, new Point(at.X + 1, at.Y + 1.5), 9.5, 9.5);
                Ink.Screw(dc, at, 8.5, Ink.Slope("#FFC9CBBB", 0, "#FF6B6E62", .6, "#FF44463E", 1), Ink.Pen("#FF171814", 1), 20 + i * 67);
            }

            // Stepped rim.
            Ink.Disc(dc, Ink.Slope("#FF22231F", 0, "#FFA6A998", 1), Ink.Pen("#FF11120F", 1), 103);
            Ink.Disc(dc, Ink.Slope("#FFC98A45", 0, "#FF6B3F17", .55, "#FFB87A38", 1), Ink.Pen("#FF11120F", .8), 99);
            Ink.Disc(dc, Ink.Flat("#FF161713"), null, 95);
            // Sunrays behind the scale, as on a 1930s radio.
            for (int i = 0; i < 18; i++)
                dc.DrawGeometry(Ink.Flat("#FF262822"), null, Ink.Sector(-135 + i * 15 + 3.75, -135 + i * 15 + 11.25, 20, 94));
            Ink.Disc(dc, Ink.Flat("#FF161713"), null, 51);

            if (HasRedZone) dc.DrawGeometry(Ink.Flat("#FFC93A1C"), null, Ink.Sector(Ink.Angle(Scale.RedFrom), Ink.Angle(100), 87, 92));
            foreach (var mark in Scale.Marks)
            {
                double a = Ink.Angle(mark.At);
                if (mark.Major)
                    dc.DrawGeometry(Ink.Flat("#FFEDE3B2"), null, Ink.Polygon(Ink.At(a - 1.9, 92), Ink.At(a + 1.9, 92), Ink.At(a + .9, 78), Ink.At(a - .9, 78)));
                else Ink.Line(dc, Ink.Pen("#FFBDB58C", 1.1), a, 86, 92);
                if (mark.Text != null)
                    Ink.Text(dc, mark.Text, new FontFamily(Poster), 19, FontWeights.Normal, Ink.Flat("#FFEDE3B2"), Ink.At(a, 64), 0);
            }

            // A winged bolt above the hub.
            for (int side = -1; side <= 1; side += 2)
                for (int i = 0; i < 3; i++)
                {
                    double y = 86 + i * 4.6, far = 31 - i * 7;
                    dc.DrawGeometry(Ink.Flat("#FFC98A45"), null, Ink.Polygon(new Point(C + side * 8, y), new Point(C + side * far, y), new Point(C + side * (far - 3.5), y + 2.8), new Point(C + side * 8, y + 2.8)));
                }
            dc.DrawGeometry(Ink.Flat("#FFEDE3B2"), null, Geometry.Parse("M 122.5,81 L 115.5,93 L 119.5,93 L 117,103 L 124.5,90.5 L 120.5,90.5 Z"));

            Ink.Text(dc, Scale.Label, new FontFamily(Poster), 13, FontWeights.Normal, Ink.Flat("#FFEDE3B2"), new Point(C, 178), 0);
        }

        protected override void Update(double angle, double? position, double? figure, string text)
        {
            Turnover(drums, figure);
            caption.Text = text;
        }
    }

    // A process gauge from the factory floor: safety yellow, hazard stripes and a liquid crystal display.
    public class IndustrialGauge : DrawnGauge
    {
        const string Din = "Bahnschrift, DIN Alternate, Arial";
        readonly SegmentDisplay display;
        readonly TextBlock caption;

        public IndustrialGauge(DialScale scale) : base(scale)
        {
            AddFace(PaintFace);
            display = new SegmentDisplay(scale.Digits);
            Place(display, C - display.Width / 2, 139);
            caption = AddText(Din, 9.5, FontWeights.SemiBold, "#FF1D1F20", 180);
            AddNeedle("M 119,36 L 121,36 L 122.6,120 L 122.6,137 L 117.4,137 L 117.4,120 Z", Ink.Flat("#FFD8231A"), Ink.Flat("#FF7A0F0A"), .5);
            Place(new Painted(delegate(DrawingContext dc)
            {
                var centre = new Point(C, C);
                dc.DrawEllipse(Ink.Flat("#FF1D1F20"), null, centre, 12, 12);
                dc.DrawGeometry(Ink.Slope("#FFF2F4F5", 0, "#FF8E9497", 1), Ink.Pen("#FF3A3E40", .7), Ink.Hexagon(centre, 8.5, 0));
                dc.DrawEllipse(Ink.Slope("#FF7C8285", 0, "#FFDDE1E3", 1), Ink.Pen("#FF3A3E40", .5), centre, 4, 4);
            }) { IsHitTestVisible = false }, 0, 0);
        }

        void PaintFace(DrawingContext dc)
        {
            // Cast housing with six bolted lugs.
            Geometry housing = new EllipseGeometry(new Point(C, C), 107, 107);
            for (int i = 0; i < 6; i++)
                housing = Geometry.Combine(housing, new EllipseGeometry(Ink.At(30 + i * 60, 102), 13.5, 13.5), GeometryCombineMode.Union, null);
            dc.DrawGeometry(Ink.Slope("#FFFFDF5E", 0, "#FFF7BE0B", .45, "#FFC98F00", 1), Ink.Pen("#FF5C4300", 1.2), housing);
            Ink.Disc(dc, null, Ink.Pen("#80FFF0A8", 1.4), 103);
            for (int i = 0; i < 6; i++)
            {
                Point at = Ink.At(30 + i * 60, 103);
                dc.DrawEllipse(Ink.Slope("#FFF4F6F7", 0, "#FF868C90", 1), Ink.Pen("#FF3F4446", .8), at, 7, 7);
                dc.DrawGeometry(Ink.Flat("#FF2A2D2F"), null, Ink.Hexagon(at, 3.8, i * 23));
            }

            Ink.Disc(dc, Ink.Flat("#FF1D1F20"), null, 94);
            Ink.Disc(dc, Ink.Round("#FFFFFFFF", 0, "#FFF3F5F4", .8, "#FFD9DDDC", 1), null, 90);

            // Working range, caution and danger. Without a red zone the band is plain.
            if (HasRedZone)
            {
                double caution = Scale.RedFrom - 20;
                dc.DrawGeometry(Ink.Flat("#FF2E9E57"), null, Ink.Sector(-135, Ink.Angle(caution), 80, 87));
                dc.DrawGeometry(Ink.Flat("#FFF5B400"), null, Ink.Sector(Ink.Angle(caution), Ink.Angle(Scale.RedFrom), 80, 87));
                dc.DrawGeometry(Ink.Flat("#FFD8231A"), null, Ink.Sector(Ink.Angle(Scale.RedFrom), 135, 80, 87));
            }
            else dc.DrawGeometry(Ink.Flat("#FF9FB4C0"), null, Ink.Sector(-135, 135, 80, 87));

            foreach (var mark in Scale.Marks)
            {
                double a = Ink.Angle(mark.At);
                Ink.Line(dc, Ink.Pen("#FF1D1F20", mark.Major ? 2.4 : .9), a, mark.Major ? 75 : 80, 87);
                if (mark.Text != null)
                    Ink.Text(dc, mark.Text, new FontFamily(Din), 15, FontWeights.Bold, Ink.Flat("#FF1D1F20"), Ink.At(a, 62), 0);
            }
            Ink.Text(dc, Scale.Label, new FontFamily(Din), 11.5, FontWeights.Bold, Ink.Flat("#FF1D1F20"), new Point(C, 87), 0);
            Ink.Text(dc, Scale.Unit, new FontFamily(Din), 8.5, FontWeights.Normal, Ink.Flat("#FF1D1F20"), new Point(C, 99), 0);

            // Hazard stripes in the gap of the scale.
            Geometry plate = Ink.Sector(154, 206, 72, 87);
            dc.DrawGeometry(Ink.Flat("#FFF7BE0B"), null, plate);
            dc.PushClip(plate);
            for (double x = 40; x < 200; x += 16)
                dc.DrawGeometry(Ink.Flat("#FF1D1F20"), null, Ink.Polygon(new Point(x + 34, 174), new Point(x + 42, 174), new Point(x + 6, 210), new Point(x - 2, 210)));
            dc.Pop();
        }

        protected override void Update(double angle, double? position, double? figure, string text)
        {
            display.Text = Figure(figure, 1000);
            caption.Text = text;
        }
    }

    // Flat and quiet: one coloured band, a small handle and a large number.
    public class ModernGauge : DrawnGauge
    {
        const string Sans = "Segoe UI Variable Display, Segoe UI, Selawik, Arial";
        const string Blue = "#FF2457F5", Alarm = "#FFE0322F";
        const double Track = 94;
        readonly TextBlock number, caption;
        readonly System.Windows.Shapes.Ellipse handle;
        readonly Following band;
        Pen bandPen = BandPen(Blue);
        string colour = Blue;

        static Pen BandPen(string colour)
        {
            return new Pen(Ink.Flat(colour), 11) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        }

        public ModernGauge(DialScale scale) : base(scale)
        {
            AddFace(PaintFace);
            band = new Following(Turn, (dc, angle) => Ink.Arc(dc, bandPen, -135, Math.Min(135, angle), Track));
            Children.Add(band);

            handle = new System.Windows.Shapes.Ellipse
            {
                Width = 19, Height = 19, Fill = Brushes.White, Stroke = Ink.Flat(Blue), StrokeThickness = 5, IsHitTestVisible = false,
                RenderTransform = new TransformGroup { Children = { new TranslateTransform(C - 9.5, C - Track - 9.5), Turn } }
            };
            Children.Add(handle);

            number = AddText(Sans, 52, FontWeights.SemiBold, "#FF141B2D", 115);
            caption = AddText(Sans, 10, FontWeights.Normal, "#FF5A6478", 199);
        }

        void PaintFace(DrawingContext dc)
        {
            Ink.Disc(dc, Ink.Down("#FFFFFFFF", 0, "#FFF0F3F8", 1), Ink.Pen("#FFD3D9E3", 1), 112);
            var track = new Pen(Ink.Flat("#FFE1E6EF"), 11) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            Ink.Arc(dc, track, -135, 135, Track);
            foreach (var mark in Scale.Marks)
                if (mark.Text != null)
                    Ink.Text(dc, mark.Text, new FontFamily(Sans), 10.5, FontWeights.Normal, Ink.Flat("#FF5A6478"), Ink.At(Ink.Angle(mark.At), 77), 0);
            Ink.Text(dc, FriendlyLabel, new FontFamily(Sans), 14, FontWeights.SemiBold, Ink.Flat("#FF141B2D"), new Point(C, 77), 0);
            Ink.Text(dc, FriendlyUnit, new FontFamily(Sans), 12, FontWeights.Normal, Ink.Flat("#FF5A6478"), new Point(C, 150), 0);
        }

        protected override void Update(double angle, double? position, double? figure, string text)
        {
            string wanted = InRedZone(position) ? Alarm : Blue;
            if (wanted != colour)
            {
                colour = wanted;
                bandPen = BandPen(colour);
                handle.Stroke = bandPen.Brush;
                band.InvalidateVisual();
            }
            number.Text = Figure(figure, 100);
            caption.Text = text;
        }
    }

    // A flower with a face. Its eyes follow the needle, and it changes colour as the reading climbs.
    public class FunkyGauge : DrawnGauge
    {
        const string Fat = "Arial Black, Segoe UI Black";
        const string Plum = "#FF3A0F6B";
        static readonly string[] Party = { "#FFE6177E", "#FFE85D00", "#FF008C95", "#FF7A2BE0" };
        readonly System.Windows.Shapes.Ellipse face;
        readonly TextBlock number, caption;

        public FunkyGauge(DialScale scale) : base(scale)
        {
            AddFace(PaintFace);
            face = new System.Windows.Shapes.Ellipse { Width = 116, Height = 116, Stroke = Ink.Flat(Plum), StrokeThickness = 2.5 };
            Place(face, C - 58, C - 58);

            foreach (double x in new[] { C - 23, C + 23 })
            {
                var eye = new Point(x, 100);
                Place(new Painted(dc => dc.DrawEllipse(Brushes.White, Ink.Pen(Plum, 2.5), eye, 15, 15)), 0, 0);
                // Turned about the middle of the eye by the needle's own angle.
                var look = new TransformGroup { Children = { new TranslateTransform(C - eye.X, C - eye.Y), Turn, new TranslateTransform(eye.X - C, eye.Y - C) } };
                Children.Add(new Painted(delegate(DrawingContext dc)
                {
                    dc.DrawEllipse(Ink.Flat(Plum), null, new Point(eye.X, eye.Y - 6), 7, 7);
                    dc.DrawEllipse(Brushes.White, null, new Point(eye.X, eye.Y - 9), 2, 2);
                }) { RenderTransform = look, IsHitTestVisible = false });
            }

            // The number sits in the mouth.
            Place(new Painted(dc => dc.DrawGeometry(Ink.Flat(Plum), null, Geometry.Parse("M 86,138 Q 120,146 154,138 Q 153,170 120,171 Q 87,170 86,138 Z"))), 0, 0);
            number = AddText(Fat, 17, FontWeights.Black, "#FFFFFFFF", 154);
            caption = AddText("Arial", 8.5, FontWeights.Bold, Plum, 189);

            AddNeedle("M 120,35 L 132,57 L 124.5,55 L 124.5,120 L 115.5,120 L 115.5,55 L 108,57 Z", Ink.Flat("#FF14D2C6"), Ink.Flat(Plum), 2.2);
            Place(new Painted(delegate(DrawingContext dc)
            {
                dc.DrawEllipse(Ink.Flat("#FFFF4F9A"), Ink.Pen(Plum, 2.5), new Point(C, C), 11, 11);
                dc.DrawEllipse(Ink.Flat("#C0FFFFFF"), null, new Point(C - 3.5, C - 4), 3, 2.2);
            }) { IsHitTestVisible = false }, 0, 0);
        }

        void PaintFace(DrawingContext dc)
        {
            var petals = new Point[360];
            for (int i = 0; i < petals.Length; i++) petals[i] = Ink.At(i, 106 + 6.5 * Math.Cos(12 * i * Math.PI / 180));
            dc.DrawGeometry(Ink.Flat("#FFFF3D9A"), Ink.Pen(Plum, 2.5), Ink.Polygon(petals));
            Ink.Disc(dc, Ink.Flat("#FFFF9417"), Ink.Pen(Plum, 2), 99);
            Ink.Disc(dc, Ink.Flat("#FFFFF6D6"), Ink.Pen(Plum, 2), 94);

            int turn = 0;
            foreach (var mark in Scale.Marks)
            {
                double a = Ink.Angle(mark.At);
                Brush paint = Ink.Flat(HasRedZone && mark.At >= Scale.RedFrom ? "#FFE3202B" : mark.Major ? Party[turn++ % Party.Length] : Plum);
                double size = mark.Major ? 3.4 : 1.2;
                dc.DrawEllipse(paint, null, Ink.At(a, 87), size, size);
                if (mark.Text != null)
                    Ink.Text(dc, mark.Text, new FontFamily(Fat), 13, FontWeights.Black, paint, Ink.At(a, 72), turn % 4 < 2 ? 9 : -9);
            }
            Ink.Text(dc, Scale.Label, new FontFamily(Fat), 9.5, FontWeights.Black, Ink.Flat("#FFE6177E"), new Point(C, 201), 0);
        }

        protected override void Update(double angle, double? position, double? figure, string text)
        {
            face.Fill = Ink.Flat(InRedZone(position) ? "#FFFF6A4D" : HasRedZone && position >= Scale.RedFrom - 20 ? "#FFFFA62B" : "#FFFFD91A");
            number.Text = Figure(figure, 100) + (Scale.Tenths || !figure.HasValue ? "" : "%");
            caption.Text = text;
        }
    }

    // A head-up display: smoked glass, light segments and a cursor instead of a needle.
    public class FuturisticGauge : DrawnGauge
    {
        const string Thin = "Segoe UI Variable Display Light, Segoe UI Light, Selawik Light, Segoe UI, Arial";
        const string Sans = "Segoe UI Semibold, Selawik Semibold, Segoe UI, Arial";
        const int Segments = 50;
        const double Step = 270.0 / Segments;

        static readonly Geometry[] Shapes = new Geometry[Segments], Halos = new Geometry[Segments];
        readonly Brush[] lit = new Brush[Segments], glow = new Brush[Segments];
        readonly RotateTransform orbit = new RotateTransform(0, C, C);
        readonly TextBlock number, caption;

        static FuturisticGauge()
        {
            for (int i = 0; i < Segments; i++)
            {
                double from = -135 + i * Step;
                Shapes[i] = Ink.Sector(from + .7, from + Step - .7, 86, 99);
                Halos[i] = Ink.Sector(from - .3, from + Step + .3, 83.5, 101.5);
            }
        }

        public FuturisticGauge(DialScale scale) : base(scale)
        {
            for (int i = 0; i < Segments; i++)
            {
                double at = (double)i / (Segments - 1);
                bool red = HasRedZone && 100.0 * i / Segments >= Scale.RedFrom - .01;
                Color c = red ? Color.FromRgb(0xFF, 0x3B, 0x6B)
                    : Color.FromRgb((byte)(0x7A + at * (0x8E - 0x7A)), (byte)(0x5C + at * (0xF1 - 0x5C)), 0xFF);
                lit[i] = new SolidColorBrush(c);
                glow[i] = new SolidColorBrush(Color.FromArgb(0x38, c.R, c.G, c.B));
                lit[i].Freeze();
                glow[i].Freeze();
            }

            AddFace(PaintFace);
            Children.Add(new Following(Turn, PaintSegments));
            Children.Add(new Painted(delegate(DrawingContext dc)
            {
                foreach (double start in new[] { 0.0, 120, 240 }) Ink.Arc(dc, Ink.Pen("#FF8FA8FF", 2), start, start + 46, 61);
            }) { RenderTransform = orbit, IsHitTestVisible = false });
            // The cursor rides outside the segments and points at the scale.
            Children.Add(Needle("M 120,24 L 110,5 L 130,5 Z", Turn, C, C, Ink.Flat("#409CF3FF"), 0, 0));
            Children.Add(Needle("M 120,21 L 113.5,8 L 126.5,8 Z", Turn, C, C, Ink.Flat("#FFEAFCFF"), 0, 0));

            number = AddText(Thin, 46, FontWeights.Light, "#FFF1FBFF", 119);
            caption = AddText(Sans, 9.5, FontWeights.SemiBold, "#FFB9C8FF", 196);
        }

        void PaintFace(DrawingContext dc)
        {
            Ink.Disc(dc, Ink.Round("#E0232C5E", 0, "#E8141A40", .6, "#F0090C24", 1), Ink.Pen("#FF4B5BB0", 1), 112);
            foreach (double side in new[] { -1.0, 1 })
            {
                double middle = 180 + side * 20;
                Ink.Arc(dc, Ink.Pen("#FF7A5CFF", 3), middle - 14, middle + 14, 107);
            }
            Ink.Arc(dc, Ink.Pen("#404F63C8", 1), -135, 135, 104);
            for (int i = 0; i < Segments; i++) dc.DrawGeometry(Ink.Flat("#2E9DB2FF"), null, Shapes[i]);
            Ink.Disc(dc, null, Ink.Pen("#505F74D8", 1), 61);
            foreach (var mark in Scale.Marks)
                if (mark.Text != null)
                    Ink.Text(dc, mark.Text, new FontFamily(Sans), 10, FontWeights.SemiBold, Ink.Flat("#FFB9C8FF"), Ink.At(Ink.Angle(mark.At), 74), 0);
            Ink.Text(dc, Scale.Label, new FontFamily(Sans), 11, FontWeights.SemiBold, Ink.Flat("#FF9CF3FF"), new Point(C, 84), 0);
            Ink.Text(dc, FriendlyUnit, new FontFamily(Sans), 11, FontWeights.SemiBold, Ink.Flat("#FFB9C8FF"), new Point(C, 152), 0);
        }

        void PaintSegments(DrawingContext dc, double angle)
        {
            int count = (int)Math.Round((angle + 135) / Step);
            for (int i = 0; i < Math.Min(Segments, count); i++)
            {
                dc.DrawGeometry(glow[i], null, Halos[i]);
                dc.DrawGeometry(lit[i], null, Shapes[i]);
            }
        }

        protected override void Update(double angle, double? position, double? figure, string text)
        {
            Swing(-2 * angle, orbit);
            number.Text = Figure(figure, 100);
            caption.Text = text;
        }
    }

    // ---- end of the drawn styles

    // -------------------------------------------------------------- window

    public class WidgetWindow : Window
    {
        static readonly TimeSpan RefreshEvery = TimeSpan.FromMinutes(5);
        static readonly TimeSpan RetryAfterReset = TimeSpan.FromMinutes(1);
        static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(15);
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        readonly Settings settings = Settings.Load();
        // Saved name, menu name. The drawn styles follow these in the menu.
        static readonly string[,] Styles = { { "ivory", "Ivory instrument" }, { "classic", "White two-in-one" } };
        readonly Border dials = new Border { HorizontalAlignment = HorizontalAlignment.Center };
        readonly Grid stage = new Grid { HorizontalAlignment = HorizontalAlignment.Center };
        readonly FrameworkElement grip = BuildGrip();
        IInstrument instrument;
        readonly ScaleTransform zoom = new ScaleTransform(1, 1);
        readonly TextBlock plateText;
        readonly Border plate;
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        readonly UsageResult demo;

        UsageResult latest;
        string problem;
        DateTime lastTry = DateTime.MinValue, lastGood = DateTime.MinValue;
        bool busy;
        IntPtr handle, hook;
        Native.WinEventProc hookProc;    // kept in a field so it is not garbage collected
        bool desktopShown;

        public WidgetWindow(UsageResult demo)
        {
            this.demo = demo;
            Title = "Claude usage gauges";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            SizeToContent = SizeToContent.WidthAndHeight;
            UseLayoutRounding = true;

            plateText = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 300,
                FontFamily = new FontFamily("Segoe UI"), FontSize = 12.5, Foreground = new SolidColorBrush(Color.FromRgb(0xF3, 0xEC, 0xD9))
            };
            plate = new Border
            {
                Child = plateText, Padding = new Thickness(12, 6, 12, 7), Margin = new Thickness(0, 2, 0, 6),
                CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
                Background = new SolidColorBrush(Color.FromRgb(0x24, 0x20, 0x1B)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x8F, 0x8A, 0x7E)), BorderThickness = new Thickness(1),
                Visibility = Visibility.Hidden
            };

            stage.Children.Add(dials);
            stage.Children.Add(grip);
            WireResizing();
            BuildDials();
            var root = new StackPanel { LayoutTransform = zoom };
            root.Children.Add(stage);
            // The plate has its own reserved strip, so the window never changes size when a message appears.
            root.Children.Add(new Grid { Height = 74, Children = { plate } });
            Content = root;
            SetScale(settings.Scale);
            ContextMenu = BuildMenu();

            MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
            {
                if (e.ButtonState != MouseButtonState.Pressed) return;
                DragMove();
                SavePosition();
            };
            SourceInitialized += OnSourceReady;
            Loaded += delegate
            {
                PlaceOnScreen();
                timer.Tick += delegate { Tick(); };
                timer.Start();
                Refresh();
            };
            Closed += delegate
            {
                if (hook != IntPtr.Zero) Native.UnhookWinEvent(hook);
                settings.Save();
            };
        }

        void BuildDials()
        {
            DrawnPair drawn = DrawnPair.Create(settings.Style);
            if (drawn != null) instrument = drawn;
            else if (settings.Style == "classic") instrument = new ClassicGauge();
            else instrument = new IvoryPair();
            var dial = (FrameworkElement)instrument;
            dials.Child = dial;

            // The grip sits on the rim at the lower right of the (rightmost) round gauge.
            dials.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double inset = dials.DesiredSize.Height * 0.1464 - grip.Width / 2;
            grip.Margin = new Thickness(0, 0, inset, inset);
            Draw();
        }

        // ---- resizing

        static FrameworkElement BuildGrip()
        {
            var marks = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 6,16 L 16,6 M 10,17 L 17,10"),
                Stroke = new SolidColorBrush(Color.FromRgb(0xF3, 0xEC, 0xD9)), StrokeThickness = 1.6
            };
            return new Border
            {
                Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Child = marks,
                Background = new SolidColorBrush(Color.FromArgb(0xD8, 0x24, 0x20, 0x1B)),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                Cursor = Cursors.SizeNWSE, Opacity = 0, ToolTip = "Drag to resize"
            };
        }

        void SetScale(double scale)
        {
            settings.Scale = zoom.ScaleX = zoom.ScaleY = Settings.ClampScale(scale);
        }

        // Drag the grip, or hold Ctrl and turn the wheel. The top left corner stays where it is.
        void WireResizing()
        {
            Point corner = new Point();
            double startReach = 0, startScale = 1;

            stage.MouseEnter += delegate { grip.Opacity = 1; };
            stage.MouseLeave += delegate { if (!grip.IsMouseCaptured) grip.Opacity = 0; };

            grip.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
            {
                e.Handled = true;                      // otherwise the window would move
                corner = PointToScreen(new Point(0, 0));
                startReach = Reach(corner, e);
                startScale = settings.Scale;
                if (startReach > 0) grip.CaptureMouse();
            };
            grip.MouseMove += delegate(object sender, MouseEventArgs e)
            {
                if (grip.IsMouseCaptured) SetScale(startScale * Reach(corner, e) / startReach);
            };
            grip.MouseLeftButtonUp += delegate { grip.ReleaseMouseCapture(); };
            grip.LostMouseCapture += delegate
            {
                settings.Save();
                if (!stage.IsMouseOver) grip.Opacity = 0;
            };
            stage.MouseWheel += delegate(object sender, MouseWheelEventArgs e)
            {
                // Asked from Windows directly, because the widget usually does not have the keyboard focus.
                if (Native.GetAsyncKeyState(Native.VK_CONTROL) >= 0) return;
                SetScale(settings.Scale * (e.Delta > 0 ? 1.05 : 1 / 1.05));
                settings.Save();
            };
        }

        // How far the mouse is from the window's top left corner, along the diagonal, in screen pixels.
        double Reach(Point corner, MouseEventArgs e)
        {
            Point at = PointToScreen(e.GetPosition(this));
            return (at.X - corner.X) + (at.Y - corner.Y);
        }

        // ---- refresh

        void Tick()
        {
            DateTime now = DateTime.Now;
            bool windowEnded = latest != null &&
                ((latest.Session != null && latest.Session.Expired(now)) || (latest.Weekly != null && latest.Weekly.Expired(now)));
            if (now - lastTry >= (windowEnded ? RetryAfterReset : RefreshEvery) || now < lastTry) Refresh();
            else Draw();
        }

        void Refresh()
        {
            if (busy) return;
            busy = true;
            lastTry = DateTime.Now;
            if (demo != null) { Accept(demo); return; }

            string path = settings.ClaudePath;
            Task.Factory.StartNew(delegate
            {
                // An empty folder, so Claude Code finds no project settings to load.
                string work = Path.Combine(Settings.Folder, "work");
                Directory.CreateDirectory(work);
                return ClaudeCode.ReadUsage(path, work);
            }).ContinueWith(delegate(Task<UsageResult> t)
            {
                Accept(t.IsFaulted ? new UsageResult { Problem = t.Exception.GetBaseException().Message } : t.Result);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        void Accept(UsageResult result)
        {
            busy = false;
            problem = result.Problem;
            if (problem == null) { latest = result; lastGood = DateTime.Now; }
            Draw();
        }

        void Draw()
        {
            instrument.Show(
                Read(latest == null ? null : latest.Session, "HH:mm"),
                Read(latest == null ? null : latest.Weekly, "ddd HH:mm"));

            // A brief hiccup keeps the last reading; the plate appears once there is nothing fresh to show.
            bool stale = DateTime.Now - lastGood > StaleAfter;
            plateText.Text = problem ?? "";
            plate.Visibility = problem != null && stale ? Visibility.Visible : Visibility.Hidden;
        }

        Reading Read(Meter meter, string format)
        {
            DateTime now = DateTime.Now;
            if (meter == null || meter.Expired(now))
                return new Reading { Note = lastTry == DateTime.MinValue || busy ? "READING" : meter != null ? "WINDOW RESET" : "NO READING" };
            string note = now - lastGood > StaleAfter
                ? "AS OF " + lastGood.ToString("HH:mm", CultureInfo.InvariantCulture)
                : meter.ResetsAt.HasValue
                    ? "RESETS " + meter.ResetsAt.Value.ToString(format, CultureInfo.InvariantCulture).ToUpperInvariant()
                    : "";
            return new Reading { Percent = meter.Percent, Note = note };
        }

        // ---- menu

        ContextMenu BuildMenu()
        {
            var menu = new ContextMenu();
            var status = new MenuItem { IsEnabled = false };
            menu.Items.Add(status);
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Refresh now", delegate { Refresh(); }));
            menu.Items.Add(Item("Open usage page", delegate { Open("https://claude.ai/settings/usage"); }));

            var style = new MenuItem { Header = "Style" };
            var styles = new List<string[]>();
            foreach (var list in new[] { Styles, DrawnGauge.Names })
                for (int i = 0; i < list.GetLength(0); i++) styles.Add(new[] { list[i, 0], list[i, 1] });
            foreach (string[] each in styles)
            {
                string name = each[0];
                var choice = Item(each[1], delegate
                {
                    settings.Style = name;
                    settings.Save();
                    BuildDials();
                });
                choice.Tag = name;
                style.Items.Add(choice);
            }
            menu.Items.Add(style);

            var size = new MenuItem { Header = "Size" };
            foreach (double value in new[] { 0.7, 0.85, 1.0, 1.25, 1.5, 2.0 })
            {
                double scale = value;
                var choice = Item(scale.ToString("P0", CultureInfo.InvariantCulture), delegate
                {
                    SetScale(scale);
                    settings.Save();
                });
                choice.Tag = scale;
                size.Items.Add(choice);
            }
            menu.Items.Add(size);

            var onTop = Item("Keep above other windows", delegate
            {
                settings.OnTop = !settings.OnTop;
                settings.Save();
                ApplyLayer();
            });
            menu.Items.Add(onTop);
            var startup = Item("Start with Windows", delegate { SetStartup(!StartsWithWindows()); });
            menu.Items.Add(startup);
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Exit", delegate { Close(); }));

            menu.Opened += delegate
            {
                status.Header = problem ?? (lastGood == DateTime.MinValue ? "Reading usage..." : "Updated " + lastGood.ToString("HH:mm", CultureInfo.InvariantCulture));
                onTop.IsChecked = settings.OnTop;
                startup.IsChecked = StartsWithWindows();
                foreach (MenuItem choice in style.Items) choice.IsChecked = (string)choice.Tag == settings.Style;
                foreach (MenuItem choice in size.Items) choice.IsChecked = Math.Abs((double)choice.Tag - settings.Scale) < .001;
            };
            return menu;
        }

        static MenuItem Item(string text, Action action)
        {
            var item = new MenuItem { Header = text };
            item.Click += delegate { action(); };
            return item;
        }

        static void Open(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (System.ComponentModel.Win32Exception) { }
        }

        static bool StartsWithWindows()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                return key != null && key.GetValue("AnalogUsage") != null;
        }

        static void SetStartup(bool on)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) key.SetValue("AnalogUsage", "\"" + System.Reflection.Assembly.GetExecutingAssembly().Location + "\"");
                else key.DeleteValue("AnalogUsage", false);
            }
        }

        // ---- position and layer

        void PlaceOnScreen()
        {
            double left = settings.Left, top = settings.Top;
            if (double.IsNaN(left) || double.IsNaN(top))
            {
                // Top right, where the Windows 7 gadgets lived.
                left = SystemParameters.WorkArea.Right - ActualWidth - 16;
                top = SystemParameters.WorkArea.Top + 16;
            }
            double minX = SystemParameters.VirtualScreenLeft, minY = SystemParameters.VirtualScreenTop;
            Left = Math.Max(minX, Math.Min(left, minX + SystemParameters.VirtualScreenWidth - ActualWidth));
            Top = Math.Max(minY, Math.Min(top, minY + SystemParameters.VirtualScreenHeight - ActualHeight));
        }

        void SavePosition()
        {
            settings.Left = Left;
            settings.Top = Top;
            settings.Save();
        }

        void OnSourceReady(object sender, EventArgs e)
        {
            handle = new WindowInteropHelper(this).Handle;
            // A tool window stays out of Alt+Tab.
            Native.SetWindowLong(handle, Native.GWL_EXSTYLE, Native.GetWindowLong(handle, Native.GWL_EXSTYLE) | Native.WS_EX_TOOLWINDOW);
            HwndSource.FromHwnd(handle).AddHook(OnMessage);
            hookProc = OnForegroundChanged;
            hook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, hookProc, 0, 0, 0);
            ApplyLayer();
        }

        bool Raised { get { return settings.OnTop || desktopShown; } }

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
            var name = new StringBuilder(64);
            Native.GetClassName(window, name, name.Capacity);
            string cls = name.ToString();
            bool shown = cls == "WorkerW" || cls == "Progman";
            if (shown == desktopShown) return;
            desktopShown = shown;
            ApplyLayer();
        }

        // Keeps the widget at desktop level when it is clicked.
        IntPtr OnMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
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
        public const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80, WM_WINDOWPOSCHANGING = 0x46, VK_CONTROL = 0x11;
        public const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOZORDER = 4, SWP_NOACTIVATE = 0x10, EVENT_SYSTEM_FOREGROUND = 3;
        public static readonly IntPtr HWND_BOTTOM = new IntPtr(1), HWND_TOPMOST = new IntPtr(-1), HWND_NOTOPMOST = new IntPtr(-2);

        [StructLayout(LayoutKind.Sequential)]
        public struct WINDOWPOS { public IntPtr hwnd, hwndInsertAfter; public int x, y, cx, cy; public uint flags; }

        public delegate void WinEventProc(IntPtr hook, uint evt, IntPtr window, int obj, int child, uint thread, uint time);

        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr hwnd, int index, int value);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
        [DllImport("user32.dll")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint process, uint thread, uint flags);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr hook);
    }

    public static class Program
    {
        // AnalogUsage.exe                 normal use
        // AnalogUsage.exe --demo 37 82    fixed readings, to try the look without Claude Code
        [STAThread]
        public static void Main(string[] args)
        {
            UsageResult demo = null;
            double s, w;
            if (args.Length == 3 && args[0] == "--demo" &&
                double.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out s) &&
                double.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out w))
                demo = new UsageResult
                {
                    Session = new Meter { Percent = Math.Max(0, Math.Min(100, s)), ResetsAt = DateTime.Now.AddHours(2.5) },
                    Weekly = new Meter { Percent = Math.Max(0, Math.Min(100, w)), ResetsAt = DateTime.Now.AddDays(3) }
                };

            bool first;
            using (new Mutex(true, "AnalogUsage.SingleInstance", out first))
            {
                if (!first) return;
                new Application().Run(new WidgetWindow(demo));
            }
        }
    }
}
