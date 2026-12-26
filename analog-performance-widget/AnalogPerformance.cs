// Analogue processor, memory and network gauges for the Windows 11 desktop.
// Each gauge is a widget of its own, with its own place, size and style. One program runs them all.
// One file, C# 5, WPF. install.cmd builds it with the compiler that ships with Windows.
//
// Where the numbers come from: Windows itself, once a second. No administrator
// rights, no other programs, and nothing is sent over the network.
//     Processor  GetSystemTimes        https://learn.microsoft.com/windows/win32/api/processthreadsapi/nf-processthreadsapi-getsystemtimes
//     Memory     GlobalMemoryStatusEx  https://learn.microsoft.com/windows/win32/api/sysinfoapi/nf-sysinfoapi-globalmemorystatusex
//     Network    GetIfEntry2           https://learn.microsoft.com/windows/win32/api/netioapi/nf-netioapi-getifentry2
//
// The dials, resizing and window handling match the Claude usage gauges (AnalogUsage.cs).
// They are repeated here so that each widget installs from its own folder.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Microsoft.Win32;

namespace AnalogPerformance
{
    // ---------------------------------------------------------------- data

    // Processor use: the share of time since the last call that the processor was not idle.
    public class ProcessorMeter
    {
        const int AverageOver = 60;      // samples, one a second
        readonly Queue<double> recent = new Queue<double>();
        long lastIdle, lastTotal;
        bool primed;

        public double Average { get; private set; }

        // Null on the first call, because one reading has nothing to be compared with.
        public double? Sample()
        {
            long idle, kernel, user;
            if (!Native.GetSystemTimes(out idle, out kernel, out user)) return null;
            return Add(idle, kernel, user);
        }

        // Windows counts idle time as part of kernel time, so kernel + user is all the time there was.
        public double? Add(long idle, long kernel, long user)
        {
            long total = kernel + user, idleSpan = idle - lastIdle, span = total - lastTotal;
            bool usable = primed && span > 0;
            lastIdle = idle;
            lastTotal = total;
            primed = true;
            if (!usable) return null;

            double percent = Math.Max(0, Math.Min(100, 100.0 * (span - idleSpan) / span));
            recent.Enqueue(percent);
            if (recent.Count > AverageOver) recent.Dequeue();
            double sum = 0;
            foreach (double value in recent) sum += value;
            Average = sum / recent.Count;
            return percent;
        }
    }

    // Physical memory. "In use" is everything Windows could not hand out at once.
    public class MemoryState
    {
        const double GB = 1024.0 * 1024 * 1024;
        public double UsedGB, TotalGB;
        public double Percent { get { return 100 * UsedGB / TotalGB; } }

        public static MemoryState Sample()      // null if Windows does not answer
        {
            var status = new Native.MEMORYSTATUSEX();
            status.dwLength = (uint)Marshal.SizeOf(typeof(Native.MEMORYSTATUSEX));
            if (!Native.GlobalMemoryStatusEx(ref status) || status.ullTotalPhys == 0) return null;
            return new MemoryState { TotalGB = status.ullTotalPhys / GB, UsedGB = (status.ullTotalPhys - status.ullAvailPhys) / GB };
        }
    }

    // A network interface that can be chosen for the network gauge.
    public class InterfaceInfo
    {
        const uint Loopback = 24, Tunnel = 131;
        const int Down = 2, NotPresent = 6, LowerLayerDown = 7;      // the last one: a layer below it is down

        public Guid Id;              // stays the same after a restart, unlike the interface's number
        public string Name;          // as in Windows' network connections
        public bool Connected;

        // The interfaces a person would recognise, by name. Windows also lists its own helpers, which are left out.
        public static List<InterfaceInfo> List()
        {
            var found = new List<InterfaceInfo>();
            IntPtr table;
            if (Native.GetIfTable2(out table) != 0) return found;
            try
            {
                int count = Marshal.ReadInt32(table), size = Marshal.SizeOf(typeof(Native.MIB_IF_ROW2));
                for (int i = 0; i < count; i++)
                {
                    IntPtr at = IntPtr.Add(table, 8 + i * size);       // the rows start 8 bytes in
                    var row = (Native.MIB_IF_ROW2)Marshal.PtrToStructure(at, typeof(Native.MIB_IF_ROW2));
                    string name = Marshal.PtrToStringUni(IntPtr.Add(at, Native.MIB_IF_ROW2.AliasOffset));
                    bool filter = (row.Flags & Native.MIB_IF_ROW2.FilterInterface) != 0;
                    // Windows marks its hidden adapters with a star, as in "Local Area Connection* 1".
                    if (filter || row.Type == Loopback || row.Type == Tunnel || row.OperStatus == NotPresent ||
                        string.IsNullOrEmpty(name) || name.Contains("*")) continue;
                    found.Add(new InterfaceInfo { Id = row.InterfaceGuid, Name = name, Connected = IsConnected(row) });
                }
            }
            finally { Native.FreeMibTable(table); }
            found.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
            return found;
        }

        // The interface Windows uses to reach the internet, or null when there is none.
        public static Guid? Automatic()
        {
            Native.MIB_IF_ROW2 row;
            return FindRow(null, out row) == null ? row.InterfaceGuid : (Guid?)null;
        }

