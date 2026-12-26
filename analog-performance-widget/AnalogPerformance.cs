// Analogue processor, memory and network gauges for the Windows 11 desktop.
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

    // Traffic on the network adapter that Windows uses to reach the internet, in megabits a second.
    public class NetworkMeter
    {
        readonly Stopwatch clock = Stopwatch.StartNew();
        int adapterIndex = -1;
        long lastIn, lastOut;
        double lastSeconds;
        bool primed;

        // Never null. Down and Up are empty when there is nothing to show, and Note says why.
        public Traffic Sample()
        {
            // This only looks up the route to a public address. Nothing is sent to it.
            int index;
            if (Native.GetBestInterface(0x01010101, out index) != 0) return Forget("NOT CONNECTED");
            if (index != adapterIndex) Forget("");       // changed from cable to Wi-Fi, for example
            adapterIndex = index;

            var row = new Native.MIB_IF_ROW2 { InterfaceIndex = index };
            if (Native.GetIfEntry2(ref row) != 0) return Forget("NO READING");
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

        Traffic Forget(string note)
        {
            adapterIndex = -1;
            primed = false;
            return new Traffic { Note = note };
        }
    }

    // ------------------------------------------------------------ settings

    public class Settings
    {
        public const double MinScale = 0.5, MaxScale = 2.5;
        public double Left = double.NaN, Top = double.NaN, Scale = 1.0;
        public bool OnTop;
        public string Style = "classic";

        public static readonly string Folder =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AnalogPerformance");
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
                    "style=" + Style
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
            var scale = new DialScale { Label = "NETWORK", Unit = "MBIT/S" };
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

    // A style of widget. To add one, implement this and list it in WidgetWindow.
    public interface IInstrument
    {
        void Show(Reading processor, Reading memory, Traffic network);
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
            // for changes too small to see, and is drawn at 30 frames a second to go easy on the
            // processor it is measuring.
            if (Math.Abs(angle - (double)turns[0].GetValue(TargetProperty)) < 1) return;
            foreach (var turn in turns) turn.SetValue(TargetProperty, angle);
            var swing = new DoubleAnimation(angle, TimeSpan.FromSeconds(.7))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Timeline.SetDesiredFrameRate(swing, 30);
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

    // ---- style 1: three gauges with an ivory dial, nickel rim and red zone

    public class IvorySet : StackPanel, IInstrument
    {
        readonly IvoryGauge processor = new IvoryGauge(DialScale.Percent("PROCESSOR", 20), 3),
            memory = new IvoryGauge(DialScale.Percent("MEMORY", 20), 3),
            network = new IvoryGauge(DialScale.Network(false), 4);

        public IvorySet()
        {
            Orientation = Orientation.Horizontal;
            Children.Add(processor);
            Children.Add(memory);
            Children.Add(network);
        }

        public void Show(Reading processorNow, Reading memoryNow, Traffic networkNow)
        {
            processor.Show(processorNow.Percent, processorNow.Percent, processorNow.Note);
            memory.Show(memoryNow.Percent, memoryNow.Percent, memoryNow.Note);
            double? speed = networkNow.Total;
            network.Show(speed.HasValue ? Traffic.Position(speed.Value) : (double?)null, speed,
                speed.HasValue ? "DOWN " + Traffic.Text(networkNow.Down.Value) + "  UP " + Traffic.Text(networkNow.Up.Value) : networkNow.Note);
        }
    }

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

    public class IvoryGauge : Gauge
    {
        readonly RotateTransform needleTurn = new RotateTransform(GaugeFace.Angle(-3));
        readonly RotateTransform shadowTurn = new RotateTransform(GaugeFace.Angle(-3));
        // Slim pointer with a round counterweight behind the hub.
        const string NeedleShape = "M 119.2,35 L 120.8,35 L 123.6,120 L 122.4,142 A 5.5,5.5 0 1 1 117.6,142 L 116.4,120 Z";
        readonly TextBlock[] drums;
        readonly TextBlock caption;

        public IvoryGauge(DialScale scale, int digits)
        {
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

        // Where the needle points (0 to 100, or null to park it), the figure on the drums, and the line below them.
        public void Show(double? position, double? figure, string note)
        {
            Swing(GaugeFace.Angle(position ?? -3), needleTurn, shadowTurn);
            string digits = Digits(figure, ' ', drums.Length);
            for (int i = 0; i < drums.Length; i++) drums[i].Text = digits[i].ToString();
            caption.Text = note;
        }
    }

    // ---- style 2: two white classic-car gauges. The first is two in one: its big dial
    //      and odometer show the processor, its small half-dial shows memory. The second
    //      shows the network

    public class ClassicPair : StackPanel, IInstrument
    {
        readonly ClassicGauge computer = new ClassicGauge();
        readonly ClassicNetworkGauge network = new ClassicNetworkGauge();

        public ClassicPair()
        {
            Orientation = Orientation.Horizontal;
            LayoutTransform = new ScaleTransform(1.4, 1.4);      // drawn larger, because the lettering is finer
            Children.Add(computer);
            Children.Add(network);
        }

        public void Show(Reading processor, Reading memory, Traffic traffic)
        {
            computer.Show(processor, memory);
            network.Show(traffic);
        }
    }

    public class ClassicFace : FrameworkElement
    {
        public const double Size = 240, C = Size / 2, SmallY = C + 61;
        static readonly FontFamily Lettering = new FontFamily("Arial");
        static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x16));

        readonly DialScale scale;
        readonly bool smallDial;

        public ClassicFace(DialScale scale, bool smallDial) { this.scale = scale; this.smallDial = smallDial; Width = Height = Size; }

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
            foreach (var mark in scale.Marks)
            {
                double a = Angle(mark.At);
                if (mark.Major) Line(dc, C, a, 58.6, 77.4, 1.2);
                else Line(dc, C, a, 59, 62, 1.6);
                if (mark.Text != null) Text(dc, mark.Text, 11.5, FontWeights.Normal, At(C, a, 85.5), a);
            }

            Text(dc, scale.Label, 11, FontWeights.Normal, new Point(C, C - 28.5), 0);

            // Stop pin beside the zero mark.
            dc.DrawEllipse(Ink, null, At(C, -128, 51), 2.4, 2.4);
            if (!smallDial) return;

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
            Text(dc, "MEMORY", 7.5, FontWeights.Normal, new Point(C, SmallY - 12), 0);
        }
    }

    // The parts both white gauges have: face, odometer, main needle and small print.
    public abstract class ClassicBase : Gauge
    {
        protected const double C = ClassicFace.C;
        // Fine tip, broad flat tail. The tail is short so that it does not hide the small print at low readings.
        const string MainShape = "M 119.4,46 L 120.6,46 L 124,120 L 125.2,138 L 114.8,138 L 116,120 Z";
        protected static readonly Brush Black = new SolidColorBrush(Color.FromRgb(0x12, 0x12, 0x14));

        readonly RotateTransform mainTurn = new RotateTransform(ClassicFace.Angle(-3)), mainShadow = new RotateTransform(ClassicFace.Angle(-3));

        protected ClassicBase(DialScale scale, bool smallDial)
        {
            Width = Height = ClassicFace.Size;
            Children.Add(new ClassicFace(scale, smallDial)
            {
                Effect = new DropShadowEffect { BlurRadius = 9, ShadowDepth = 3, Opacity = .5, Direction = 290 },
                CacheMode = new BitmapCache(3.5)
            });
        }

        // Black wheels, then a white one. Returns the text on each, the white one last.
        protected TextBlock[] AddOdometer(int blackWheels, double wheelWidth, double whiteWidth)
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

        protected void AddMainNeedle()
        {
            Children.Add(Needle(MainShape, mainShadow, C, C, new SolidColorBrush(Color.FromArgb(0x38, 0, 0, 0)), 2, 3));
            Children.Add(Needle(MainShape, mainTurn, C, C, Black, 0, 0));
            Place(Hub(15), C - 7.5, C - 7.5);
        }

        protected void Point(double? position) { Swing(ClassicFace.Angle(position ?? -3), mainTurn, mainShadow); }

        protected TextBlock AddText(double size, FontWeight weight, double top)
        {
            var text = new TextBlock
            {
                HorizontalAlignment = HorizontalAlignment.Center, FontFamily = new FontFamily("Arial"), FontSize = size, FontWeight = weight,
                Foreground = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x16))
            };
            Place(new Border { Width = 100, Child = text }, C - 50, top);
            return text;
        }

        protected static UIElement Hub(double size)
        {
            return new System.Windows.Shapes.Ellipse
            {
                Width = size, Height = size,
                Fill = new RadialGradientBrush(Color.FromRgb(0x6C, 0x6E, 0x72), Color.FromRgb(0x0E, 0x0E, 0x10)) { GradientOrigin = new Point(.35, .3) }
            };
        }
    }

    public class ClassicGauge : ClassicBase
    {
        const double Y = ClassicFace.SmallY;
        const string SmallShape = "M 119.6,149 L 120.4,149 L 121.8,181 L 122.2,189 L 117.8,189 L 118.2,181 Z";

        readonly RotateTransform smallTurn = new RotateTransform(ClassicFace.SmallAngle(-3));
        readonly TextBlock[] wheels;
        readonly TextBlock processorNote, memoryPercent, memoryNote;

        public ClassicGauge() : base(DialScale.Percent("PROCESSOR", 10), true)
        {
            wheels = AddOdometer(3, 11, 14);
            wheels[3].Text = "%";
            processorNote = AddText(7.5, FontWeights.Normal, C - 23);
            memoryPercent = AddText(9, FontWeights.Bold, Y + 8);
            memoryNote = AddText(7.5, FontWeights.Normal, Y + 18);

            Children.Add(Needle(SmallShape, smallTurn, C, Y, Black, 0, 0));
            Place(Hub(9), C - 4.5, Y - 4.5);
            AddMainNeedle();
        }

        public void Show(Reading processor, Reading memory)
        {
            Point(processor.Percent);
            Swing(ClassicFace.SmallAngle(memory.Percent ?? -3), smallTurn);
            string digits = Digits(processor.Percent, '0', 3);
            for (int i = 0; i < 3; i++) wheels[i].Text = digits[i].ToString();
            processorNote.Text = processor.Note;
            memoryPercent.Text = memory.Percent.HasValue ? Digits(memory.Percent, ' ', 3).Trim() + "%" : "";
            memoryNote.Text = memory.Note;
        }
    }

    public class ClassicNetworkGauge : ClassicBase
    {
        readonly TextBlock[] wheels;
        readonly TextBlock down, up;

        public ClassicNetworkGauge() : base(DialScale.Network(true), false)
        {
            wheels = AddOdometer(4, 10, 10);         // the white wheel shows tenths, as on a real odometer
            AddText(7.5, FontWeights.Normal, C - 23).Text = "MBIT/S";
            down = AddText(9, FontWeights.Bold, C + 34);
            up = AddText(9, FontWeights.Bold, C + 46);
            AddMainNeedle();
        }

        public void Show(Traffic now)
        {
            double? speed = now.Total;
            Point(speed.HasValue ? Traffic.Position(speed.Value) : (double?)null);
            string digits = Digits(speed * 10, '0', 5);
            for (int i = 0; i < 5; i++) wheels[i].Text = digits[i].ToString();
            down.Text = speed.HasValue ? "DOWN " + Traffic.Text(now.Down.Value) : now.Note;
            up.Text = speed.HasValue ? "UP " + Traffic.Text(now.Up.Value) : "";
        }
    }

    // -------------------------------------------------------------- window

    public class WidgetWindow : Window
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        readonly Settings settings = Settings.Load();
        // Saved name, menu name.
        static readonly string[,] Styles = { { "ivory", "Ivory instrument" }, { "classic", "White classic" } };
        readonly Border dials = new Border { HorizontalAlignment = HorizontalAlignment.Center };
        readonly Grid stage = new Grid { HorizontalAlignment = HorizontalAlignment.Center };
        readonly FrameworkElement grip = BuildGrip();
        IInstrument instrument;
        readonly ScaleTransform zoom = new ScaleTransform(1, 1);
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        readonly ProcessorMeter processorMeter = new ProcessorMeter();
        readonly NetworkMeter networkMeter = new NetworkMeter();
        readonly double[] demo;          // fixed processor %, memory %, download and upload; null for the real readings

        Reading processor = new Reading { Note = "READING" }, memory = new Reading { Note = "READING" };
        Traffic network = new Traffic { Note = "READING" };
        IntPtr handle, hook;
        Native.WinEventProc hookProc;    // kept in a field so it is not garbage collected
        bool desktopShown;

        public WidgetWindow(double[] demo)
        {
            this.demo = demo;
            Title = "PC performance gauges";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            SizeToContent = SizeToContent.WidthAndHeight;
            UseLayoutRounding = true;

            stage.Children.Add(dials);
            stage.Children.Add(grip);
            WireResizing();
            BuildDials();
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
            Loaded += delegate
            {
                PlaceOnScreen();
                timer.Tick += delegate { Measure(); };
                timer.Start();
                Measure();
            };
            Closed += delegate
            {
                if (hook != IntPtr.Zero) Native.UnhookWinEvent(hook);
                settings.Save();
            };
        }

        void BuildDials()
        {
            if (settings.Style == "classic") instrument = new ClassicPair();
            else instrument = new IvorySet();
            var dial = (FrameworkElement)instrument;
            dials.Child = dial;

            // The grip sits on the rim at the lower right of the (rightmost) round gauge.
            dials.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double inset = dials.DesiredSize.Height * 0.1464 - grip.Width / 2;
            grip.Margin = new Thickness(0, 0, inset, inset);
            instrument.Show(processor, memory, network);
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

        // ---- readings

        void Measure()
        {
            double? busy = demo != null ? demo[0] : processorMeter.Sample();
            if (busy.HasValue)
                processor = new Reading { Percent = busy, Note = "1 MIN AVG " + Whole(demo != null ? demo[0] : processorMeter.Average) + "%" };
            else if (processor.Percent.HasValue)
                processor = new Reading { Note = "NO READING" };

            MemoryState state = demo != null ? new MemoryState { TotalGB = 32, UsedGB = .32 * demo[1] } : MemoryState.Sample();
            memory = state == null
                ? new Reading { Note = "NO READING" }
                : new Reading { Percent = state.Percent, Note = OneDecimal(state.UsedGB) + " OF " + OneDecimal(state.TotalGB) + " GB" };

            network = demo != null ? new Traffic { Down = demo[2], Up = demo[3] } : networkMeter.Sample();

            instrument.Show(processor, memory, network);
        }

        static string Whole(double value) { return Math.Round(value, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture); }

        static string OneDecimal(double value) { return value.ToString("0.0", CultureInfo.InvariantCulture); }

        // ---- menu

        ContextMenu BuildMenu()
        {
            var menu = new ContextMenu();
            menu.Items.Add(Item("Open Task Manager", OpenTaskManager));
            menu.Items.Add(new Separator());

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
            double left = settings.Left, top = settings.Top;
            if (double.IsNaN(left) || double.IsNaN(top))
            {
                // Top right, where the Windows 7 gadgets lived.
                left = SystemParameters.WorkArea.Right - ActualWidth - 16;
                top = SystemParameters.WorkArea.Top + 16;
                StepAside(ref left, ref top);
            }
            double minX = SystemParameters.VirtualScreenLeft, minY = SystemParameters.VirtualScreenTop;
            Left = Math.Max(minX, Math.Min(left, minX + SystemParameters.VirtualScreenWidth - ActualWidth));
            Top = Math.Max(minY, Math.Min(top, minY + SystemParameters.VirtualScreenHeight - ActualHeight));
            // Kept from the first run on, so that the start-up order of the two widgets does not matter.
            if (double.IsNaN(settings.Left) || double.IsNaN(settings.Top)) SavePosition();
        }

        // On first use, do not land on top of the Claude usage gauges: go below them, or beside them if there is no room.
        void StepAside(ref double left, ref double top)
        {
            IntPtr other = Native.FindWindow(null, "Claude usage gauges");
            Native.RECT r;
            if (other == IntPtr.Zero || !Native.GetWindowRect(other, out r)) return;
            Matrix toUnits = PresentationSource.FromVisual(this).CompositionTarget.TransformFromDevice;
            var taken = new Rect(toUnits.Transform(new Point(r.left, r.top)), toUnits.Transform(new Point(r.right, r.bottom)));
            if (!taken.IntersectsWith(new Rect(left, top, ActualWidth, ActualHeight))) return;
            if (taken.Bottom + ActualHeight <= SystemParameters.WorkArea.Bottom) top = taken.Bottom;
            else left = taken.Left - ActualWidth - 8;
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
            [FieldOffset(8)] public int InterfaceIndex;
            [FieldOffset(1208)] public ulong InOctets;       // bytes received
            [FieldOffset(1280)] public ulong OutOctets;      // bytes sent
        }

        [DllImport("iphlpapi.dll")] public static extern int GetBestInterface(uint address, out int index);
        [DllImport("iphlpapi.dll")] public static extern int GetIfEntry2(ref MIB_IF_ROW2 row);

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
                new Application().Run(new WidgetWindow(demo));
            }
        }
    }
}
