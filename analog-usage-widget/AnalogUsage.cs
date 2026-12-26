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

    // A style of widget. To add one, implement this and list it in WidgetWindow.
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

    // -------------------------------------------------------------- window

    public class WidgetWindow : Window
    {
        static readonly TimeSpan RefreshEvery = TimeSpan.FromMinutes(5);
        static readonly TimeSpan RetryAfterReset = TimeSpan.FromMinutes(1);
        static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(15);
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        readonly Settings settings = Settings.Load();
        // Saved name, menu name.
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
            if (settings.Style == "classic") instrument = new ClassicGauge();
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
            for (int i = 0; i < Styles.GetLength(0); i++)
            {
                string name = Styles[i, 0];
                var choice = Item(Styles[i, 1], delegate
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