        // Reads the chosen interface, or the automatic one when chosen is null. Returns null, or what went wrong.
        internal static string FindRow(Guid? chosen, out Native.MIB_IF_ROW2 row)
        {
            row = new Native.MIB_IF_ROW2();
            if (chosen.HasValue)
            {
                Guid id = chosen.Value;
                if (Native.ConvertInterfaceGuidToLuid(ref id, out row.InterfaceLuid) != 0) return "NOT CONNECTED";
            }
            // This only looks up the route to a public address. Nothing is sent to it.
            else if (Native.GetBestInterface(0x01010101, out row.InterfaceIndex) != 0) return "NOT CONNECTED";

            if (Native.GetIfEntry2(ref row) != 0) return chosen.HasValue ? "NOT CONNECTED" : "NO READING";
            return IsConnected(row) ? null : "NOT CONNECTED";
        }

        static bool IsConnected(Native.MIB_IF_ROW2 row)
        {
            return row.OperStatus != Down && row.OperStatus != NotPresent && row.OperStatus != LowerLayerDown;
        }
    }

    // Traffic on one network interface, in megabits a second.
    public class NetworkMeter
    {
        readonly Stopwatch clock = Stopwatch.StartNew();
        ulong lastLuid;
        long lastIn, lastOut;
        double lastSeconds;
        bool primed;

        // The interface to read. Null follows the one Windows uses to reach the internet.
        public Guid? Chosen;

        // Never null. Down and Up are empty when there is nothing to show, and Note says why.
        public Traffic Sample()
        {
            Native.MIB_IF_ROW2 row;
            string trouble = InterfaceInfo.FindRow(Chosen, out row);
            if (trouble != null)
            {
                primed = false;
                return new Traffic { Note = trouble };
            }
            if (row.InterfaceLuid != lastLuid) primed = false;       // changed from cable to Wi-Fi, for example
            lastLuid = row.InterfaceLuid;
            return Add((long)row.InOctets, (long)row.OutOctets, clock.Elapsed.TotalSeconds) ?? new Traffic { Note = "READING" };
        }

        // Null when there is no earlier count to compare with, or the counters restarted.
        public Traffic Add(long bytesIn, long bytesOut, double seconds)
        {
            double span = seconds - lastSeconds;
            long received = bytesIn - lastIn, sent = bytesOut - lastOut;
            bool usable = primed && span > 0 && received >= 0 && sent >= 0;
            lastIn = bytesIn;
            lastOut = bytesOut;
            lastSeconds = seconds;
            primed = true;
            return usable ? new Traffic { Down = received * 8 / span / 1e6, Up = sent * 8 / span / 1e6 } : null;
        }
    }

    // ------------------------------------------------------------ settings

    // What is remembered about one gauge.
    public class GaugeSettings
    {
        public const double MinScale = 0.5, MaxScale = 2.5;
        public double Left = double.NaN, Top = double.NaN, Scale = 1.0;
        public bool Shown = true, OnTop;
        public string Style = "classic";
        public string Interface = "";        // network gauge only: the chosen interface, or empty for automatic

        public static double ClampScale(double scale) { return Math.Max(MinScale, Math.Min(MaxScale, scale)); }
    }

    // All gauges share one file, with lines such as "memory.scale=1.25".
    public class Settings
    {
        static readonly string Folder =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AnalogPerformance");
        static readonly string FilePath = Path.Combine(Folder, "settings.ini");

        readonly Dictionary<string, GaugeSettings> gauges = new Dictionary<string, GaugeSettings>();

        public GaugeSettings For(string gauge)
        {
            GaugeSettings found;
            if (!gauges.TryGetValue(gauge, out found)) gauges[gauge] = found = new GaugeSettings();
            return found;
        }

        public static Settings Load()
        {
            var settings = new Settings();
            try
            {
                foreach (string line in File.ReadAllLines(FilePath))
                {
                    int dot = line.IndexOf('.'), eq = line.IndexOf('=');
                    if (dot < 1 || eq < dot) continue;
                    var s = settings.For(line.Substring(0, dot).Trim());
                    string key = line.Substring(dot + 1, eq - dot - 1).Trim(), value = line.Substring(eq + 1).Trim();
                    double n;
                    bool number = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out n);
                    if (key == "left" && number) s.Left = n;
                    else if (key == "top" && number) s.Top = n;
                    else if (key == "scale" && number) s.Scale = GaugeSettings.ClampScale(n);
                    else if (key == "shown") s.Shown = value != "0";
                    else if (key == "ontop") s.OnTop = value == "1";
                    else if (key == "style") s.Style = value;
                    else if (key == "interface") s.Interface = value;
                }
            }
            catch (IOException) { }                    // first run: no file yet
            catch (UnauthorizedAccessException) { }
            return settings;
        }

        public void Save()
        {
            var lines = new List<string>();
            foreach (var pair in gauges)
            {
                GaugeSettings s = pair.Value;
                lines.Add(pair.Key + ".left=" + s.Left.ToString(CultureInfo.InvariantCulture));
                lines.Add(pair.Key + ".top=" + s.Top.ToString(CultureInfo.InvariantCulture));
                lines.Add(pair.Key + ".scale=" + s.Scale.ToString(CultureInfo.InvariantCulture));
                lines.Add(pair.Key + ".shown=" + (s.Shown ? "1" : "0"));
                lines.Add(pair.Key + ".ontop=" + (s.OnTop ? "1" : "0"));
                lines.Add(pair.Key + ".style=" + s.Style);
                if (s.Interface != "") lines.Add(pair.Key + ".interface=" + s.Interface);
            }
            try
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllLines(FilePath, lines);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    // -------------------------------------------------------------- gauges

    // What one gauge should show.
    public class Reading
    {
        public double? Position;     // 0 to 100 around the dial; null parks the needle just below zero, like an unpowered instrument
        public double? Figure;       // the number on the counter
        public string Line1 = "", Line2 = "";       // small print
    }

    // Network speed in megabits a second.
    public class Traffic
    {
        public double? Down, Up;
        public string Note = "";
        public double? Total { get { return Down + Up; } }

        // Speeds run from a trickle to a gigabit, so the dial gives each tenfold step the same room.
        // Returns 0 to 100 around the dial: 0, 1, 10, 100 and 1000 Mbit/s sit at 0, 25, 50, 75 and 100.
        public static double Position(double speed)
        {
            return speed < 1 ? 25 * Math.Max(0, speed) : Math.Min(100, 25 + 25 * Math.Log10(speed));
        }

        public static string Text(double speed)
        {
            return speed.ToString(speed < 9.95 ? "0.0" : "0", CultureInfo.InvariantCulture);
        }
    }

    // The lettering and marks of a dial. Positions run from 0 to 100 around it.
    public class DialScale
    {
        public class Mark
        {
            public double At;
            public bool Major;
            public string Text;      // null for a plain line
        }

        public string Label, Unit = "";
        public int Digits = 3;
        public bool Tenths;                                  // the white odometer wheel shows tenths instead of a % sign
        public double RedFrom = 100;                         // 100: no red zone
        public readonly List<Mark> Marks = new List<Mark>();

        public static DialScale Percent(string label, int textEvery)
        {
            var scale = new DialScale { Label = label, Unit = "% USED", RedFrom = 80 };
            for (int p = 0; p <= 100; p += 2)
                scale.Marks.Add(new Mark { At = p, Major = p % 10 == 0, Text = p % textEvery == 0 ? p.ToString(CultureInfo.InvariantCulture) : null });
            return scale;
        }

        public static DialScale Network(bool detailed)
        {
            var scale = new DialScale { Label = "NETWORK", Unit = "MBIT/S", Digits = 4, Tenths = true };
            for (int i = 0; i < 10; i += 2) scale.Add(i / 10.0, i == 0, i == 0 ? "0" : null);
            foreach (int step in new[] { 1, 10, 100 })
                for (int i = 1; i < 10; i++)
                    scale.Add(i * step, i == 1 || detailed && (i == 2 || i == 5),
                        i == 1 || detailed && (i == 2 || i == 5) ? (i * step).ToString(CultureInfo.InvariantCulture) : null);
            scale.Add(1000, true, detailed ? "1000" : "1K");
            return scale;
        }

        void Add(double speed, bool major, string text)
        {
            Marks.Add(new Mark { At = Traffic.Position(speed), Major = major, Text = text });
        }
    }

    // A style of gauge. To add one, implement this and list it in GaugeWindow, or add a DrawnGauge.
    public interface IInstrument
    {
        void Show(Reading now);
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

        // Where a needle was last sent.
        static readonly DependencyProperty TargetProperty =
            DependencyProperty.RegisterAttached("Target", typeof(double), typeof(Gauge), new PropertyMetadata(double.NegativeInfinity));

        protected static void Swing(double angle, params RotateTransform[] turns)
        {
            // New readings arrive every second, so the needle glides instead of bouncing, stays still
            // for changes too small to see, and is drawn at 20 frames a second to go easy on the
            // processor it is measuring.
            if (Math.Abs(angle - (double)turns[0].GetValue(TargetProperty)) < 1) return;
            foreach (var turn in turns) turn.SetValue(TargetProperty, angle);
            var swing = new DoubleAnimation(angle, TimeSpan.FromSeconds(.5))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Timeline.SetDesiredFrameRate(swing, 20);
            foreach (var turn in turns) turn.BeginAnimation(RotateTransform.AngleProperty, swing);
        }

        // Exactly "count" characters: the figure as a whole number, or dashes when there is none.
        protected static string Digits(double? figure, char pad, int count)
        {
            if (!figure.HasValue) return new string('-', count);
            double most = Math.Pow(10, count) - 1;
            return Math.Min(most, Math.Round(figure.Value, MidpointRounding.AwayFromZero)).ToString("0", CultureInfo.InvariantCulture).PadLeft(count, pad);
        }
    }

    // ---- style 1: ivory dial, nickel rim and, for percentages, a red zone

    // The fixed parts of the instrument: bezel, dial, scale and lettering.
    public class GaugeFace : FrameworkElement
    {
        public const double Size = 240, C = Size / 2;
        public static readonly FontFamily Lettering = new FontFamily("Bahnschrift, DIN Alternate, Segoe UI, Arial");
        static readonly Color Ink = Color.FromRgb(0x24, 0x20, 0x1B);
        static readonly Color Red = Color.FromRgb(0xB3, 0x26, 0x1E);
        readonly DialScale scale;

        public GaugeFace(DialScale scale) { this.scale = scale; Width = Height = Size; }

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
            if (scale.RedFrom < 100) Arc(dc, new Pen(new SolidColorBrush(Red), 6), scale.RedFrom, 100, 88);
            Arc(dc, new Pen(new SolidColorBrush(Ink), 1.2), 0, 100, 91);
            foreach (var mark in scale.Marks)
            {
                var pen = new Pen(new SolidColorBrush(Ink), mark.Major ? 2.4 : 1);
                dc.DrawLine(pen, At(mark.At, 91), At(mark.At, mark.Major ? 78 : 84));
                if (mark.Text == null) continue;
                Point at = At(mark.At, 64);
                Text(dc, mark.Text, 17, FontWeights.SemiBold, scale.RedFrom < 100 && mark.At >= scale.RedFrom ? Red : Ink, at.X, at.Y);
            }

            Text(dc, scale.Label, 12.5, FontWeights.SemiBold, Ink, C, C - 38);
            Text(dc, scale.Unit, 9, FontWeights.Normal, Ink, C, C - 24);

            // Two dial screws.
            foreach (double x in new[] { C - 32, C + 32 })
            {
                var at = new Point(x, C);
                dc.DrawEllipse(Linear(50, "#FFEFE9DA", 0, "#FF8A8375", 1), new Pen(new SolidColorBrush(Color.FromRgb(0x6A, 0x62, 0x52)), .6), at, 3.2, 3.2);
                dc.DrawLine(new Pen(new SolidColorBrush(Color.FromRgb(0x4A, 0x44, 0x3A)), .9), new Point(x - 2, C - 1.6), new Point(x + 2, C + 1.6));
            }
        }
    }

    public class IvoryGauge : Gauge, IInstrument
    {
        readonly RotateTransform needleTurn = new RotateTransform(GaugeFace.Angle(-3));
        readonly RotateTransform shadowTurn = new RotateTransform(GaugeFace.Angle(-3));
        // Slim pointer with a round counterweight behind the hub.
        const string NeedleShape = "M 119.2,35 L 120.8,35 L 123.6,120 L 122.4,142 A 5.5,5.5 0 1 1 117.6,142 L 116.4,120 Z";
        readonly TextBlock[] drums;
        readonly TextBlock caption;

        public IvoryGauge(DialScale scale)
        {
            int digits = scale.Digits;
            drums = new TextBlock[digits];
            const double c = GaugeFace.C;
            Width = Height = GaugeFace.Size;

            // The static face is drawn once and cached, so the needle can move cheaply over it.
            Children.Add(new GaugeFace(scale)
            {
                Effect = new DropShadowEffect { BlurRadius = 9, ShadowDepth = 3, Opacity = .5, Direction = 290 },
                CacheMode = new BitmapCache(2.5)
            });

            // Drum counter with the exact figure.
            double drumWidth = digits > 3 ? 15 : 16, counterWidth = digits * (drumWidth + 1) + 2;
            var counter = new Border
            {
                Width = counterWidth, Height = 23, CornerRadius = new CornerRadius(2),
                Background = Brushes.Black, BorderThickness = new Thickness(1.5),
                BorderBrush = new LinearGradientBrush(Color.FromRgb(0x6A, 0x62, 0x52), Color.FromRgb(0xF8, 0xF2, 0xE0), 90)
            };
            var cells = new StackPanel { Orientation = Orientation.Horizontal };
            for (int i = 0; i < digits; i++)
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
                cells.Children.Add(new Border { Width = drumWidth, Height = 20, Margin = new Thickness(i == 0 ? 0 : 1, 0, 0, 0), Background = curve, Child = drums[i] });
            }
            counter.Child = cells;
            Place(counter, c - counterWidth / 2, c + 30);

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
            Swing(GaugeFace.Angle(now.Position ?? -3), needleTurn, shadowTurn);
            string digits = Digits(now.Figure, ' ', drums.Length);
            for (int i = 0; i < drums.Length; i++) drums[i].Text = digits[i].ToString();
            caption.Text = (now.Line1 + "  " + now.Line2).Trim();
        }
    }

    // ---- style 2: white classic-car gauge with an odometer

    public class ClassicFace : FrameworkElement
    {
        public const double Size = 240, C = Size / 2;
        static readonly FontFamily Lettering = new FontFamily("Arial");
        static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x16));

        readonly DialScale scale;

        public ClassicFace(DialScale scale) { this.scale = scale; Width = Height = Size; }

        public static double Angle(double percent) { return -135 + percent * 2.7; }

        static Point At(double angle, double radius)
        {
            double a = angle * Math.PI / 180;
            return new Point(C + radius * Math.Sin(a), C - radius * Math.Cos(a));
        }

        static void Arc(DrawingContext dc, double from, double to, double radius, double width)
        {
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(At(from, radius), false, false);
                c.ArcTo(At(to, radius), new Size(radius, radius), 0, to - from > 180, SweepDirection.Clockwise, true, false);
            }
            dc.DrawGeometry(null, new Pen(Ink, width), g);
        }

        static void Line(DrawingContext dc, double angle, double r1, double r2, double width)
        {
            dc.DrawLine(new Pen(Ink, width), At(angle, r1), At(angle, r2));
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
            foreach (double r in new[] { 77.0, 74, 62, 59 }) Arc(dc, -135, 135, r, .9);
            foreach (var mark in scale.Marks)
            {
                double a = Angle(mark.At);
                if (mark.Major) Line(dc, a, 58.6, 77.4, 1.2);
                else Line(dc, a, 59, 62, 1.6);
                if (mark.Text != null) Text(dc, mark.Text, 11.5, FontWeights.Normal, At(a, 85.5), a);
            }

            Text(dc, scale.Label, 11, FontWeights.Normal, new Point(C, C - 28.5), 0);
            Text(dc, scale.Unit, 7.5, FontWeights.Normal, new Point(C, C - 18.5), 0);

            // Stop pin beside the zero mark.
            dc.DrawEllipse(Ink, null, At(-128, 51), 2.4, 2.4);
        }
    }

    public class ClassicGauge : Gauge, IInstrument
    {
        const double C = ClassicFace.C;
        // Fine tip, broad flat tail. The tail is short so that it does not hide the lettering at low readings.
        const string NeedleShape = "M 119.4,46 L 120.6,46 L 124,120 L 125.2,138 L 114.8,138 L 116,120 Z";

        readonly RotateTransform needleTurn = new RotateTransform(ClassicFace.Angle(-3)), shadowTurn = new RotateTransform(ClassicFace.Angle(-3));
        readonly bool tenths;
        readonly TextBlock[] wheels;                 // black wheels, then a white one
        readonly TextBlock line1, line2;

        public ClassicGauge(DialScale scale)
        {
            tenths = scale.Tenths;
            Width = Height = ClassicFace.Size;
            Children.Add(new ClassicFace(scale)
            {
                Effect = new DropShadowEffect { BlurRadius = 9, ShadowDepth = 3, Opacity = .5, Direction = 290 },
                CacheMode = new BitmapCache(3.5)
            });
            wheels = AddOdometer(scale.Digits, scale.Digits > 3 ? 10 : 11, tenths ? 10 : 14);
            line1 = AddText(C + 34);
            line2 = AddText(C + 46);
            Children.Add(Needle(NeedleShape, shadowTurn, C, C, new SolidColorBrush(Color.FromArgb(0x38, 0, 0, 0)), 2, 3));
            Children.Add(Needle(NeedleShape, needleTurn, C, C, new SolidColorBrush(Color.FromRgb(0x12, 0x12, 0x14)), 0, 0));
            Place(new System.Windows.Shapes.Ellipse
            {
                Width = 15, Height = 15,
                Fill = new RadialGradientBrush(Color.FromRgb(0x6C, 0x6E, 0x72), Color.FromRgb(0x0E, 0x0E, 0x10)) { GradientOrigin = new Point(.35, .3) }
            }, C - 7.5, C - 7.5);
        }

        TextBlock[] AddOdometer(int blackWheels, double wheelWidth, double whiteWidth)
        {
            var wheels = new TextBlock[blackWheels + 1];
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            for (int i = 0; i <= blackWheels; i++)
            {
                bool white = i == blackWheels;
                wheels[i] = new TextBlock
                {
                    FontFamily = new FontFamily("Arial"), FontSize = 12.5, Foreground = white ? Brushes.Black : Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                };
                row.Children.Add(new Border
                {
                    Width = white ? whiteWidth : wheelWidth, Height = 15, Child = wheels[i], Margin = new Thickness(i == 0 ? 0 : .8, 0, 0, 0),
                    Background = white ? Brushes.White : new SolidColorBrush(Color.FromRgb(0x10, 0x10, 0x12))
                });
            }
            double width = blackWheels * (wheelWidth + .8) + whiteWidth + 1.6;
            Place(new Border { Child = row, BorderBrush = Brushes.Black, BorderThickness = new Thickness(.8), Background = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x58)) }, C - width / 2, C - 51);
            return wheels;
        }

        TextBlock AddText(double top)
        {
            var text = new TextBlock
            {
                HorizontalAlignment = HorizontalAlignment.Center, FontFamily = new FontFamily("Arial"), FontSize = 9, FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x16))
            };
            Place(new Border { Width = 100, Child = text }, C - 50, top);
            return text;
        }

        public void Show(Reading now)
        {
            Swing(ClassicFace.Angle(now.Position ?? -3), needleTurn, shadowTurn);
            int black = wheels.Length - 1;
            string digits = tenths ? Digits(now.Figure * 10, '0', black + 1) : Digits(now.Figure, '0', black) + "%";
            for (int i = 0; i <= black; i++) wheels[i].Text = digits[i].ToString();
            line1.Text = now.Line1;
            line2.Text = now.Line2;
        }
    }

    // Puts a drawn style on show.
    public class DrawnInstrument : Border, IInstrument
    {
        readonly DrawnGauge gauge;

        public DrawnInstrument(DrawnGauge gauge)
        {
            this.gauge = gauge;
            Child = gauge;
            Height = gauge.Height;
        }

        public void Show(Reading now) { gauge.Show(now.Position, now.Figure, (now.Line1 + "  " + now.Line2).Trim()); }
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

    // --------------------------------------------------------------- deck

    // One kind of gauge: its name in the settings, its name in the menu, and its dial.
    public class GaugeKind
    {
        public string Key, Name;
        public Func<bool, DialScale> Scale;          // true: a dial with room for more numbers
        public Func<Reading> Measure;
        public bool HasInterface;                    // measures a network interface that can be chosen
    }

    // Takes the readings once a second, hands them to the gauges on show, and remembers the settings.
    public class Deck
    {
        const string UsageTitle = "Claude usage gauges";

        public readonly Settings Settings = Settings.Load();
        public readonly GaugeKind[] Kinds;
        public bool DesktopShown { get; private set; }

        readonly List<GaugeWindow> windows = new List<GaugeWindow>();
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        readonly ProcessorMeter processorMeter = new ProcessorMeter();
        readonly NetworkMeter networkMeter = new NetworkMeter();
        readonly double[] demo;          // fixed processor %, memory %, download and upload; null for the real readings
        Native.WinEventProc hookProc;    // kept in a field so it is not garbage collected

        public Deck(double[] demo)
        {
            this.demo = demo;
            Kinds = new[]
            {
                new GaugeKind { Key = "processor", Name = "Processor", Measure = Processor, Scale = d => DialScale.Percent("PROCESSOR", d ? 10 : 20) },
                new GaugeKind { Key = "memory", Name = "Memory", Measure = Memory, Scale = d => DialScale.Percent("MEMORY", d ? 10 : 20) },
                new GaugeKind { Key = "network", Name = "Network", Measure = Network, Scale = DialScale.Network, HasInterface = true }
            };
        }

        public void Start()
        {
            // If every gauge was closed last time, starting the program again brings them all back.
            if (!Array.Exists(Kinds, k => Settings.For(k.Key).Shown))
                foreach (var kind in Kinds) Settings.For(kind.Key).Shown = true;

            Guid saved;
            if (Guid.TryParse(Settings.For("network").Interface, out saved)) networkMeter.Chosen = saved;

            hookProc = OnForegroundChanged;
            IntPtr hook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, hookProc, 0, 0, 0);
            Application.Current.Exit += delegate
            {
                if (hook != IntPtr.Zero) Native.UnhookWinEvent(hook);
                Settings.Save();
            };

            foreach (var kind in Kinds)
                if (Settings.For(kind.Key).Shown) Open(kind);
            timer.Tick += delegate { foreach (var window in windows) window.Show(window.Kind.Measure()); };
            timer.Start();
        }

        void Open(GaugeKind kind)
        {
            var window = new GaugeWindow(this, kind);
            windows.Add(window);
            window.Show();
            window.Show(kind.Measure());
        }

        // Shows or closes one gauge. Closing the last one ends the program.
        public void SetShown(GaugeKind kind, bool shown)
        {
            Settings.For(kind.Key).Shown = shown;
            Settings.Save();
            GaugeWindow window = windows.Find(w => w.Kind == kind);
            if (shown && window == null) Open(kind);
            else if (!shown && window != null)
            {
                windows.Remove(window);
                window.Close();
            }
        }

        // Null: automatic.
        public Guid? ChosenInterface
        {
            get { return networkMeter.Chosen; }
            set
            {
                networkMeter.Chosen = value;
                Settings.For("network").Interface = value.HasValue ? value.Value.ToString("B") : "";
                Settings.Save();
            }
        }

        // ---- readings

        Reading Processor()
        {
            double? busy = demo != null ? demo[0] : processorMeter.Sample();
            if (!busy.HasValue) return new Reading { Line1 = "READING" };
            double average = demo != null ? demo[0] : processorMeter.Average;
            return new Reading
            {
                Position = busy, Figure = busy,
                Line1 = "1 MIN AVG " + Math.Round(average, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture) + "%"
            };
        }

        Reading Memory()
        {
            MemoryState state = demo != null ? new MemoryState { TotalGB = 32, UsedGB = .32 * demo[1] } : MemoryState.Sample();
            if (state == null) return new Reading { Line1 = "NO READING" };
            return new Reading
            {
                Position = state.Percent, Figure = state.Percent,
                Line1 = state.UsedGB.ToString("0.0", CultureInfo.InvariantCulture) + " OF " + state.TotalGB.ToString("0.0", CultureInfo.InvariantCulture) + " GB"
            };
        }

        Reading Network()
        {
            Traffic now = demo != null ? new Traffic { Down = demo[2], Up = demo[3] } : networkMeter.Sample();
            double? speed = now.Total;
            if (!speed.HasValue) return new Reading { Line1 = now.Note };
            return new Reading
            {
                Position = Traffic.Position(speed.Value), Figure = speed,
                Line1 = "DOWN " + Traffic.Text(now.Down.Value), Line2 = "UP " + Traffic.Text(now.Up.Value)
            };
        }

        // ---- the desktop around the gauges

        // A free place for a gauge that has none yet: down the right-hand side, where the Windows 7
        // gadgets lived, then in the next column. The Claude usage gauges are left clear too.
        public Point FreePlace(GaugeWindow forWindow)
        {
            var taken = new List<Rect>();
            foreach (var window in windows)
                if (window != forWindow) taken.Add(new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight));
            IntPtr usage = Native.FindWindow(null, UsageTitle);
            Native.RECT r;
            if (usage != IntPtr.Zero && Native.GetWindowRect(usage, out r))
            {
                Matrix toUnits = PresentationSource.FromVisual(forWindow).CompositionTarget.TransformFromDevice;
                taken.Add(new Rect(toUnits.Transform(new Point(r.left, r.top)), toUnits.Transform(new Point(r.right, r.bottom))));
            }

            Rect area = SystemParameters.WorkArea;
            double width = forWindow.ActualWidth, height = forWindow.ActualHeight;
            var first = new Point(area.Right - width - 16, area.Top + 16);
            for (double x = first.X; x >= area.Left; x -= width + 8)
            {
                double y = first.Y;
                while (y + height <= area.Bottom)
                {
                    // One unit smaller, so that gauges that only touch do not count as overlapping.
                    var spot = new Rect(x + .5, y + .5, width - 1, height - 1);
                    int hit = taken.FindIndex(t => t.IntersectsWith(spot));
                    if (hit < 0) return new Point(x, y);
                    y = taken[hit].Bottom;
                }
            }
            return first;
        }

        // "Show desktop" (Win+D) lifts the desktop over ordinary windows. Rise above it until another app is used.
        void OnForegroundChanged(IntPtr hookHandle, uint evt, IntPtr window, int obj, int child, uint thread, uint time)
        {
            if (window == IntPtr.Zero) return;
            var name = new StringBuilder(64);
            Native.GetClassName(window, name, name.Capacity);
            string cls = name.ToString();
            // Clicking a gauge, one of these or a Claude usage gauge, does not count as using another app.
            if (cls.StartsWith("HwndWrapper[AnalogPerformance", StringComparison.Ordinal) ||
                cls.StartsWith("HwndWrapper[AnalogUsage", StringComparison.Ordinal)) return;
            bool shown = cls == "WorkerW" || cls == "Progman";
            if (shown == DesktopShown) return;
            DesktopShown = shown;
            foreach (var gauge in windows) gauge.ApplyLayer();
        }
    }

    // -------------------------------------------------------------- window

    // One gauge on the desktop.
    public class GaugeWindow : Window
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        // Saved name, menu name. The drawn styles follow these in the menu.
        static readonly string[,] Styles = { { "ivory", "Ivory instrument" }, { "classic", "White classic" } };

        public readonly GaugeKind Kind;
        readonly Deck deck;
        readonly GaugeSettings settings;
        readonly Border dial = new Border();
        readonly Grid stage = new Grid();
        readonly FrameworkElement grip = BuildGrip();
        readonly ScaleTransform zoom = new ScaleTransform(1, 1);
        IInstrument instrument;
        Reading latest = new Reading { Line1 = "READING" };
        IntPtr handle;

        public GaugeWindow(Deck deck, GaugeKind kind)
        {
            this.deck = deck;
            Kind = kind;
            settings = deck.Settings.For(kind.Key);
            Title = kind.Name + " gauge";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            SizeToContent = SizeToContent.WidthAndHeight;
            UseLayoutRounding = true;

            stage.Children.Add(dial);
            stage.Children.Add(grip);
            WireResizing();
            BuildDial();
            // The strip below leaves room for the shadow.
            Content = new Border { Child = stage, Padding = new Thickness(0, 0, 0, 8), LayoutTransform = zoom };
            SetScale(settings.Scale);
            ContextMenu = BuildMenu();

            MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
            {
                if (e.ButtonState != MouseButtonState.Pressed) return;
                DragMove();
                SavePosition();
            };
            SourceInitialized += OnSourceReady;
            Loaded += delegate { PlaceOnScreen(); };
        }

        public void Show(Reading now)
        {
            latest = now;
            instrument.Show(now);
        }

        void BuildDial()
        {
            DrawnGauge drawn = DrawnGauge.Create(settings.Style, Kind.Scale(false));
            if (drawn != null) instrument = new DrawnInstrument(drawn);
            else if (settings.Style == "ivory") instrument = new IvoryGauge(Kind.Scale(false));
            else instrument = new ClassicGauge(Kind.Scale(true));
            var face = (FrameworkElement)instrument;
            dial.Child = face;

            // The grip sits on the rim at the lower right.
            double inset = face.Height * 0.1464 - grip.Width / 2;
            grip.Margin = new Thickness(0, 0, inset, inset);
            instrument.Show(latest);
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
            settings.Scale = zoom.ScaleX = zoom.ScaleY = GaugeSettings.ClampScale(scale);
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
                deck.Settings.Save();
                if (!stage.IsMouseOver) grip.Opacity = 0;
            };
            stage.MouseWheel += delegate(object sender, MouseWheelEventArgs e)
            {
                // Asked from Windows directly, because the widget usually does not have the keyboard focus.
                if (Native.GetAsyncKeyState(Native.VK_CONTROL) >= 0) return;
                SetScale(settings.Scale * (e.Delta > 0 ? 1.05 : 1 / 1.05));
                deck.Settings.Save();
            };
        }

        // How far the mouse is from the window's top left corner, along the diagonal, in screen pixels.
        double Reach(Point corner, MouseEventArgs e)
        {
            Point at = PointToScreen(e.GetPosition(this));
            return (at.X - corner.X) + (at.Y - corner.Y);
        }

        // ---- menu

        ContextMenu BuildMenu()
        {
            var menu = new ContextMenu();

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
                    deck.Settings.Save();
                    BuildDial();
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
                    deck.Settings.Save();
                });
                choice.Tag = scale;
                size.Items.Add(choice);
            }
            menu.Items.Add(size);

            var interfaces = new MenuItem { Header = "Interface" };
            if (Kind.HasInterface) menu.Items.Add(interfaces);

            var onTop = Item("Keep above other windows", delegate
            {
                settings.OnTop = !settings.OnTop;
                deck.Settings.Save();
                ApplyLayer();
            });
            menu.Items.Add(onTop);
            menu.Items.Add(Item("Close this gauge", delegate { deck.SetShown(Kind, false); }));
            menu.Items.Add(new Separator());

            var gauges = new MenuItem { Header = "Gauges" };
            foreach (GaugeKind each in deck.Kinds)
            {
                GaugeKind kind = each;
                var choice = Item(kind.Name, delegate { deck.SetShown(kind, !deck.Settings.For(kind.Key).Shown); });
                choice.Tag = kind;
                gauges.Items.Add(choice);
            }
            menu.Items.Add(gauges);
            menu.Items.Add(Item("Open Task Manager", OpenTaskManager));
            var startup = Item("Start with Windows", delegate { SetStartup(!StartsWithWindows()); });
            menu.Items.Add(startup);
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Exit all gauges", delegate { Application.Current.Shutdown(); }));

            menu.Opened += delegate
            {
                if (Kind.HasInterface) ListInterfaces(interfaces);
                onTop.IsChecked = settings.OnTop;
                startup.IsChecked = StartsWithWindows();
                foreach (MenuItem choice in style.Items) choice.IsChecked = (string)choice.Tag == settings.Style;
                foreach (MenuItem choice in size.Items) choice.IsChecked = Math.Abs((double)choice.Tag - settings.Scale) < .001;
                foreach (MenuItem choice in gauges.Items) choice.IsChecked = deck.Settings.For(((GaugeKind)choice.Tag).Key).Shown;
            };
            return menu;
        }

        // Filled each time the menu opens, because interfaces come and go.
        void ListInterfaces(MenuItem list)
        {
            List<InterfaceInfo> all = InterfaceInfo.List();
            Guid? chosen = deck.ChosenInterface, automatic = InterfaceInfo.Automatic();
            InterfaceInfo now = all.Find(i => i.Id == automatic);

            list.Items.Clear();
            var auto = Item("Automatic" + (now != null ? " (now " + Plain(now.Name) + ")" : ""), delegate { deck.ChosenInterface = null; });
            auto.IsChecked = !chosen.HasValue;
            list.Items.Add(auto);
            list.Items.Add(new Separator());
            foreach (InterfaceInfo each in all)
            {
                Guid id = each.Id;
                var choice = Item(Plain(each.Name) + (each.Connected ? "" : " (not connected)"), delegate { deck.ChosenInterface = id; });
                choice.IsChecked = chosen == id;
                list.Items.Add(choice);
            }
            if (chosen.HasValue && !all.Exists(i => i.Id == chosen))
                list.Items.Add(new MenuItem { Header = "Chosen interface (not present)", IsChecked = true, IsEnabled = false });
        }

        // A menu would take a single underscore as a keyboard shortcut mark.
        static string Plain(string name) { return name.Replace("_", "__"); }

        static MenuItem Item(string text, Action action)
        {
            var item = new MenuItem { Header = text };
            item.Click += delegate { action(); };
            return item;
        }

        static void OpenTaskManager()
        {
            string path = Path.Combine(Environment.SystemDirectory, "taskmgr.exe");
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (System.ComponentModel.Win32Exception) { }     // the permission prompt was declined
        }

        static bool StartsWithWindows()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                return key != null && key.GetValue("AnalogPerformance") != null;
        }

        static void SetStartup(bool on)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) key.SetValue("AnalogPerformance", "\"" + System.Reflection.Assembly.GetExecutingAssembly().Location + "\"");
                else key.DeleteValue("AnalogPerformance", false);
            }
        }

        // ---- position and layer

        void PlaceOnScreen()
        {
            bool placed = !double.IsNaN(settings.Left) && !double.IsNaN(settings.Top);
            Point at = placed ? new Point(settings.Left, settings.Top) : deck.FreePlace(this);
            double minX = SystemParameters.VirtualScreenLeft, minY = SystemParameters.VirtualScreenTop;
            Left = Math.Max(minX, Math.Min(at.X, minX + SystemParameters.VirtualScreenWidth - ActualWidth));
            Top = Math.Max(minY, Math.Min(at.Y, minY + SystemParameters.VirtualScreenHeight - ActualHeight));
            if (!placed) SavePosition();
        }

        void SavePosition()
        {
            settings.Left = Left;
            settings.Top = Top;
            deck.Settings.Save();
        }

        void OnSourceReady(object sender, EventArgs e)
        {
            handle = new WindowInteropHelper(this).Handle;
            // A tool window stays out of Alt+Tab.
            Native.SetWindowLong(handle, Native.GWL_EXSTYLE, Native.GetWindowLong(handle, Native.GWL_EXSTYLE) | Native.WS_EX_TOOLWINDOW);
            HwndSource.FromHwnd(handle).AddHook(OnMessage);
            ApplyLayer();
        }

        bool Raised { get { return settings.OnTop || deck.DesktopShown; } }

        public void ApplyLayer()
        {
            const uint flags = Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE;
            if (Raised) Native.SetWindowPos(handle, Native.HWND_TOPMOST, 0, 0, 0, 0, flags);
            else
            {
                Native.SetWindowPos(handle, Native.HWND_NOTOPMOST, 0, 0, 0, 0, flags);
                Native.SetWindowPos(handle, Native.HWND_BOTTOM, 0, 0, 0, 0, flags);
            }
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

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int left, top, right, bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }

        // A FILETIME is two 32-bit halves, low one first, which is how a long is stored.
        [DllImport("kernel32.dll")] public static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        [DllImport("kernel32.dll")] public static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);

        // Only the parts used here, at their places in the full 1352-byte structure.
        [StructLayout(LayoutKind.Explicit, Size = 1352)]
        public struct MIB_IF_ROW2
        {
            public const int AliasOffset = 28;               // the name, as zero-terminated UTF-16
            public const byte FilterInterface = 2;           // in Flags: a filter driver, not an interface of its own

            [FieldOffset(0)] public ulong InterfaceLuid;
            [FieldOffset(8)] public int InterfaceIndex;
            [FieldOffset(12)] public Guid InterfaceGuid;
            [FieldOffset(1128)] public uint Type;
            [FieldOffset(1152)] public byte Flags;
            [FieldOffset(1156)] public int OperStatus;
            [FieldOffset(1208)] public ulong InOctets;       // bytes received
            [FieldOffset(1280)] public ulong OutOctets;      // bytes sent
        }

        [DllImport("iphlpapi.dll")] public static extern int GetBestInterface(uint address, out int index);
        [DllImport("iphlpapi.dll")] public static extern int GetIfEntry2(ref MIB_IF_ROW2 row);
        [DllImport("iphlpapi.dll")] public static extern int GetIfTable2(out IntPtr table);
        [DllImport("iphlpapi.dll")] public static extern void FreeMibTable(IntPtr table);
        [DllImport("iphlpapi.dll")] public static extern int ConvertInterfaceGuidToLuid(ref Guid id, out ulong luid);

        public delegate void WinEventProc(IntPtr hook, uint evt, IntPtr window, int obj, int child, uint thread, uint time);

        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr hwnd, int index, int value);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint process, uint thread, uint flags);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr hook);
    }

    public static class Program
    {
        // AnalogPerformance.exe                          normal use
        // AnalogPerformance.exe --demo 37 62 48 3.5    fixed readings, to try the look:
        // processor %, memory %, download and upload in Mbit/s
        [STAThread]
        public static void Main(string[] args)
        {
            double[] demo = null;
            if (args.Length == 5 && args[0] == "--demo")
            {
                demo = new double[4];
                for (int i = 0; i < 4; i++)
                {
                    double value;
                    if (!double.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out value)) { demo = null; break; }
                    demo[i] = Math.Max(0, Math.Min(i < 2 ? 100 : 1000, value));
                }
            }

            bool first;
            using (new Mutex(true, "AnalogPerformance.SingleInstance", out first))
            {
                if (!first) return;
                var app = new Application();
                app.Startup += delegate { new Deck(demo).Start(); };
                app.Run();
            }
        }
    }
}
