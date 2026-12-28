// Shimeji characters for the Windows 11 desktop: they walk, climb, sit on windows and can be picked up and thrown.
// One file, C# 5, WPF. install.cmd builds it with the compiler that ships with Windows.
//
// Characters
//     "Tick" is drawn by this program. Others come from character packs in the usual Shimeji layout:
//     img/<Name>/shime1.png to shime46.png, with an optional actions.xml. Packs are copied to
//     %LOCALAPPDATA%\DesktopShimeji\characters. Only pictures and actions.xml are taken from a pack,
//     never programs, and the scripts inside actions.xml are not run.
//
// Which picture belongs to which movement, and for how long it shows, follows the standard
// configuration of Shimeji and Shimeji-ee, so that existing packs fit:
//     https://github.com/gil/shimeji-ee/blob/master/conf/actions.xml
//
// Talking
//     A character can be linked to an AI provider. Click it to talk. What is sent goes only to
//     that provider: its name, what you wrote about it, and the talk itself. The user's own key is kept in
//     Windows Credential Manager, never in a file. The unprompted lines are built in and cost nothing,
//     unless "Let the AI make remarks" is switched on. That is off at first and has a limit for each day.
//     Claude:  https://platform.claude.com/docs/en/api/messages
//     ChatGPT: https://developers.openai.com/api/docs/guides/migrate-to-responses
//     Gemini:  https://ai.google.dev/api/generate-content
//     Ollama:  https://docs.ollama.com/api/chat   (runs on this PC, nothing leaves it)
//
// Stories and reactions
//     Now and then a character plays a small scene with props, and it reacts to what happens on the PC. For that
//     the program looks at: how long nobody touched the PC, how busy it is, battery, removable drives, whether there
//     is internet, how loud the sound is, how many things are in the recycle bin, and that something new is in
//     Downloads (not what), that a notification popped up (not what it says) and that a program does not respond
//     (not which one; it is left alone). None of it is kept or sent, also not to the AI. It can be switched off.
//
// Naughty mode is off until it is switched on. The mouse is held for three seconds at most, and Esc,
// a mouse button or a firm tug gets it back at once.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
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
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml;
using Microsoft.Win32;
using Path = System.IO.Path;

namespace DesktopShimeji
{
    // Something went wrong that can be told to the user as it is.
    public class Problem : Exception
    {
        public Problem(string message) : base(message) { }
    }

    // ----------------------------------------------------------- movements

    // One picture of a movement. Speed is per tick, in the picture's own pixels; characters face left.
    public class Pose
    {
        public string Image;
        public double AnchorX = 64, AnchorY = 128, SpeedX, SpeedY;   // the anchor is the point that touches the surface
        public int Ticks;
    }

    public class Movement
    {
        public readonly List<Pose> Poses = new List<Pose>();

        public int Length { get { return Poses.Sum(p => p.Ticks); } }

        public Pose At(int tick)
        {
            tick %= Length;
            foreach (Pose p in Poses)
            {
                if (tick < p.Ticks) return p;
                tick -= p.Ticks;
            }
            return Poses[0];
        }
    }

    public static class Movements
    {
        // Name | anchor x,y | picture:ticks[:speed x[:speed y]] ...
        static readonly string[] Standard =
        {
            "Stand|64,128|1:250",
            "Walk|64,128|1:6:-2 2:6:-2 1:6:-2 3:6:-2",
            "Run|64,128|1:2:-4 2:2:-4 1:2:-4 3:2:-4",
            "Sit|64,128|11:250",
            "SitAndLookUp|64,128|26:250",
            "SitAndSpinHeadAction|64,128|26:5 15:5 27:5 16:5 28:5 17:5 29:5 11:5",
            "SitWithLegsDown|64,112|31:250",
            "SitAndDangleLegs|64,112|31:5 32:15 31:5 33:15",
            "Sprawl|64,128|21:250",
            "Creep|64,128|20:28 20:4:-2 21:4:-2 21:4:-1 21:24",
            "GrabCeiling|64,48|23:250",
            "ClimbCeiling|64,48|25:16 25:4:-1 23:4:-1 24:4:-1 24:16 24:4:-2 23:4:-2 25:4:-2",
            "GrabWall|64,128|13:250",
            "ClimbWall|64,128|14:16 14:4:0:-1 12:4:0:-1 13:4:0:-1 13:16 13:4:0:-2 12:4:0:-2 14:4:0:-2",
            "Jumping|64,128|22:250",
            "Falling|64,128|4:250",
            "Bouncing|64,128|18:4 19:4",
            "Tripping|64,128|19:8:-8 18:4:-4 20:4:-2 20:10 19:4:-4",
            "Resisting|64,128|5:5 6:5 5:5 6:5 1:50 5:5 6:5 5:5 6:5 5:5 6:5 1:100",
            // For the stories. Packs do not have pictures for these, so they borrow the standard ones.
            "Sleep|64,128|21:250",
            "Wave|64,128|1:8 3:8",
            "Dance|64,128|1:5 2:5 1:5 3:5",
            "Cheer|64,128|18:4 1:6",
            "Sweat|64,128|11:250",
            "Sip|64,128|11:250",
            "Fish|64,128|11:250",
            "Tug|64,128|11:4 18:4",
            "Build|64,128|20:8 21:8",
            "Spy|64,128|1:250",
            "PushUp|64,128|20:10 21:10",
            "Read|64,128|11:250",
            "Yawn|64,128|1:250",
            "Scare|64,128|4:250",
            "Sad|64,128|21:250",
            "Ring|64,128|1:3 2:3 1:3 3:3",
            "Sail|64,118|11:6:-3",
            // Held by the cursor, from far left behind to far right behind.
            "Pinched0|64,128|9:5", "Pinched1|64,128|7:5", "Pinched2|64,128|1:5", "Pinched3|64,128|8:5", "Pinched4|64,128|10:5"
        };

        // Tick has pictures of its own for the stories.
        static readonly string[] OfTick =
        {
            "Sleep|64,128|101:30 102:30", "Wave|64,128|103:6 104:6", "Dance|64,128|105:6 106:6 107:6 106:6", "Cheer|64,128|109:6 110:6",
            "Sweat|64,128|113:10 114:10", "Sip|64,128|115:30 116:14", "Fish|64,128|117:250", "Tug|64,128|118:4 117:4", "Build|64,128|119:6 120:6",
            "Spy|64,128|121:250", "PushUp|64,128|122:10 123:10", "Read|64,128|124:250", "Yawn|64,128|125:40 1:20", "Scare|64,128|126:3 127:3",
            "Sad|64,128|128:250", "Ring|64,128|129:2 130:2", "Sail|64,118|11:6:-3"
        };

        public static Dictionary<string, Movement> Defaults() { return Read(new Dictionary<string, Movement>(), Standard); }

        public static Dictionary<string, Movement> ForTick() { return Read(Defaults(), OfTick); }

        static Dictionary<string, Movement> Read(Dictionary<string, Movement> all, string[] table)
        {
            foreach (string line in table)
            {
                string[] part = line.Split('|'), anchor = part[1].Split(',');
                var movement = new Movement();
                foreach (string item in part[2].Split(' '))
                {
                    string[] v = item.Split(':');
                    movement.Poses.Add(new Pose
                    {
                        Image = "shime" + v[0] + ".png", Ticks = int.Parse(v[1]),
                        AnchorX = int.Parse(anchor[0]), AnchorY = int.Parse(anchor[1]),
                        SpeedX = v.Length > 2 ? int.Parse(v[2]) : 0, SpeedY = v.Length > 3 ? int.Parse(v[3]) : 0
                    });
                }
                all[part[0]] = movement;
            }
            return all;
        }

        // Takes the pictures, anchors, speeds and times of the standard movements from a pack's own actions.xml.
        // Movements it lacks, or that use pictures the pack does not have, keep the standard ones.
        public static void ReadInto(Dictionary<string, Movement> all, string file, Func<string, bool> hasImage)
        {
            var xml = new XmlDocument { XmlResolver = null };
            try
            {
                var safe = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
                using (XmlReader reader = XmlReader.Create(file, safe)) xml.Load(reader);
            }
            catch (XmlException) { return; }
            catch (IOException) { return; }
            catch (UnauthorizedAccessException) { return; }

            foreach (XmlElement action in xml.GetElementsByTagName("Action"))
            {
                string name = action.GetAttribute("Name");
                List<XmlElement> animations = action.ChildNodes.OfType<XmlElement>().Where(e => e.LocalName == "Animation").ToList();
                if (animations.Count == 0) continue;
                if (name == "Pinched")
                {
                    if (animations.Count != 5) continue;
                    for (int i = 0; i < 5; i++) Take(all, "Pinched" + i, animations[i], hasImage);
                }
                else if (all.ContainsKey(name))
                    // Of the two ways of climbing a wall, the first is upwards.
                    Take(all, name, animations.FirstOrDefault(a => !a.HasAttribute("Condition")) ?? animations[0], hasImage);
            }
        }

        static void Take(Dictionary<string, Movement> all, string name, XmlElement animation, Func<string, bool> hasImage)
        {
            var movement = new Movement();
            foreach (XmlElement e in animation.ChildNodes.OfType<XmlElement>().Where(e => e.LocalName == "Pose"))
            {
                double ax, ay, vx, vy;
                int ticks;
                string image = e.GetAttribute("Image").Split('/', '\\').Last().ToLowerInvariant();
                if (!hasImage(image) || !Pair(e.GetAttribute("ImageAnchor"), 2000, out ax, out ay) ||
                    !Pair(e.GetAttribute("Velocity"), 50, out vx, out vy) ||
                    !int.TryParse(e.GetAttribute("Duration"), NumberStyles.Integer, CultureInfo.InvariantCulture, out ticks) ||
                    ticks < 1 || ticks > 5000) return;
                movement.Poses.Add(new Pose { Image = image, AnchorX = ax, AnchorY = ay, SpeedX = vx, SpeedY = vy, Ticks = ticks });
            }
            if (movement.Poses.Count == 0) return;
            // A movement that should get somewhere, but does not, would never end.
            bool moved = movement.Poses.Any(p => p.SpeedX != 0 || p.SpeedY != 0);
            if (!moved && all[name].Poses.Any(p => p.SpeedX != 0 || p.SpeedY != 0)) return;
            all[name] = movement;
        }

        static bool Pair(string text, double limit, out double a, out double b)
        {
            a = b = 0;
            string[] v = text.Split(',');
            return v.Length == 2 &&
                double.TryParse(v[0], NumberStyles.Float, CultureInfo.InvariantCulture, out a) &&
                double.TryParse(v[1], NumberStyles.Float, CultureInfo.InvariantCulture, out b) &&
                Math.Abs(a) <= limit && Math.Abs(b) <= limit;
        }
    }

    // ---------------------------------------------------------- characters

    // The pictures and movements of one character. Shared by all copies of it on the desktop.
    public class Character
    {
        public const string BuiltIn = "Tick";

        public string Name;
        public double HoldAt = 120;              // from the cursor down to the feet while it is held
        public Dictionary<string, Movement> Movements = DesktopShimeji.Movements.Defaults();
        readonly Dictionary<string, ImageSource> images = new Dictionary<string, ImageSource>();
        string folder;                           // null for the built-in one

        public static Character Load(string name)
        {
            var c = new Character { Name = name };
            if (name == BuiltIn) { c.HoldAt = 94; c.Movements = DesktopShimeji.Movements.ForTick(); return c; }
            c.folder = Path.Combine(Packs.Folder, name);
            if (!File.Exists(Path.Combine(c.folder, "shime1.png"))) throw new Problem("The pictures of " + name + " are missing.");
            string actions = Path.Combine(c.folder, "actions.xml");
            if (File.Exists(actions)) DesktopShimeji.Movements.ReadInto(c.Movements, actions, image => File.Exists(Path.Combine(c.folder, image)));
            return c;
        }

        public ImageSource Image(string name)
        {
            ImageSource found;
            if (images.TryGetValue(name, out found)) return found;
            if (folder == null) found = Tick.Draw(int.Parse(Regex.Match(name, @"\d+").Value));
            else
            {
                found = Read(Path.Combine(folder, name));
                if (found == null && name != "shime1.png") found = Image("shime1.png");       // a pack without this picture
            }
            return images[name] = found;
        }

        public static ImageSource Read(string file)
        {
            if (!File.Exists(file)) return null;
            try
            {
                using (var stream = File.OpenRead(file))
                {
                    BitmapSource frame = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    if (frame.PixelWidth > 1024 || frame.PixelHeight > 1024) return null;
                    // One picture pixel is one unit, whatever resolution the file claims.
                    var plain = new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
                    var pixels = new byte[plain.PixelWidth * plain.PixelHeight * 4];
                    plain.CopyPixels(pixels, plain.PixelWidth * 4, 0);
                    BitmapSource image = BitmapSource.Create(plain.PixelWidth, plain.PixelHeight, 96, 96, PixelFormats.Pbgra32, null, pixels, plain.PixelWidth * 4);
                    image.Freeze();
                    return image;
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (NotSupportedException) { return null; }           // not really a picture
            catch (FileFormatException) { return null; }
            catch (ArgumentException) { return null; }
            catch (OverflowException) { return null; }
            catch (COMException) { return null; }
        }
    }

    // The built-in character: a small dial with a face, drawn for these widgets. The needle is its hair.
    public static class Tick
    {
        const double R = 27;
        static readonly Brush Ivory = Solid(0xFFF6E4), Rim = Solid(0xB98A3A), Dark = Solid(0x3A2E22), Red = Solid(0xC8452F),
            Blush = Solid(0xF2B8A0), White = Solid(0xFFFFFF), Glove = Solid(0xF3D9A4);

        // What changes between pictures. Angles in degrees, clockwise.
        class Look
        {
            public double X = 64, Y = 95, Wide = 1, High = 1, Turn, Needle = -8;
            public double EyesX = -8, EyesY = -2;
            public string Eyes = "open", Mouth = "smile";
            public double[] Feet = { 54, 124, 74, 124 }, Hands = { 34, 104, 94, 104 };
        }

        static Brush Solid(int rgb)
        {
            var b = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
            b.Freeze();
            return b;
        }

        static Look For(int n)
        {
            switch (n)
            {
                case 2: return new Look { Y = 93, Feet = new double[] { 42, 122, 82, 124 }, Hands = new double[] { 38, 108, 96, 98 }, Needle = 4 };
                case 3: return new Look { Y = 93, Feet = new double[] { 50, 124, 86, 119 }, Hands = new double[] { 32, 97, 90, 109 }, Needle = 4 };
                case 4: return new Look { Eyes = "wide", Mouth = "open", Hands = new double[] { 32, 66, 96, 66 }, Feet = new double[] { 46, 124, 82, 124 }, Y = 92, EyesX = -3 };
                case 5: return new Look { Turn = 9, Eyes = "shut", Mouth = "open", Hands = new double[] { 30, 86, 98, 86 }, Feet = new double[] { 46, 120, 78, 125 }, EyesX = -3 };
                case 6: return new Look { Turn = -9, Eyes = "shut", Mouth = "open", Hands = new double[] { 30, 86, 98, 86 }, Feet = new double[] { 50, 125, 82, 120 }, EyesX = -3 };
                case 7: return new Look { Turn = 15, Eyes = "wide", EyesX = -3 };
                case 9: return new Look { Turn = 30, Eyes = "wide", Mouth = "open", EyesX = -3 };
                case 8: return new Look { Turn = -15, Eyes = "wide", EyesX = -3 };
                case 10: return new Look { Turn = -30, Eyes = "wide", Mouth = "open", EyesX = -3 };
                case 11: return Sitting(-8, -2);
                case 12: return Wall(86, 90, 114, 112);
                case 13: return Wall(76, 92, 118, 108);
                case 14: return Wall(90, 78, 108, 120);
                case 26: return Sitting(0, -11);
                case 15: return Sitting(8, -8);
                case 27: return Sitting(11, 0);
                case 16: return Sitting(8, 7);
                case 28: return Sitting(0, 9);
                case 17: return Sitting(-8, 7);
                case 29: return Sitting(-11, 0);
                case 18: return new Look { Y = 106, High = 0.72, Wide = 1.16, Eyes = "shut", Mouth = "flat", Hands = new double[] { 26, 120, 102, 120 }, Feet = new double[] { 46, 125, 82, 125 } };
                case 19: return new Look { Y = 100, High = 0.88, Wide = 1.06, Eyes = "shut", Mouth = "open", Hands = new double[] { 28, 98, 98, 92 }, Feet = new double[] { 48, 125, 80, 125 } };
                case 20: return new Look { Y = 104, High = 0.84, Wide = 1.1, X = 62, Eyes = "half", Mouth = "flat", Hands = new double[] { 22, 124, 34, 125 }, Feet = new double[] { 106, 124, 98, 125 }, Needle = 40 };
                case 21: return new Look { Y = 104, High = 0.84, Wide = 1.1, X = 62, Eyes = "half", Hands = new double[] { 30, 125, 42, 126 }, Feet = new double[] { 96, 124, 88, 125 }, Needle = 30 };
                case 22: return new Look { Y = 90, Turn = -10, Mouth = "open", Hands = new double[] { 28, 70, 46, 58 }, Feet = new double[] { 86, 118, 96, 108 }, Needle = 35 };
                case 23: return Ceiling(56, 72);
                case 24: return Ceiling(44, 74);
                case 25: return Ceiling(54, 86);
                case 30: return new Look { Y = 85, Feet = new double[] { 32, 104, 38, 110 }, Hands = new double[] { 40, 108, 92, 108 } };
                case 31: return new Look { Y = 85, Feet = new double[] { 46, 125, 58, 125 }, Hands = new double[] { 36, 108, 92, 108 } };
                case 32: return new Look { Y = 85, Feet = new double[] { 38, 121, 62, 125 }, Hands = new double[] { 36, 108, 92, 108 }, Needle = -14 };
                case 33: return new Look { Y = 85, Feet = new double[] { 50, 125, 48, 119 }, Hands = new double[] { 36, 108, 92, 108 }, Needle = -2 };
                // Asleep, breathing.
                case 101: return new Look { Y = 103, High = 0.86, Wide = 1.08, Eyes = "calm", Mouth = "none", Needle = 48, Hands = new double[] { 40, 124, 90, 124 }, Feet = new double[] { 92, 125, 84, 126 } };
                case 102: return new Look { Y = 101, High = 0.93, Wide = 1.05, Eyes = "calm", Mouth = "none", Needle = 42, Hands = new double[] { 40, 124, 90, 124 }, Feet = new double[] { 92, 125, 84, 126 } };
                // Waving.
                case 103: return new Look { Eyes = "happy", Hands = new double[] { 22, 66, 94, 104 }, Needle = -12 };
                case 104: return new Look { Eyes = "happy", Hands = new double[] { 38, 60, 94, 104 }, Needle = -2 };
                // Dancing.
                case 105: return new Look { X = 58, Eyes = "happy", Mouth = "open", Needle = -26, Hands = new double[] { 24, 72, 92, 112 }, Feet = new double[] { 46, 124, 80, 118 } };
                case 106: return new Look { Y = 99, High = 0.92, Eyes = "happy", Needle = 0, Hands = new double[] { 32, 90, 96, 90 }, Feet = new double[] { 50, 124, 78, 124 } };
                case 107: return new Look { X = 70, Eyes = "happy", Mouth = "open", Needle = 26, Hands = new double[] { 36, 112, 104, 72 }, Feet = new double[] { 48, 118, 82, 124 } };
                // Cheering.
                case 109: return new Look { Y = 88, Eyes = "happy", Mouth = "open", Hands = new double[] { 34, 54, 94, 54 }, Feet = new double[] { 54, 117, 74, 117 } };
                case 110: return new Look { Y = 97, High = 0.95, Eyes = "happy", Mouth = "open", Hands = new double[] { 28, 72, 100, 72 } };
                // Too hot.
                case 113: return new Look { Y = 101, Eyes = "half", Mouth = "open", EyesY = 1, Needle = -30, Hands = new double[] { 38, 120, 92, 122 }, Feet = new double[] { 34, 122, 42, 125 } };
                case 114: return new Look { Y = 102, High = 0.95, Eyes = "shut", Mouth = "open", EyesY = 1, Needle = -36, Hands = new double[] { 38, 121, 92, 122 }, Feet = new double[] { 34, 122, 42, 125 } };
                // Something in the front hand.
                case 115: return new Look { Y = 100, Needle = -20, Hands = new double[] { 30, 108, 92, 122 }, Feet = new double[] { 34, 122, 42, 125 } };
                case 116: return new Look { Y = 100, Eyes = "calm", Needle = 4, Hands = new double[] { 34, 98, 92, 122 }, Feet = new double[] { 34, 122, 42, 125 } };
                case 117: return new Look { Y = 100, Needle = -14, Hands = new double[] { 32, 106, 38, 112 }, Feet = new double[] { 34, 122, 42, 125 } };
                case 118: return new Look { Y = 100, X = 68, Turn = 0, Eyes = "wide", Mouth = "open", Needle = 20, Hands = new double[] { 38, 98, 44, 104 }, Feet = new double[] { 34, 122, 42, 125 } };
                // Building.
                case 119: return new Look { Y = 97, EyesY = 5, Needle = -20, Hands = new double[] { 26, 92, 34, 118 }, Feet = new double[] { 60, 124, 80, 124 } };
                case 120: return new Look { Y = 99, EyesY = 6, Needle = -30, Hands = new double[] { 24, 118, 34, 120 }, Feet = new double[] { 60, 124, 80, 124 } };
                case 121: return new Look { Eyes = "wink", EyesY = -4, Hands = new double[] { 34, 90, 94, 104 }, Needle = 10 };
                // Push-ups.
                case 122: return new Look { Y = 92, X = 60, Eyes = "shut", Mouth = "flat", Needle = 20, Hands = new double[] { 38, 125, 52, 126 }, Feet = new double[] { 104, 124, 96, 125 } };
                case 123: return new Look { Y = 100, X = 60, High = 0.92, Eyes = "shut", Mouth = "open", Needle = 34, Hands = new double[] { 28, 125, 50, 126 }, Feet = new double[] { 104, 124, 96, 125 } };
                case 124: return new Look { Y = 100, EyesY = 5, Needle = -16, Hands = new double[] { 26, 108, 42, 110 }, Feet = new double[] { 34, 122, 42, 125 } };
                case 125: return new Look { Eyes = "calm", Mouth = "yawn", Needle = -40, Hands = new double[] { 42, 100, 98, 66 } };
                case 126: return new Look { X = 63, Eyes = "wide", Mouth = "open", Needle = -4, Hands = new double[] { 40, 84, 88, 84 } };
                case 127: return new Look { X = 65, Eyes = "wide", Mouth = "open", Needle = 4, Hands = new double[] { 40, 84, 88, 84 } };
                case 128: return new Look { Y = 101, Eyes = "half", Mouth = "sad", EyesY = 4, Needle = -58, Hands = new double[] { 40, 122, 90, 123 }, Feet = new double[] { 34, 122, 42, 125 } };
                // Ringing on the hour.
                case 129: return new Look { X = 62, Turn = 4, Eyes = "happy", Mouth = "open", Needle = -34, Hands = new double[] { 32, 74, 96, 74 }, Feet = new double[] { 50, 120, 78, 124 } };
                case 130: return new Look { X = 66, Turn = -4, Eyes = "happy", Mouth = "open", Needle = 34, Hands = new double[] { 32, 74, 96, 74 }, Feet = new double[] { 50, 124, 78, 120 } };
                default: return new Look();
            }
        }

        static Look Sitting(double x, double y)
        {
            return new Look { Y = 100, EyesX = x, EyesY = y, Needle = x * 3, Feet = new double[] { 34, 122, 42, 125 }, Hands = new double[] { 38, 118, 92, 122 } };
        }

        // The wall is at x = 64 and the body is right of it.
        static Look Wall(double hand1, double hand2, double foot1, double foot2)
        {
            return new Look { X = 97, Y = 96, EyesX = -9, EyesY = -5, Needle = 14, Hands = new[] { 67, hand1, 67, hand2 }, Feet = new[] { 67, foot1, 67, foot2 } };
        }

        // The ceiling is at y = 48.
        static Look Ceiling(double hand1, double hand2)
        {
            return new Look { Y = 90, EyesY = 2, Needle = 62, Hands = new[] { hand1, 51, hand2, 51 }, Feet = new double[] { 56, 124, 74, 123 } };
        }

        public static ImageSource Draw(int n)
        {
            Look k = For(n);
            var group = new DrawingGroup();
            using (DrawingContext d = group.Open())
            {
                // Keeps every picture at 128 x 128, also where nothing is drawn.
                d.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 128, 128));
                d.PushClip(new RectangleGeometry(new Rect(0, 0, 128, 128)));
                if (k.Turn != 0) d.PushTransform(new RotateTransform(k.Turn, 64, n == 22 ? 90 : 34));     // it hangs by the needle

                double hip = k.Y + R * k.High * 0.72, shoulder = k.Y + R * k.High * 0.15, side = R * k.Wide;
                Limb(d, k.X + 10, hip, k.Feet[2], k.Feet[3], true);
                Limb(d, k.X + side * 0.9, shoulder, k.Hands[2], k.Hands[3], false);
                Limb(d, k.X - 10, hip, k.Feet[0], k.Feet[1], true);

                d.PushTransform(new TranslateTransform(k.X, k.Y));
                d.PushTransform(new ScaleTransform(k.Wide, k.High));
                Needle(d, k.Needle);
                d.DrawEllipse(Rim, new Pen(Dark, 1.5), new Point(0, 0), R, R);
                d.DrawEllipse(Ivory, new Pen(Dark, 0.8), new Point(0, 0), R - 4, R - 4);
                for (int a = -135; a <= 135; a += 27)
                {
                    double s = Math.Sin(a * Math.PI / 180), c = -Math.Cos(a * Math.PI / 180);
                    d.DrawLine(new Pen(a > 80 ? Red : Dark, 1.2), new Point(s * (R - 8), c * (R - 8)), new Point(s * (R - 5), c * (R - 5)));
                }
                Face(d, k);
                d.Pop();
                d.Pop();
                Limb(d, k.X - side * 0.9, shoulder, k.Hands[0], k.Hands[1], false);
                if (k.Turn != 0) d.Pop();
                d.Pop();
            }
            var image = new DrawingImage(group);
            image.Freeze();
            return image;
        }

        static void Needle(DrawingContext d, double angle)
        {
            d.PushTransform(new RotateTransform(angle, 0, -R + 4));
            d.DrawLine(new Pen(Dark, 3) { EndLineCap = PenLineCap.Round }, new Point(0, -R + 4), new Point(0, -R - 25));
            d.DrawEllipse(Red, new Pen(Dark, 1), new Point(0, -R - 27), 4.5, 4.5);
            d.Pop();
        }

        static void Limb(DrawingContext d, double x1, double y1, double x2, double y2, bool foot)
        {
            var line = new StreamGeometry();
            using (StreamGeometryContext c = line.Open())
            {
                c.BeginFigure(new Point(x1, y1), false, false);
                c.QuadraticBezierTo(new Point((x1 + x2) / 2 + (foot ? 0 : (x2 < x1 ? -3 : 3)), (y1 + y2) / 2 + (foot ? 0 : 4)), new Point(x2, y2), true, true);
            }
            d.DrawGeometry(null, new Pen(Dark, 4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, line);
            if (foot) d.DrawEllipse(Red, new Pen(Dark, 1), new Point(x2 - 2, y2), 7, 3.8);
            else d.DrawEllipse(Glove, new Pen(Dark, 1), new Point(x2, y2), 4.2, 4.2);
        }

        static void Face(DrawingContext d, Look k)
        {
            double x = k.EyesX, y = k.EyesY;
            var line = new Pen(Dark, 1.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            foreach (int s in new[] { -1, 1 })
            {
                var eye = new Point(x + s * 6.5, y);
                d.DrawEllipse(Blush, null, new Point(x + s * 11, y + 7), 2.8, 1.8);
                if (k.Eyes == "happy" || k.Eyes == "calm")
                {
                    double up = k.Eyes == "happy" ? -3.5 : 3;
                    d.DrawLine(line, new Point(eye.X - 3.4, eye.Y), new Point(eye.X, eye.Y + up));
                    d.DrawLine(line, new Point(eye.X, eye.Y + up), new Point(eye.X + 3.4, eye.Y));
                    continue;
                }
                if (k.Eyes == "wink" && s < 0)
                {
                    d.DrawLine(line, new Point(eye.X - 3, eye.Y), new Point(eye.X + 3, eye.Y));
                    continue;
                }
                if (k.Eyes == "shut")
                {
                    d.DrawLine(line, new Point(eye.X - 3, eye.Y - s * 1.5), new Point(eye.X + 3, eye.Y + s * 1.5));
                    continue;
                }
                double high = k.Eyes == "wide" ? 5 : k.Eyes == "half" ? 1.8 : 4;
                d.DrawEllipse(Dark, null, eye, k.Eyes == "wide" ? 3.6 : 3, high);
                if (high > 2) d.DrawEllipse(White, null, new Point(eye.X - 1, eye.Y - high * 0.4), 1.1, 1.3);
            }
            if (k.Mouth == "open") d.DrawEllipse(Red, new Pen(Dark, 1), new Point(x, y + 9), 2.8, 3.4);
            else if (k.Mouth == "yawn") d.DrawEllipse(Red, new Pen(Dark, 1), new Point(x, y + 10), 4, 5.5);
            else if (k.Mouth == "none") return;
            else if (k.Mouth == "sad")
            {
                d.DrawLine(line, new Point(x - 4, y + 11), new Point(x, y + 8.5));
                d.DrawLine(line, new Point(x, y + 8.5), new Point(x + 4, y + 11));
            }
            else if (k.Mouth == "flat") d.DrawLine(line, new Point(x - 3, y + 9), new Point(x + 3, y + 9));
            else
            {
                var smile = new StreamGeometry();
                using (StreamGeometryContext c = smile.Open())
                {
                    c.BeginFigure(new Point(x - 4, y + 7.5), false, false);
                    c.QuadraticBezierTo(new Point(x, y + 12), new Point(x + 4, y + 7.5), true, true);
                }
                d.DrawGeometry(null, line, smile);
            }
        }
    }

    // -------------------------------------------------------------- props

    // The things in the stories. Drawn like the characters: 128 x 128, standing on the bottom edge at x = 64,
    // for a character that looks left. Work of its own, so every character can use them, also those from packs.
    public static class Stuff
    {
        const string Dark = "3A2E22", Wood = "A8743A", WoodPale = "C99657", Water = "5AA9D6", Foam = "DDF1FA", Sand = "E8C987", SandDark = "C9A45F", Red = "C8452F",
            Green = "4C8C4A", Paper = "FFF9E8", Steel = "8FA3AD", Yellow = "F4C542", White = "FFFFFF", Night = "4A5A78", Orange = "EE8A2E";

        static readonly Dictionary<string, int> Frames = new Dictionary<string, int>
        {
            { "zzz", 3 }, { "notes", 3 }, { "sweat", 3 }, { "pond", 2 }, { "wave", 2 }, { "crab", 2 }, { "fire", 3 }, { "mug", 3 }, { "rain", 3 }, { "fan", 2 }, { "fireworks", 4 }, { "hearts", 3 }, { "ding", 2 }, { "bell", 2 }, { "ship", 2 }
        };
        static readonly Dictionary<string, ImageSource> done = new Dictionary<string, ImageSource>();

        public static ImageSource Image(string name, int tick)
        {
            int count;
            int frame = Frames.TryGetValue(name, out count) ? tick / 7 % count : 0;
            string key = name + frame;
            ImageSource found;
            if (done.TryGetValue(key, out found)) return found;
            var group = new DrawingGroup();
            using (DrawingContext d = group.Open())
            {
                d.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 128, 128));
                d.PushClip(new RectangleGeometry(new Rect(0, 0, 128, 128)));
                Draw(d, name, frame);
                d.Pop();
            }
            var image = new DrawingImage(group);
            image.Freeze();
            return done[key] = image;
        }

        static Brush Colour(string rgb) { return rgb == null ? null : new SolidColorBrush((Color)ColorConverter.ConvertFromString("#" + rgb)); }

        // A shape in the path language of WPF: filled, or only a line when there is no fill.
        static void P(DrawingContext d, string fill, string path, double line = 1.2, string stroke = Dark)
        {
            Pen pen = line == 0 ? null : new Pen(Colour(stroke), line) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            d.DrawGeometry(Colour(fill), pen, Geometry.Parse(path));
        }

        static void E(DrawingContext d, string fill, double x, double y, double rx, double ry, double line = 1.2)
        {
            d.DrawEllipse(Colour(fill), line == 0 ? null : new Pen(Colour(Dark), line), new Point(x, y), rx, ry);
        }

        static void R(DrawingContext d, string fill, double x, double y, double w, double h, double round = 0)
        {
            d.DrawRoundedRectangle(Colour(fill), new Pen(Colour(Dark), 1.2), new Rect(x, y, w, h), round, round);
        }

        static void Log(DrawingContext d, double y)
        {
            R(d, Wood, 22, y, 84, 9, 4);
            E(d, WoodPale, 26, y + 4.5, 3.2, 4);
            P(d, null, "M 38," + (y + 3).ToString(CultureInfo.InvariantCulture) + " h 20 M 70," + (y + 6).ToString(CultureInfo.InvariantCulture) + " h 22", 0.8);
        }

        static void Draw(DrawingContext d, string name, int f)
        {
            switch (name)
            {
                case "zzz":
                    for (int i = 0; i <= f; i++)
                    {
                        double x = 58 + i * 13, y = 60 - i * 17, z = 7 + i * 3;
                        P(d, null, string.Format(CultureInfo.InvariantCulture, "M {0},{1} h {2} l -{2},{2} h {2}", x, y, z), 2.6, Night);
                    }
                    break;
                case "notes":
                    P(d, Night, "M 20," + (40 - f * 4) + " a 5,4 0 1 1 -1,-1 v -18 l 10,3 v 5 l -9,-3", 1.4, Night);
                    P(d, Red, "M 104," + (28 + f * 4) + " a 5,4 0 1 1 -1,-1 v -18 l 10,3 v 5 l -9,-3", 1.4, Red);
                    break;
                case "sweat":
                    foreach (double x in new[] { 30.0, 96, 104 })
                    {
                        double y = 62 + (f * 6 + x) % 18;
                        P(d, Water, string.Format(CultureInfo.InvariantCulture, "M {0},{1} q 5,7 0,10 q -5,-3 0,-10 Z", x, y), 0.8);
                    }
                    break;
                case "pond":
                    E(d, Water, 64, 121, 44, 6.5);
                    P(d, null, f == 0 ? "M 48,120 h 12 M 74,123 h 14" : "M 40,122 h 14 M 70,119 h 12", 1.4, Foam);
                    break;
                case "rod":                                                    // over the pond
                    P(d, null, "M 112,112 L 44,48", 2.6, Wood);
                    P(d, null, "M 44,48 Q 36,84 38,114", 0.9);
                    E(d, Red, 38, 115, 3, 3);
                    break;
                case "rodlong":                                                // over the edge of a window
                    P(d, null, "M 112,48 L 44,4", 2.6, Wood);
                    P(d, null, "M 44,4 Q 40,64 42,112", 0.9);
                    P(d, null, "M 42,112 v 6 a 3.5,3.5 0 0 1 -7,0", 1.5);
                    break;
                case "boot":
                    P(d, Wood, "M 54,88 h 16 v 20 q 0,6 -6,7 l -20,3 q -6,-1 -4,-7 l 14,-6 Z");
                    P(d, null, "M 58,96 h 8 M 58,102 h 8", 1, Paper);
                    break;
                case "fishy":
                    P(d, Orange, "M 38,104 q 16,-15 34,0 l 13,-9 v 18 l -13,-9 q -18,15 -34,0 Z");
                    E(d, White, 47, 102, 2.8, 2.8, 0.8);
                    E(d, Dark, 46.4, 102, 1.2, 1.2, 0);
                    break;
                case "duck":
                    P(d, Yellow, "M 40,112 q -2,-13 12,-10 q -2,-14 10,-14 q 12,0 9,14 q 14,2 21,-6 q 2,18 -14,20 h -30 Z");
                    P(d, Orange, "M 52,95 l -9,2 l 9,4 Z", 1);
                    E(d, Dark, 59, 95, 1.6, 1.6, 0);
                    break;
                case "castle1":
                    P(d, Sand, "M 24,128 q 10,-20 40,-20 q 30,0 40,20 Z");
                    break;
                case "castle2":
                    P(d, Sand, "M 28,128 v -26 h 7 v 5 h 7 v -5 h 7 v 5 h 30 v -5 h 7 v 5 h 7 v -5 h 7 v 26 Z");
                    P(d, SandDark, "M 57,128 v -10 a 7,7 0 0 1 14,0 v 10 Z", 1);
                    break;
                case "castle3":
                    P(d, Sand, "M 28,128 v -30 h 7 v 5 h 7 v -5 h 7 v 5 h 4 v -25 h 6 v 5 h 10 v -5 h 6 v 25 h 4 v -5 h 7 v 5 h 7 v -5 h 7 v 30 Z");
                    P(d, SandDark, "M 57,128 v -12 a 7,7 0 0 1 14,0 v 12 Z", 1);
                    P(d, null, "M 64,83 v -20", 1.6);
                    P(d, Red, "M 64,63 l 15,5 l -15,5 Z", 1);
                    break;
                case "wave":
                    P(d, Water, f == 0 ? "M 0,128 V 104 Q 14,72 44,78 Q 60,84 54,96 Q 40,86 36,100 Q 60,122 128,122 V 128 Z" : "M 0,128 V 100 Q 16,68 48,76 Q 64,84 56,98 Q 44,84 38,102 Q 62,124 128,124 V 128 Z");
                    P(d, null, "M 8,108 Q 18,84 42,84 M 20,118 Q 26,104 32,108", 2, Foam);
                    break;
                case "crab":
                    P(d, null, f == 0 ? "M 50,118 l -10,9 M 56,121 l -5,7 M 78,118 l 10,9 M 72,121 l 5,7" : "M 50,118 l -13,7 M 56,121 l -8,6 M 78,118 l 13,7 M 72,121 l 8,6", 2.2, Red);
                    E(d, Red, 64, 115, 17, 9);
                    P(d, null, "M 58,107 v -7 M 70,107 v -7", 1.6);
                    E(d, White, 58, 99, 3, 3);
                    E(d, White, 70, 99, 3, 3);
                    P(d, Red, "M 46,110 l -9,-9 a 5,5 0 1 1 7,-4 Z M 82,110 l 9,-9 a 5,5 0 1 0 -7,-4 Z");
                    break;
                case "bottle":
                    P(d, "9CCFB0", "M 40,116 a 8,8 0 0 1 8,-8 h 24 q 6,0 8,4 h 9 v 9 h -9 q -2,4 -8,4 h -24 a 8,8 0 0 1 -8,-8 Z");
                    R(d, Paper, 50, 112, 18, 8);
                    R(d, WoodPale, 89, 112, 6, 9);
                    break;
                case "paper":
                    P(d, Paper, "M 44,72 h 38 q 4,18 0,38 h -38 q 4,-18 0,-38 Z");
                    P(d, null, "M 52,82 h 24 M 53,89 h 22 M 53,96 h 24 M 52,103 h 14", 1.2);
                    break;
                case "raft1": Log(d, 118); break;
                case "raft2": Log(d, 118); Log(d, 110); break;
                case "raft3": Log(d, 118); Log(d, 110); P(d, null, "M 38,109 v 19 M 90,109 v 19", 2.4, Paper); break;
                case "raft4":
                case "raft5":
                    P(d, null, "M 88,112 V 16", 3.4, Wood);
                    if (name == "raft5")
                    {
                        P(d, Paper, "M 90,20 Q 116,46 122,82 L 90,86 Z");
                        P(d, Red, "M 96,44 l 12,18 l -13,4 Z", 0);
                        P(d, Yellow, "M 88,14 l -14,4 l 14,5 Z", 1);
                    }
                    Log(d, 118);
                    Log(d, 110);
                    P(d, null, "M 38,109 v 19 M 90,109 v 19", 2.4, Paper);
                    break;
                case "fire":
                    P(d, Orange, f == 0 ? "M 46,120 Q 40,100 54,90 Q 54,98 60,98 Q 56,82 68,72 Q 68,88 78,96 Q 88,108 80,120 Z" : f == 1 ? "M 46,120 Q 42,104 50,94 Q 54,100 58,96 Q 60,80 74,76 Q 68,90 80,98 Q 86,110 80,120 Z" : "M 46,120 Q 38,104 52,96 Q 56,100 62,92 Q 58,84 64,74 Q 72,86 76,94 Q 90,106 80,120 Z", 1.2, Red);
                    P(d, Yellow, "M 54,120 Q 52,108 62,102 Q 66,106 70,108 Q 76,114 72,120 Z", 0);
                    P(d, Wood, "M 38,120 l 50,-4 l 2,6 l -50,4 Z M 40,115 l 50,6 l -2,6 l -50,-6 Z");
                    break;
                case "stick":
                    P(d, null, "M 112,100 L 40,88", 2, Wood);
                    R(d, White, 32, 82, 10, 9, 3);
                    break;
                case "spyglass":
                    P(d, Steel, "M 92,76 l -34,-7 l -2,10 l 34,5 Z");
                    P(d, WoodPale, "M 58,67 l -18,-5 l -3,17 l 18,3 Z");
                    break;
                case "ship":
                    P(d, Paper, "M 62,104 V 58 Q 40,70 34,100 Z M 66,104 V 50 Q 92,68 96,100 Z");
                    P(d, null, "M 64,108 V 44", 2.4, Wood);
                    P(d, Red, "M 64,44 l 13,4 l -13,4 Z", 1);
                    P(d, Wood, "M 24,106 H 104 Q 100,122 88,122 H 40 Q 28,122 24,106 Z");
                    P(d, null, f == 0 ? "M 12,124 q 6,-4 12,0 t 12,0 t 12,0 t 12,0 t 12,0 t 12,0 t 12,0 t 12,0" : "M 18,124 q 6,-4 12,0 t 12,0 t 12,0 t 12,0 t 12,0 t 12,0 t 12,0 t 6,0", 2.2, Water);
                    break;
                case "mug":
                    P(d, null, "M 74,106 a 6,6 0 0 1 0,11", 2.4, Red);
                    P(d, Red, "M 54,100 h 20 v 16 q 0,5 -5,5 h -10 q -5,0 -5,-5 Z");
                    P(d, null, f == 0 ? "M 60,95 q -4,-5 0,-10" : f == 1 ? "M 64,95 q 4,-6 0,-12" : "M 69,94 q -4,-5 1,-11", 1.6, Steel);
                    break;
                case "umbrella":
                    P(d, null, "M 64,34 V 102 a 4,4 0 0 1 -8,0", 2.4, Wood);
                    P(d, Red, "M 20,46 Q 24,14 64,12 Q 104,14 108,46 Q 98,38 86,46 Q 76,38 64,46 Q 52,38 42,46 Q 30,38 20,46 Z");
                    P(d, Paper, "M 42,46 Q 46,20 64,12 Q 82,20 86,46 Q 76,38 64,46 Q 52,38 42,46 Z", 1);
                    break;
                case "rain":
                    P(d, Steel, "M 28,34 a 13,13 0 0 1 8,-24 a 19,17 0 0 1 36,-2 a 15,14 0 0 1 24,26 Z");
                    for (int i = 0; i < 7; i++) P(d, null, "M " + (28 + i * 11) + "," + (42 + (i * 23 + f * 17) % 52) + " l -3,10", 2, Water);
                    break;
                case "fan":
                    P(d, null, "M 64,84 V 122", 4, Steel);
                    P(d, Steel, "M 44,128 q 2,-8 20,-8 q 18,0 20,8 Z");
                    E(d, Foam, 64, 64, 25, 25, 2);
                    P(d, Water, f == 0 ? "M 64,64 q -10,-10 0,-21 q 10,10 0,21 M 64,64 q 14,-4 19,10 q -14,4 -19,-10 M 64,64 q -4,14 -19,10 q 4,-14 19,-10" : "M 64,64 q -10,10 0,21 q 10,-10 0,-21 M 64,64 q 14,4 19,-10 q -14,-4 -19,10 M 64,64 q -4,-14 -19,-10 q 4,14 19,10", 1);
                    E(d, Dark, 64, 64, 3.5, 3.5, 0);
                    break;
                case "battery":
                    R(d, Paper, 36, 96, 52, 26, 4);
                    R(d, Dark, 88, 103, 6, 12, 1);
                    R(d, Red, 41, 101, 9, 16, 1);
                    break;
                case "plug":
                    P(d, null, "M 118,118 Q 96,130 84,112", 3.2);
                    P(d, Yellow, "M 58,100 h 18 q 10,0 10,10 q 0,10 -10,10 h -18 Z");
                    P(d, null, "M 58,105 h -10 M 58,115 h -10", 3, Steel);
                    P(d, Yellow, "M 34,82 l -10,16 h 8 l -4,14 l 14,-18 h -8 l 6,-12 Z", 1);
                    break;
                case "drive":
                    R(d, Steel, 34, 108, 18, 13, 1);
                    R(d, Red, 52, 104, 42, 21, 5);
                    P(d, null, "M 39,112 h 5 M 39,117 h 5", 2);
                    break;
                case "cable":
                    P(d, null, "M 8,120 Q 26,92 48,108", 4, Night);
                    P(d, null, "M 120,120 Q 104,92 82,108", 4, Night);
                    P(d, null, "M 48,108 l 7,-6 M 48,108 l 8,1 M 82,108 l -7,-6 M 82,108 l -8,1", 1.8, Orange);
                    P(d, Yellow, "M 66,72 l -8,13 h 7 l -3,12 l 12,-16 h -7 l 5,-9 Z", 1);
                    break;
                case "parcel":
                    R(d, WoodPale, 36, 88, 56, 40, 2);
                    P(d, null, "M 64,88 v 40 M 36,106 h 56", 3, Red);
                    P(d, null, "M 64,88 q -16,-14 -14,-2 q 4,4 14,2 q 16,-14 14,-2 q -4,4 -14,2", 2.4, Red);
                    break;
                case "broom":
                    P(d, null, "M 92,58 L 58,106", 3, Wood);
                    P(d, Yellow, "M 62,100 l -12,-7 l -16,30 l 24,4 Z");
                    P(d, null, "M 50,104 l -8,18 M 56,107 l -6,18", 1);
                    break;
                case "bell":
                    P(d, Yellow, "M 38,116 q 8,-6 8,-22 q 0,-18 18,-18 q 18,0 18,18 q 0,16 8,22 Z");
                    E(d, Yellow, 64, 120, 5, 4.5);
                    E(d, Red, 84, 80, 8, 8);
                    P(d, null, f == 0 ? "M 32,82 q -6,8 -3,18" : "M 26,78 q -9,12 -4,28 M 34,84 q -5,8 -3,16", 2, Dark);
                    break;
                case "ice":
                    P(d, "BFE3F5", "M 32,78 l 12,-10 h 52 v 48 l -12,12 h -52 Z");
                    P(d, null, "M 32,78 h 52 v 50 M 84,78 l 12,-10", 1.2);
                    R(d, Paper, 42, 90, 32, 24, 2);
                    P(d, Night, "M 42,90 h 32 v 6 h -32 Z", 1);
                    P(d, null, "M 50,102 l 5,5 M 55,102 l -5,5 M 61,102 l 5,5 M 66,102 l -5,5", 1.5);
                    P(d, null, "M 37,84 l 8,0 M 37,84 v 12", 2, White);
                    break;
                case "ding":
                    P(d, null, f == 0 ? "M 26,40 q -8,10 0,22 M 102,40 q 8,10 0,22" : "M 16,32 q -12,18 0,38 M 112,32 q 12,18 0,38 M 26,40 q -8,10 0,22 M 102,40 q 8,10 0,22", 2.6, Yellow);
                    break;
                case "fireworks":
                    if (f == 0) { P(d, null, "M 64,120 V 84", 3, Yellow); break; }
                    for (int i = 0; i < 12; i++)
                    {
                        double a = i * Math.PI / 6, r = f * 15;
                        P(d, null, string.Format(CultureInfo.InvariantCulture, "M {0:0.0},{1:0.0} L {2:0.0},{3:0.0}", 64 + Math.Cos(a) * r * 0.5, 52 + Math.Sin(a) * r * 0.5, 64 + Math.Cos(a) * r, 52 + Math.Sin(a) * r), 3, i % 3 == 0 ? Red : i % 3 == 1 ? Yellow : Water);
                    }
                    break;
                case "tree":
                    R(d, Wood, 58, 114, 12, 14);
                    P(d, Green, "M 64,30 L 84,58 H 76 L 94,84 H 84 L 104,116 H 24 L 44,84 H 34 L 52,58 H 44 Z");
                    P(d, Yellow, "M 64,18 l 3.5,8 h 8 l -6.5,5 l 2.5,8 l -7.5,-5 l -7.5,5 l 2.5,-8 l -6.5,-5 h 8 Z", 1);
                    foreach (var ball in new[] { new Point(58, 60), new Point(72, 78), new Point(50, 86), new Point(80, 104), new Point(60, 104), new Point(40, 108) }) E(d, ball.X > 58 ? Red : Yellow, ball.X, ball.Y, 3.6, 3.6, 0.8);
                    break;
                case "pumpkin":
                    P(d, null, "M 64,92 q 0,-8 6,-10", 4, Green);
                    E(d, Orange, 46, 110, 15, 17);
                    E(d, Orange, 82, 110, 15, 17);
                    E(d, Orange, 64, 110, 17, 18);
                    P(d, Dark, "M 48,104 l 6,-8 l 5,8 Z M 69,104 l 5,-8 l 6,8 Z M 46,112 l 7,3 l 5,-3 l 6,4 l 6,-4 l 5,3 l 7,-3 q -6,12 -18,12 q -12,0 -18,-12 Z", 0);
                    break;
                case "hearts":
                    for (int i = 0; i < 3; i++)
                    {
                        double x = 34 + i * 28, y = 34 - (f * 5 + i * 9) % 20;
                        P(d, Red, string.Format(CultureInfo.InvariantCulture, "M {0},{1} q -12,-9 -7,-16 q 5,-4 7,3 q 2,-7 7,-3 q 5,7 -7,16 Z", x, y + 14), 1);
                    }
                    break;
            }
        }
    }

    // --------------------------------------------------------------- packs

    // Brings characters in from a .zip, a .rar, a .7z or a folder.
    public static class Packs
    {
        public static readonly string Folder = Path.Combine(Settings.Folder, "characters");
        const long MostBytes = 200L << 20;
        const int MostFiles = 20000, LargestFile = 8 << 20;

        class Item
        {
            public string Path;                  // with forward slashes
            public Func<byte[]> Read;
            public string Name { get { return Path.Substring(Path.LastIndexOf('/') + 1).ToLowerInvariant(); } }
            public string Parent { get { int at = Path.LastIndexOf('/'); return at < 0 ? "" : Path.Substring(0, at); } }
        }

        public static List<string> Installed()
        {
            if (!Directory.Exists(Folder)) return new List<string>();
            return Directory.GetDirectories(Folder).Where(d => File.Exists(Path.Combine(d, "shime1.png")))
                .Select(Path.GetFileName).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        public static void Delete(string name)
        {
            string folder = Path.Combine(Folder, name);
            if (name == CleanName(name) && Directory.Exists(folder)) Directory.Delete(folder, true);
        }

        // Returns the names of the characters that were added.
        public static List<string> Import(string path)
        {
            if (Directory.Exists(path)) return Take(FromFolder(path), Path.GetFileName(path.TrimEnd('\\', '/')));
            string label = Path.GetFileNameWithoutExtension(path);
            if (IsZip(path)) return Take(FromZip(File.ReadAllBytes(path)), label);

            string temporary = Path.Combine(Path.GetTempPath(), "DesktopShimeji-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temporary);
            try
            {
                Unpack(path, temporary);
                return Take(FromFolder(temporary), label);
            }
            finally
            {
                try { Directory.Delete(temporary, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        static List<string> Take(List<Item> items, string label)
        {
            var added = new List<string>();
            // A character is a folder with a shime1.png in it.
            foreach (var group in items.Where(i => i.Name.EndsWith(".png")).GroupBy(i => i.Parent))
            {
                if (!group.Any(i => i.Name == "shime1.png")) continue;
                string own = group.Key.Substring(group.Key.LastIndexOf('/') + 1);
                string name = CleanName(own == "" || own.Equals("img", StringComparison.OrdinalIgnoreCase) ? label : own);
                if (name.Equals(Character.BuiltIn, StringComparison.OrdinalIgnoreCase)) name += " (pack)";
                string unique = name;
                for (int n = 2; Directory.Exists(Path.Combine(Folder, unique)); n++) unique = name + " " + n;

                string folder = Path.Combine(Folder, unique), partial = folder + ".partial";
                if (Directory.Exists(partial)) Directory.Delete(partial, true);
                Directory.CreateDirectory(partial);
                foreach (Item image in group)
                    if (Regex.IsMatch(image.Name, @"\A[a-z0-9_ ()-]{1,80}\.png\z")) File.WriteAllBytes(Path.Combine(partial, image.Name), image.Read());
                if (Character.Read(Path.Combine(partial, "shime1.png")) == null) { Directory.Delete(partial, true); continue; }

                Item actions = Actions(items, group.Key, own);
                if (actions != null) File.WriteAllBytes(Path.Combine(partial, "actions.xml"), actions.Read());
                Directory.Move(partial, folder);
                added.Add(unique);
            }
            if (added.Count == 0) throw new Problem("No character was found in it. A character pack has a folder with pictures named shime1.png, shime2.png and so on.");
            return added;
        }

        // The character's own actions.xml, or else the one that the whole pack shares.
        static Item Actions(List<Item> items, string folder, string own)
        {
            List<Item> all = items.Where(i => i.Name == "actions.xml").OrderBy(i => i.Path.Length).ToList();
            return all.FirstOrDefault(i => folder != "" && i.Path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase))
                ?? all.FirstOrDefault(i => own != "" && ("/" + i.Parent + "/").IndexOf("/conf/" + own + "/", StringComparison.OrdinalIgnoreCase) >= 0)
                ?? all.FirstOrDefault(i => i.Parent == "" || i.Parent.Equals("conf", StringComparison.OrdinalIgnoreCase) ||
                    (i.Parent.EndsWith("/conf", StringComparison.OrdinalIgnoreCase) && i.Parent.IndexOf("img/", StringComparison.OrdinalIgnoreCase) < 0));
        }

        // A name becomes a folder and a line in the settings.
        public static string CleanName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, ' ');
            name = Regex.Replace(name, @"\s+", " ").Trim(' ', '.');
            if (name.Length > 60) name = name.Substring(0, 60).Trim(' ', '.');
            if (Regex.IsMatch(name, @"\A(con|prn|aux|nul|com\d|lpt\d)(\.|\z)", RegexOptions.IgnoreCase)) name = "_" + name;
            return name == "" ? "Character" : name;
        }

        static List<Item> FromFolder(string root)
        {
            var items = new List<Item>();
            long total = 0;
            var waiting = new Stack<string>();
            waiting.Push(root);
            while (waiting.Count > 0)
            {
                string folder = waiting.Pop();
                foreach (string sub in Directory.GetDirectories(folder))
                    if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) == 0) waiting.Push(sub);       // no links to elsewhere
                foreach (string file in Directory.GetFiles(folder))
                {
                    if (!Wanted(file) || (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
                    long size = new FileInfo(file).Length;
                    total += size;
                    if (items.Count >= MostFiles || total > MostBytes) throw new Problem("It is too large for a character pack.");
                    if (size > LargestFile) continue;
                    string full = file;
                    items.Add(new Item { Path = file.Substring(root.Length).TrimStart('\\', '/').Replace('\\', '/'), Read = () => File.ReadAllBytes(full) });
                }
            }
            return items;
        }

        static bool Wanted(string path)
        {
            return path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || path.EndsWith("actions.xml", StringComparison.OrdinalIgnoreCase);
        }

        // ---- zip. The widget manager's list of libraries does not include .NET's own zip reader.
        // Layout: https://pkware.cachefly.net/webdocs/casestudies/APPNOTE.TXT

        static bool IsZip(string path)
        {
            using (var f = File.OpenRead(path))
            {
                if (f.Length > MostBytes) throw new Problem("It is too large for a character pack.");
                return f.ReadByte() == 'P' && f.ReadByte() == 'K';
            }
        }

        static List<Item> FromZip(byte[] zip)
        {
            try
            {
                int end = zip.Length - 22;
                while (end >= 0 && BitConverter.ToUInt32(zip, end) != 0x06054b50) end--;
                if (end < 0) throw new Problem("The zip file is damaged.");
                int count = BitConverter.ToUInt16(zip, end + 10), at = checked((int)BitConverter.ToUInt32(zip, end + 16));
                var items = new List<Item>();
                long total = 0;
                for (int i = 0; i < count; i++)
                {
                    if (BitConverter.ToUInt32(zip, at) != 0x02014b50) throw new Problem("The zip file is damaged.");
                    int flags = BitConverter.ToUInt16(zip, at + 8), method = BitConverter.ToUInt16(zip, at + 10);
                    int packed = checked((int)BitConverter.ToUInt32(zip, at + 20));
                    long size = BitConverter.ToUInt32(zip, at + 24);
                    int nameLength = BitConverter.ToUInt16(zip, at + 28);
                    int header = checked((int)BitConverter.ToUInt32(zip, at + 42));
                    string name = ((flags & 0x800) != 0 ? Encoding.UTF8 : Encoding.Default).GetString(zip, at + 46, nameLength).Replace('\\', '/');
                    at += 46 + nameLength + BitConverter.ToUInt16(zip, at + 30) + BitConverter.ToUInt16(zip, at + 32);
                    if (!Wanted(name) || size > LargestFile) continue;
                    if ((flags & 1) != 0) throw new Problem("The zip file has a password. Extract it first, then drop the folder on a character.");
                    total += size;
                    if (total > MostBytes) throw new Problem("It is too large for a character pack.");
                    items.Add(new Item { Path = name.Trim('/'), Read = () => Expand(zip, header, method, packed, (int)size) });
                }
                return items;
            }
            catch (ArgumentException) { throw new Problem("The zip file is damaged."); }          // a position outside the file
            catch (OverflowException) { throw new Problem("The zip file is damaged."); }
        }

        static byte[] Expand(byte[] zip, int header, int method, int packed, int size)
        {
            try
            {
                int start = header + 30 + BitConverter.ToUInt16(zip, header + 26) + BitConverter.ToUInt16(zip, header + 28);
                var data = new byte[size];
                using (var source = new MemoryStream(zip, start, packed))
                using (Stream reader = method == 0 ? (Stream)source : new DeflateStream(source, CompressionMode.Decompress))
                {
                    if (method != 0 && method != 8) throw new Problem("The zip file uses a compression that is not supported. Extract it first, then drop the folder on a character.");
                    int done = 0, read;
                    while (done < size && (read = reader.Read(data, done, size - done)) > 0) done += read;
                    if (done < size) throw new Problem("The zip file is damaged.");
                }
                return data;
            }
            catch (ArgumentException) { throw new Problem("The zip file is damaged."); }
            catch (InvalidDataException) { throw new Problem("The zip file is damaged."); }
        }

        // ---- rar and 7z, with the tar program that ships with Windows 11

        static void Unpack(string file, string into)
        {
            const string advice = "Windows could not unpack it. Extract it yourself, then drop the folder on a character.";
            string tar = Path.Combine(Environment.SystemDirectory, "tar.exe");
            if (!File.Exists(tar)) throw new Problem(advice);
            var start = new ProcessStartInfo(tar, "-xf \"" + file + "\" -C \"" + into + "\"") { UseShellExecute = false, CreateNoWindow = true };
            using (Process p = Process.Start(start))
            {
                if (!p.WaitForExit(60000))
                {
                    p.Kill();
                    p.WaitForExit(5000);
                    throw new Problem(advice);
                }
                if (p.ExitCode != 0) throw new Problem(advice);
            }
        }
    }

    // ------------------------------------------------------------ settings

    public class Settings
    {
        public static readonly string Folder =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopShimeji");
        static readonly string FilePath = Path.Combine(Folder, "settings.ini");

        public double Size = 1;
        public bool OnWindows = true;
        public List<string> Shown = new List<string>();          // one entry for each character on the desktop
        public string CheckIns = "sometimes";                    // off, sometimes or often
        public string Stories = "sometimes";                     // the same
        public bool React = true;                                // to what happens on the PC
        public int Raft;                                         // how far the raft is, from 0 to 5
        public bool Naughty;
        public bool AiRemarks;                                   // the AI may start by itself, which costs money
        public int RemarksADay = 10, RemarksToday;
        public DateTime RemarksDate = DateTime.MinValue;

        // Counts one remark, or says that today's are used up. Kept in the file, so that a restart does not start over.
        public bool SpendRemark()
        {
            if (RemarksDate != DateTime.Today) { RemarksDate = DateTime.Today; RemarksToday = 0; }
            if (!AiRemarks || RemarksToday >= RemarksADay) return false;
            RemarksToday++;
            Save();
            return true;
        }

        public string Preferred = "";                            // the provider chosen last, for characters that are added later
        readonly Dictionary<string, Link> links = new Dictionary<string, Link>();
        readonly Dictionary<string, string> models = new Dictionary<string, string>();

        // What a character is linked to, and what it is like.
        public class Link { public string Provider = "", About = ""; }

        public Link For(string character)
        {
            Link found;
            if (!links.TryGetValue(character, out found)) links[character] = found = new Link { Provider = Preferred };
            return found;
        }

        public void Forget(string character) { links.Remove(character); }

        public string Model(Provider provider)
        {
            string found;
            return models.TryGetValue(provider.Id, out found) && found != "" ? found : provider.Model;
        }

        public void SetModel(Provider provider, string model) { models[provider.Id] = OneLine(model); }

        public static string OneLine(string text) { return Regex.Replace(text, @"\s+", " ").Trim(); }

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
                    if (key == "size" && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out n)) s.Size = Math.Max(0.5, Math.Min(3, n));
                    else if (key == "onwindows") s.OnWindows = value != "0";
                    else if (key == "checkins" && (value == "off" || value == "sometimes" || value == "often")) s.CheckIns = value;
                    else if (key == "stories" && (value == "off" || value == "sometimes" || value == "often")) s.Stories = value;
                    else if (key == "react") s.React = value != "0";
                    else if (key == "raft" && double.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) s.Raft = (int)Math.Max(0, Math.Min(5, n));
                    else if (key == "naughty") s.Naughty = value == "1";
                    else if (key == "airemarks") s.AiRemarks = value == "1";
                    else if (key == "remarksaday" && double.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) s.RemarksADay = (int)Math.Max(1, Math.Min(50, n));
                    else if (key == "remarkstoday")
                    {
                        string[] part = value.Split(' ');
                        int used;
                        DateTime day;
                        if (part.Length == 2 && int.TryParse(part[1], out used) && DateTime.TryParseExact(part[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
                        {
                            s.RemarksDate = day;
                            s.RemarksToday = used;
                        }
                    }
                    else if (key == "preferred") s.Preferred = value;
                    else if (key.StartsWith("model.")) s.models[key.Substring(6)] = value;
                    else if (key == "character")
                    {
                        string[] part = value.Split(new[] { '|' }, 3);           // a name cannot hold a |
                        if (part.Length == 3) s.links[part[0]] = new Link { Provider = part[1], About = part[2] };
                    }
                    else if (key == "show" && value == Packs.CleanName(value)) s.Shown.Add(value);
                }
            }
            catch (IOException) { }                    // first run: no file yet
            catch (UnauthorizedAccessException) { }
            return s;
        }

        public void Save()
        {
            var lines = new List<string>
            {
                "size=" + Size.ToString(CultureInfo.InvariantCulture), "onwindows=" + (OnWindows ? "1" : "0"),
                "checkins=" + CheckIns, "naughty=" + (Naughty ? "1" : "0"), "preferred=" + Preferred,
                "stories=" + Stories, "react=" + (React ? "1" : "0"), "raft=" + Raft.ToString(CultureInfo.InvariantCulture),
                "airemarks=" + (AiRemarks ? "1" : "0"), "remarksaday=" + RemarksADay.ToString(CultureInfo.InvariantCulture),
                "remarkstoday=" + RemarksDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " " + RemarksToday.ToString(CultureInfo.InvariantCulture)
            };
            lines.AddRange(models.Select(m => "model." + m.Key + "=" + m.Value));
            lines.AddRange(links.Select(l => "character=" + l.Key + "|" + l.Value.Provider + "|" + OneLine(l.Value.About)));
            lines.AddRange(Shown.Select(name => "show=" + name));
            try
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllLines(FilePath, lines);
            }
            catch (IOException) { }                    // the characters still work, only the choice is not kept
            catch (UnauthorizedAccessException) { }
        }
    }

    // ------------------------------------------------------- AI providers

    public class Line { public bool Mine; public string Text; }         // Mine: said by the character

    public class Provider
    {
        public string Id, Name, Address, Model, KeyPage;                 // KeyPage is null when no key is needed

        public static readonly Provider[] All =
        {
            new Provider { Id = "claude", Name = "Claude (Anthropic)", Address = "https://api.anthropic.com", Model = "claude-opus-5-6", KeyPage = "https://platform.claude.com/settings/keys" },
            new Provider { Id = "openai", Name = "ChatGPT models (OpenAI)", Address = "https://api.openai.com", Model = "gpt-6.2-sol", KeyPage = "https://platform.openai.com/api-keys" },
            new Provider { Id = "gemini", Name = "Gemini (Google)", Address = "https://generativelanguage.googleapis.com", Model = "gemini-3.8-flash", KeyPage = "https://aistudio.google.com/apikey" },
            new Provider { Id = "ollama", Name = "Ollama (on this PC)", Address = "http://127.0.0.1:11434", Model = "" }
        };

        public static Provider Find(string id) { return All.FirstOrDefault(p => p.Id == id); }

        public bool Ready { get { return KeyPage == null || Keys.Read(Id) != null; } }

        // ---- a talk

        // Runs outside the window's thread. Throws a Problem that can be shown.
        public string Ask(string model, string system, List<Line> talk)
        {
            if (model == "")                                             // Ollama: whichever is there
            {
                model = Models().FirstOrDefault();
                if (model == null) throw new Problem("Ollama has no model yet. Get one first, for example with: ollama pull gemma4");
            }
            Dictionary<string, object> answer;
            string text;
            switch (Id)
            {
                case "claude":
                    var ask = Map("model", model, "max_tokens", 16000, "system", system, "messages", Messages(talk, "content", "assistant"));
                    string beta = null;
                    if (Regex.IsMatch(model, @"\Aclaude-(opus|sonnet|haiku|fable)-5")) ask["output_config"] = Map("effort", "low");       // small talk
                    if (Regex.IsMatch(model, @"\Aclaude-(opus|fable)-5"))
                    {
                        // Another Claude model answers when this one declines by mistake.
                        ask["fallbacks"] = "default";
                        beta = "server-side-fallback-2026-07-01";
                    }
                    answer = Call("/v1/messages", ask, beta);
                    if ((string)Get(answer, "stop_reason") == "refusal") throw new Problem("Claude chose not to answer that.");
                    text = string.Concat(Items(answer, "content").Where(c => (string)Get(c, "type") == "text").Select(c => (string)Get(c, "text")));
                    break;
                case "openai":
                    // store: false, so that the talk is not kept there as a stored response.
                    answer = Call("/v1/responses", Map("model", model, "instructions", system, "input", Messages(talk, "content", "assistant"), "store", false), null);
                    text = string.Concat(Items(answer, "output").Where(o => (string)Get(o, "type") == "message").SelectMany(o => Items(o, "content"))
                        .Select(c => (string)(Get(c, "text") ?? Get(c, "refusal"))));
                    break;
                case "gemini":
                    object[] contents = talk.Select(l => (object)Map("role", l.Mine ? "model" : "user", "parts", new object[] { Map("text", l.Text) })).ToArray();
                    answer = Call("/v1beta/models/" + Uri.EscapeDataString(model) + ":generateContent",
                        Map("systemInstruction", Map("parts", new object[] { Map("text", system) }), "contents", contents), null);
                    text = string.Concat(Items(answer, "candidates").Take(1).SelectMany(c => Items(Get(c, "content"), "parts"))
                        .Where(p => !true.Equals(Get(p, "thought"))).Select(p => (string)Get(p, "text")));
                    break;
                default:
                    object[] messages = new object[] { Map("role", "system", "content", system) }.Concat(Messages(talk, "content", "assistant")).ToArray();
                    answer = Call("/api/chat", Map("model", model, "messages", messages, "stream", false), null);
                    text = (string)Get(Get(answer, "message"), "content");
                    break;
            }
            text = (text ?? "").Trim();
            if (text == "") throw new Problem("The answer was empty. Try saying it differently.");
            return text;
        }

        static object[] Messages(List<Line> talk, string field, string me)
        {
            return talk.Select(l => (object)Map("role", l.Mine ? me : "user", field, l.Text)).ToArray();
        }

        // ---- which models there are. Also shows whether the key works, without costing anything.

        public List<string> Models()
        {
            switch (Id)
            {
                case "claude": return Items(Call("/v1/models?limit=100", null, null), "data").Select(m => (string)Get(m, "id")).ToList();
                case "openai":
                    return Items(Call("/v1/models", null, null), "data").Select(m => (string)Get(m, "id"))
                        .Where(m => m.StartsWith("gpt-") && !Regex.IsMatch(m, "image|live|realtime|transcribe|audio|tts|cyber|search|instruct")).OrderByDescending(m => m).ToList();
                case "gemini":
                    return Items(Call("/v1beta/models?pageSize=200", null, null), "models")
                        .Where(m => ((object[])Get(m, "supportedGenerationMethods") ?? new object[0]).Contains("generateContent"))
                        .Select(m => ((string)Get(m, "name")).Replace("models/", "")).ToList();
                default: return Items(Call("/api/tags", null, null), "models").Select(m => (string)Get(m, "name")).ToList();
            }
        }

        // ---- the request

        Dictionary<string, object> Call(string path, Dictionary<string, object> body, string beta)
        {
            var request = (HttpWebRequest)WebRequest.Create(Address + path);
            request.Timeout = request.ReadWriteTimeout = Id == "ollama" ? 180000 : 90000;
            request.AllowAutoRedirect = false;                           // the key goes nowhere else
            request.UserAgent = "DesktopShimeji";
            if (KeyPage != null)
            {
                string key = Keys.Read(Id);
                if (key == null) throw new Problem("There is no key for " + Name + " yet.");
                if (Id == "openai") request.Headers["Authorization"] = "Bearer " + key;
                else if (Id == "gemini") request.Headers["x-goog-api-key"] = key;
                else
                {
                    request.Headers["x-api-key"] = key;
                    request.Headers["anthropic-version"] = "2026-10-21";
                    if (beta != null) request.Headers["anthropic-beta"] = beta;
                }
            }
            try
            {
                if (body != null)
                {
                    byte[] data = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(body));
                    request.Method = "POST";
                    request.ContentType = "application/json";
                    using (Stream to = request.GetRequestStream()) to.Write(data, 0, data.Length);
                }
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    if (response.StatusCode != HttpStatusCode.OK) throw new Problem(Name + " answered with code " + (int)response.StatusCode + ".");
                    return Parse(response);
                }
            }
            catch (WebException e)
            {
                var response = e.Response as HttpWebResponse;
                if (response == null)
                    throw new Problem(Id == "ollama" ? "Ollama does not answer on this PC. Is it installed and running?"
                        : e.Status == WebExceptionStatus.Timeout ? Name + " took too long to answer." : Name + " could not be reached. " + e.Message);
                using (response) throw new Problem(Reason(response));
            }
            catch (IOException e) { throw new Problem("The connection to " + Name + " was lost. " + e.Message); }
        }

        string Reason(HttpWebResponse response)
        {
            string why = null;
            try
            {
                object error = Get(Parse(response), "error");            // all four use this field; Ollama puts the text right in it
                why = error as string ?? Get(error, "message") as string;
            }
            catch (Problem) { }
            int code = (int)response.StatusCode;
            return (code == 401 || code == 403 ? "The key for " + Name + " was not accepted. " : code == 429 ? Name + " says the limit or the credit is used up. " : "")
                + (why ?? Name + " answered with code " + code + ".");
        }

        static Dictionary<string, object> Parse(HttpWebResponse response)
        {
            try
            {
                using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                {
                    var map = new JavaScriptSerializer { MaxJsonLength = 16 << 20 }.DeserializeObject(reader.ReadToEnd()) as Dictionary<string, object>;
                    if (map != null) return map;
                }
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            throw new Problem("The answer could not be read.");
        }

        static Dictionary<string, object> Map(params object[] pairs)
        {
            var map = new Dictionary<string, object>();
            for (int i = 0; i < pairs.Length; i += 2) map[(string)pairs[i]] = pairs[i + 1];
            return map;
        }

        static object Get(object map, string name)
        {
            var m = map as Dictionary<string, object>;
            object value;
            return m != null && m.TryGetValue(name, out value) ? value : null;
        }

        static IEnumerable<object> Items(object map, string name) { return Get(map, name) as object[] ?? new object[0]; }
    }

    // The user's own keys, in Windows Credential Manager: encrypted for this Windows user, and visible there under
    // Windows Credentials. https://learn.microsoft.com/windows/win32/api/wincred/nf-wincred-credwritew
    public static class Keys
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct CREDENTIAL
        {
            public uint Flags, Type;
            public string TargetName, Comment;
            public long LastWritten;
            public uint BlobSize;
            public IntPtr Blob;
            public uint Persist, AttributeCount;
            public IntPtr Attributes;
            public string TargetAlias, UserName;
        }

        const uint Generic = 1, ThisPc = 2;

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CredWriteW(ref CREDENTIAL credential, uint flags);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CredReadW(string target, uint type, uint flags, out IntPtr credential);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CredDeleteW(string target, uint type, uint flags);
        [DllImport("advapi32.dll")] static extern void CredFree(IntPtr credential);

        static string Target(string provider) { return "DesktopShimeji/" + provider; }

        public static string Read(string provider)
        {
            IntPtr found;
            if (!CredReadW(Target(provider), Generic, 0, out found)) return null;
            try
            {
                var c = (CREDENTIAL)Marshal.PtrToStructure(found, typeof(CREDENTIAL));
                return c.BlobSize == 0 ? null : Marshal.PtrToStringUni(c.Blob, (int)c.BlobSize / 2);
            }
            finally { CredFree(found); }
        }

        public static void Write(string provider, string key)
        {
            IntPtr blob = Marshal.StringToHGlobalUni(key);
            try
            {
                var c = new CREDENTIAL { Type = Generic, TargetName = Target(provider), UserName = "API key", Blob = blob, BlobSize = (uint)key.Length * 2, Persist = ThisPc };
                if (!CredWriteW(ref c, 0)) throw new Problem("Windows did not keep the key: " + new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()).Message);
            }
            finally { Marshal.ZeroFreeGlobalAllocUnicode(blob); }
        }

        public static void Delete(string provider) { CredDeleteW(Target(provider), Generic, 0); }
    }

    // -------------------------------------------------- what is on the screen

    public class Screen { public Native.RECT All, Work; }

    public class OpenWindow { public IntPtr Handle; public Native.RECT Place; }

    // Screens and open windows, in the coordinates that Windows gives this program.
    public class Surroundings
    {
        public List<Screen> Screens = new List<Screen>();
        public List<OpenWindow> Windows = new List<OpenWindow>();      // front to back
        public Native.POINT Cursor;
        public IntPtr FullScreen;                                       // the window that fills a screen in front, or zero

        static readonly int Me = Process.GetCurrentProcess().Id;

        public void Refresh()
        {
            var screens = new List<Screen>();
            Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data)
            {
                var info = new Native.MONITORINFO { cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO)) };
                if (Native.GetMonitorInfo(monitor, ref info)) screens.Add(new Screen { All = info.rcMonitor, Work = info.rcWork });
                return true;
            }, IntPtr.Zero);
            if (screens.Count > 0) Screens = screens;                  // none for a moment while the screens change

            var windows = new List<OpenWindow>();
            Native.EnumWindows(delegate(IntPtr w, IntPtr data)
            {
                Native.RECT place;
                if (CanStandOn(w) && Native.GetWindowRect(w, out place) && place.Right - place.Left >= 120 && place.Bottom - place.Top >= 40)
                    windows.Add(new OpenWindow { Handle = w, Place = place });
                return true;
            }, IntPtr.Zero);
            Windows = windows;

            FullScreen = IntPtr.Zero;
            IntPtr front = Native.GetForegroundWindow();
            Native.RECT r;
            if (front != IntPtr.Zero && CanStandOn(front) && Native.GetWindowRect(front, out r) && Screens.Any(s => Same(s.All, r)) &&
                (Native.GetWindowLong(front, -16) & 0x00C00000) != 0x00C00000)                    // no title bar
                FullScreen = front;
        }

        static bool Same(Native.RECT a, Native.RECT b) { return a.Left == b.Left && a.Top == b.Top && a.Right == b.Right && a.Bottom == b.Bottom; }

        static bool CanStandOn(IntPtr w)
        {
            const int Transparent = 0x20, ToolWindow = 0x80;
            if (!Native.IsWindowVisible(w) || Native.IsIconic(w) || (Native.GetWindowLong(w, -20) & (Transparent | ToolWindow)) != 0) return false;
            uint process;
            Native.GetWindowThreadProcessId(w, out process);
            if (process == Me) return false;
            var name = new StringBuilder(64);
            Native.GetClassName(w, name, name.Capacity);
            string c = name.ToString();
            if (c == "Progman" || c == "WorkerW" || c == "Shell_TrayWnd" || c == "Shell_SecondaryTrayWnd") return false;
            int cloaked;                                                // a store app that is open but not shown
            return Native.DwmGetWindowAttribute(w, 14, out cloaked, 4) != 0 || cloaked == 0;
        }

        public Screen ScreenAt(double x, double y)
        {
            return Screens.OrderBy(s => Outside(x, s.All.Left, s.All.Right - 1) + Outside(y, s.All.Top, s.All.Bottom - 1)).First();
        }

        static double Outside(double v, double low, double high) { return v < low ? low - v : v > high ? v - high : 0; }

        // Is the top edge of this window in sight at x, or is another window over it?
        public bool TopShows(OpenWindow window, double x)
        {
            if (x < window.Place.Left || x > window.Place.Right) return false;
            foreach (OpenWindow w in Windows)
            {
                if (w.Handle == window.Handle) return true;
                if (x >= w.Place.Left && x <= w.Place.Right && window.Place.Top >= w.Place.Top && window.Place.Top < w.Place.Bottom) return false;
            }
            return false;
        }
    }

    // --------------------------------------------------- events on the PC

    // One look at the PC. Taken outside the window's thread.
    public class PcState
    {
        public DateTime Time = DateTime.Now;
        public double Idle, Processor, Memory, Sound;            // seconds; parts of 100; 0 to 1
        public int Battery = -1;                                 // -1 when there is none
        public bool PluggedIn = true, Online = true;
        public uint Drives;                                      // the removable ones, one bit for each letter
        public long Bin = -1;                                    // things in the recycle bin, or -1 when that is unknown
        public int Downloads;                                    // how many arrived since the start
        public bool Notice, Frozen;                              // a notification is in sight; a program does not respond

        static long lastIdle, lastBusy;
        static int arrived;
        static FileSystemWatcher watcher;

        public static PcState Take()
        {
            var s = new PcState { Downloads = Thread.VolatileRead(ref arrived) };
            var input = new Native.LASTINPUTINFO { cbSize = 8 };
            if (Native.GetLastInputInfo(ref input)) s.Idle = unchecked((uint)Environment.TickCount - input.dwTime) / 1000.0;

            long idle, kernel, user;                             // kernel time includes idle time
            if (Native.GetSystemTimes(out idle, out kernel, out user))
            {
                long all = kernel + user, spent = all - lastBusy;
                if (lastBusy != 0 && spent > 0) s.Processor = 100.0 * (spent - (idle - lastIdle)) / spent;
                lastBusy = all;
                lastIdle = idle;
            }
            var memory = new Native.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(Native.MEMORYSTATUSEX)) };
            if (Native.GlobalMemoryStatusEx(ref memory)) s.Memory = memory.dwMemoryLoad;

            Native.POWERSTATUS power;
            if (Native.GetSystemPowerStatus(out power))
            {
                s.PluggedIn = power.ACLineStatus != 0;
                if ((power.BatteryFlag & 128) == 0 && power.BatteryLifePercent <= 100) s.Battery = power.BatteryLifePercent;
            }
            uint drives = Native.GetLogicalDrives();
            for (int i = 2; i < 26; i++)
                if ((drives & (1u << i)) != 0 && Native.GetDriveType((char)('A' + i) + ":\\") == 2) s.Drives |= 1u << i;

            var bin = new Native.BININFO { cbSize = Marshal.SizeOf(typeof(Native.BININFO)) };
            if (Native.SHQueryRecycleBin(null, ref bin) == 0) s.Bin = bin.Items;
            s.Online = Connected();
            s.Sound = Loudness();
            s.Notice = NoticeShows();
            s.Frozen = SomethingHangs();
            return s;
        }

        static bool InSight(IntPtr w)
        {
            int cloaked;
            return Native.IsWindowVisible(w) && (Native.DwmGetWindowAttribute(w, 14, out cloaked, 4) != 0 || cloaked == 0);
        }

        // Windows lets only packaged apps read notifications, and this program should not read them anyway. It sees
        // that the window for them is there. The notification centre is such a window too, but that one is in front.
        static bool NoticeShows()
        {
            IntPtr front = Native.GetForegroundWindow();
            for (IntPtr w = IntPtr.Zero; (w = Native.FindWindowEx(IntPtr.Zero, w, "Windows.UI.Core.CoreWindow", null)) != IntPtr.Zero; )
            {
                if (w == front || !InSight(w)) continue;
                uint id;
                Native.GetWindowThreadProcessId(w, out id);
                try { using (Process process = Process.GetProcessById((int)id)) if (process.ProcessName == "ShellExperienceHost") return true; }
                catch (ArgumentException) { }                    // just ended
                catch (InvalidOperationException) { }
            }
            return false;
        }

        // The same question that Windows asks before it writes "Not responding".
        // https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-ishungappwindow
        static bool SomethingHangs()
        {
            bool found = false;
            Native.EnumWindows(delegate(IntPtr w, IntPtr data)
            {
                if (!Native.IsHungAppWindow(w) || !InSight(w)) return true;
                uint id;
                Native.GetWindowThreadProcessId(w, out id);
                found = id != Me;
                return !found;
            }, IntPtr.Zero);
            return found;
        }

        static readonly int Me = Process.GetCurrentProcess().Id;

        // Windows' own opinion, so that virtual network cards do not count.
        // https://learn.microsoft.com/windows/win32/api/netlistmgr/nn-netlistmgr-inetworklistmanager
        static bool Connected()
        {
            object manager = null;
            try
            {
                Type type = Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"));
                manager = Activator.CreateInstance(type);
                return (bool)type.InvokeMember("IsConnectedToInternet", System.Reflection.BindingFlags.GetProperty, null, manager, null);
            }
            catch (Exception) { return true; }                   // unknown: nothing to react to
            finally { if (manager != null && Marshal.IsComObject(manager)) Marshal.ReleaseComObject(manager); }
        }

        // How loud the speakers are now, from 0 to 1. Only the level, not the sound.
        // https://learn.microsoft.com/windows/win32/api/endpointvolume/nn-endpointvolume-iaudiometerinformation
        static double Loudness()
        {
            object devices = null, meter = null;
            Native.IMMDevice device = null;
            try
            {
                devices = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")));
                if (((Native.IMMDeviceEnumerator)devices).GetDefaultAudioEndpoint(0, 1, out device) != 0) return 0;
                Guid id = typeof(Native.IAudioMeterInformation).GUID;
                float peak;
                if (device.Activate(ref id, 23, IntPtr.Zero, out meter) != 0 || ((Native.IAudioMeterInformation)meter).GetPeakValue(out peak) != 0) return 0;
                return peak;
            }
            catch (Exception) { return 0; }                      // no sound card
            finally { foreach (object o in new[] { meter, device, devices }) if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); }
        }

        // Counts files that arrive in Downloads. Their names are not kept.
        public static void WatchDownloads(bool on)
        {
            if (watcher != null) { watcher.Dispose(); watcher = null; }
            if (!on) return;
            IntPtr path;
            var downloads = new Guid("374DE290-123F-4565-9164-39C4925E467B");
            if (Native.SHGetKnownFolderPath(ref downloads, 0, IntPtr.Zero, out path) != 0) return;
            string folder = Marshal.PtrToStringUni(path);
            Marshal.FreeCoTaskMem(path);
            try
            {
                watcher = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.FileName };
                watcher.Created += delegate(object s, FileSystemEventArgs e) { if (IsWhole(e.Name)) Interlocked.Increment(ref arrived); };
                watcher.Renamed += delegate(object s, RenamedEventArgs e) { if (IsWhole(e.Name) && !IsWhole(e.OldName)) Interlocked.Increment(ref arrived); };     // a browser finished
                watcher.EnableRaisingEvents = true;
            }
            catch (ArgumentException) { watcher = null; }        // no such folder
            catch (IOException) { watcher = null; }
        }

        public static bool IsWhole(string name) { return name != null && !Regex.IsMatch(name, @"(\.(crdownload|part|partial|tmp|download|opdownload)|\A~.*|\Adesktop\.ini)\z", RegexOptions.IgnoreCase); }
    }

    // Tells what happened between two looks at the PC, and does not repeat itself.
    public class Reactions
    {
        // What a character says to each. {0} is the hour or the battery's charge.
        public static readonly Dictionary<string, string[]> Lines = new Dictionary<string, string[]>
        {
            { "back", new[] { "You're back! I kept your seat warm.", "Welcome back! Nothing exploded.", "There you are!" } },
            { "busy", new[] { "Phew! Your PC is working hard.", "It's getting warm in here!", "All hands on deck, the processor is flat out." } },
            { "crowded", new[] { "The memory is nearly full. I can barely turn around!", "It's crowded in here. Maybe close something?" } },
            { "lowbattery", new[] { "So... tired... {0}% battery left.", "{0}% left. A charger would be lovely." } },
            { "plugged", new[] { "Ahh, power!", "Mmm, fresh electricity." } },
            { "unplugged", new[] { "We're on battery now. Adventure!", "Who pulled the plug?" } },
            { "drivein", new[] { "Ooh, a drive! What's on it?", "A visitor just plugged in." } },
            { "driveout", new[] { "Bye bye, little drive.", "And off it goes." } },
            { "offline", new[] { "The internet is gone! Stay calm. I'm not calm.", "Hello? Internet?" } },
            { "online", new[] { "The internet is back!", "We're connected again!" } },
            { "music", new[] { "" } },
            { "notice", new[] { "Something popped up! I didn't read it, promise.", "Psst. You've got a notification.", "Ooh, news! Is it for me?" } },
            { "frozen", new[] { "Brrr! A program has frozen solid. Give it a moment.", "Something stopped responding. I didn't touch it!" } },
            { "thawed", new[] { "Nothing is frozen any more. Phew!", "And we're moving again!" } },
            { "download", new[] { "A parcel landed in Downloads!", "Delivery! Sign here." } },
            { "bin", new[] { "All swept. The bin is empty.", "So tidy!" } },
            { "hour", new[] { "Ding! It's {0} o'clock.", "Ding ding! {0} o'clock." } },
            { "late", new[] { "It's getting late. Just saying.", "Is it bedtime yet?" } }
        };

        public const double AwayAfter = 300;                     // seconds

        readonly Dictionary<string, DateTime> last = new Dictionary<string, DateTime>();
        PcState before;
        int busy, crowded, loud, offline, frozen;
        bool saidOffline, saidLow, saidFrozen;

        public bool Away { get { return before != null && before.Idle >= AwayAfter; } }

        // The events, the most important one first.
        public List<string> Look(PcState now)
        {
            var found = new List<string>();
            PcState was = before;
            before = now;
            if (was == null) { saidLow = Low(now); return found; }

            busy = now.Processor >= 85 ? busy + 1 : 0;
            crowded = now.Memory >= 92 ? crowded + 1 : 0;
            loud = now.Sound > 0.01 ? loud + 1 : 0;
            offline = now.Online ? 0 : offline + 1;
            frozen = now.Frozen ? frozen + 1 : 0;

            if (was.Idle >= AwayAfter && now.Idle < AwayAfter) Add(found, "back", now, 1);
            if (Low(now) && !saidLow) { saidLow = true; Add(found, "lowbattery", now, 10); }
            if (now.PluggedIn || now.Battery > 30) saidLow = false;
            if (offline >= 2 && !saidOffline) { saidOffline = true; Add(found, "offline", now, 5); }                     // not for a hiccup
            if (offline == 0 && saidOffline) { saidOffline = false; Add(found, "online", now, 0); }
            if (frozen >= 2 && !saidFrozen) saidFrozen = Add(found, "frozen", now, 5);
            if (frozen == 0 && saidFrozen) { saidFrozen = false; Add(found, "thawed", now, 0); }
            if (now.Notice && !was.Notice) Add(found, "notice", now, 3);
            if (now.Battery >= 0 && now.PluggedIn != was.PluggedIn) Add(found, now.PluggedIn ? "plugged" : "unplugged", now, 2);
            if ((now.Drives & ~was.Drives) != 0) Add(found, "drivein", now, 0.5);
            if ((was.Drives & ~now.Drives) != 0) Add(found, "driveout", now, 0.5);
            if (now.Downloads > was.Downloads) Add(found, "download", now, 5);
            if (was.Bin > 0 && now.Bin == 0) Add(found, "bin", now, 5);
            if (now.Time.Hour != was.Time.Hour && now.Time.Minute < 5) Add(found, now.Time.Hour == 23 ? "late" : "hour", now, 30);
            if (busy >= 5) Add(found, "busy", now, 20);
            if (crowded >= 5) Add(found, "crowded", now, 60);
            if (loud >= 6) Add(found, "music", now, 10);
            return found;
        }

        static bool Low(PcState s) { return s.Battery >= 0 && s.Battery <= 20 && !s.PluggedIn; }

        bool Add(List<string> found, string what, PcState now, double minutes)
        {
            DateTime then;
            if (last.TryGetValue(what, out then) && (now.Time - then).TotalMinutes < minutes && now.Time >= then) return false;
            last[what] = now.Time;
            found.Add(what);
            return true;
        }

        public string Line(string what, Random random)
        {
            string[] lines = Lines[what];
            return string.Format(CultureInfo.InvariantCulture, lines[random.Next(lines.Length)], what == "lowbattery" ? before.Battery : before.Time.Hour);
        }
    }

    // ----------------------------------------------------------- behaviour

    public enum Place { Air, Floor, Window, LeftWall, RightWall, Ceiling }

    // One thing to do. It ends after Ticks, or when the target is reached.
    public class Step
    {
        public string Movement;
        public int Ticks;
        public double Target = double.NaN;       // x on a floor or ceiling, y on a wall
        public Action Begin;
        public Action Then;
    }

    // Something from Stuff that stands beside a character.
    public class Prop
    {
        public string Name;
        public bool Follows;                     // moves along with the character
        public double X, Y;                      // from the character's feet, forward and down, or else on the screen
        public double Speed;                     // per tick, on the screen
        public bool FacesRight;
        public int Age;
    }

    // Where one character is and what it does. Knows nothing of how it is shown.
    public class Mind
    {
        const int LongestStep = 3000;            // two minutes, in case a target is never reached

        public readonly Character Character;
        public double X, Y, Scale = 1;           // where the anchor is on the screen, and screen pixels for one picture pixel
        public bool FacesRight, Held, OnWindows = true;
        public bool Listening;                   // it stays where it is while someone talks with it
        public Place Place = Place.Air;
        public Pose Pose;

        readonly Random random;
        readonly Surroundings around;
        public readonly List<Prop> Props = new List<Prop>();
        public Action<string> Speak = delegate { };              // a line that belongs to a story
        public Func<int> RaftGrows = () => 5;                    // counts one more day of work on the raft
        public bool Away;                                        // nobody is at the PC
        bool acting;                                             // in a scene
        string wanted;                                           // the scene to play as soon as it can
        readonly Queue<Step> plan = new Queue<Step>();
        Step step;
        int tick;
        double speedX, speedY;                   // in the air
        double jumpX, jumpY;                     // where a jump leads
        Action landed;                           // what happens at the end of a jump, or null when it falls
        double footX, footSpeed;                 // the feet swing behind the cursor
        IntPtr window;                           // the one it is on
        Native.RECT windowPlace;

        public Mind(Character character, Surroundings around, Random random)
        {
            Character = character;
            this.around = around;
            this.random = random;
            Pose = character.Movements["Falling"].At(0);
        }

        // Ends what it does, with everything that belongs to it.
        void Drop()
        {
            plan.Clear();
            Props.Clear();
            acting = false;
            step = null;
        }

        double Between(double low, double high) { return high <= low ? (low + high) / 2 : low + random.NextDouble() * (high - low); }

        Native.RECT Work { get { return around.ScreenAt(X, Y - 1).Work; } }

        // ---- held by the mouse

        public void PickUp()
        {
            Held = true;
            Drop();
            tick = 0;
            chase = hold = 0;
            Place = Place.Air;
            footX = around.Cursor.X;
            footSpeed = 0;
            FacesRight = false;
        }

        public void LetGo(double throwX, double throwY)
        {
            Held = false;
            Fall(Limit(throwX), Limit(throwY));
        }

        double Limit(double speed) { return Math.Max(-60 * Scale, Math.Min(60 * Scale, speed)); }

        void Hang()
        {
            X = around.Cursor.X;
            Y = around.Cursor.Y + Character.HoldAt * Scale;
            footSpeed = (footSpeed + (X - footX) * 0.1) * 0.8;
            footX += footSpeed;
            double behind = (footX - X) / Scale;
            int lag = behind < -50 ? 0 : behind < -30 ? 1 : behind <= 30 ? 2 : behind <= 50 ? 3 : 4;
            Movement struggle = Character.Movements["Resisting"];
            const int patience = 150;
            if (lag != 2) tick = 0;                                      // it struggles once it hangs still for a while
            Pose = lag == 2 && tick > patience ? struggle.At(tick - patience) : Character.Movements["Pinched" + lag].At(0);
            tick++;
        }

        // ---- naughty: it fetches the mouse and runs off with it

        const int LongestChase = 150, LongestHold = 75;              // six seconds, and three

        int chase, hold;                         // ticks so far, or 0
        bool runsRight;

        public bool Stealing { get { return chase > 0 || hold > 0; } }
        public bool HasMouse { get { return hold > 0; } }
        public int MouseX { get { return (int)X; } }
        public int MouseY { get { return (int)(Y - Character.HoldAt * Scale); } }

        // Not in the middle of a scene.
        public bool Ready { get { return !acting && wanted == null && !Held && !Stealing && !Listening; } }

        public bool Steal()
        {
            if (Held || Listening || Place == Place.Air) return false;
            Fall(0, 0);
            chase = 1;
            return true;
        }

        public void GiveMouseBack()
        {
            chase = hold = 0;
            if (!Held) Fall(0, 0);
        }

        void Rob()
        {
            Native.RECT work = Work;
            if (chase > 0)
            {
                double dx = around.Cursor.X - X, dy = around.Cursor.Y + Character.HoldAt * Scale - Y, far = Math.Sqrt(dx * dx + dy * dy), speed = 16 * Scale;
                Pose = Character.Movements["Jumping"].At(0);
                if (Math.Abs(dx) > speed) FacesRight = dx > 0;
                if (++chase > LongestChase) { GiveMouseBack(); return; }
                if (far > speed) { X += dx / far * speed; Y += dy / far * speed; return; }
                X += dx;
                Y += dy;
                chase = 0;
                hold = 1;
                tick = 0;
                runsRight = work.Right - X > X - work.Left;               // to where there is more room
                return;
            }
            if (++hold > LongestHold) { GiveMouseBack(); return; }
            if (X < work.Left + 40 * Scale) runsRight = true;
            if (X > work.Right - 40 * Scale) runsRight = false;
            FacesRight = runsRight;
            X += (runsRight ? 7 : -7) * Scale;
            Y = Math.Min(work.Bottom, Y + 9 * Scale);
            Pose = Character.Movements[Y < work.Bottom ? "Falling" : "Run"].At(tick++);
        }

        // ---- in the air

        public void Fall(double vx, double vy)
        {
            Drop();
            Place = Place.Air;
            window = IntPtr.Zero;
            landed = null;
            speedX = vx;
            speedY = vy;
            tick = 0;
            if (Math.Abs(vx) > 1) FacesRight = vx > 0;
        }

        void JumpTo(double x, double y, Action then)
        {
            Fall(0, 0);
            jumpX = x;
            jumpY = y;
            landed = then;
            FacesRight = x > X;
        }

        void Fly()
        {
            Native.RECT work = Work;
            if (landed != null)
            {
                double dx = jumpX - X, dy = jumpY - Y - Math.Abs(dx) / 2, far = Math.Sqrt(dx * dx + dy * dy), speed = 20 * Scale;
                Pose = Character.Movements["Jumping"].At(tick++);
                if (far <= speed || tick > 250)
                {
                    Action then = landed;
                    X = jumpX;
                    Y = jumpY;
                    landed = null;
                    then();
                    return;
                }
                X += speed * dx / far;
                Y += speed * dy / far;
                return;
            }

            Pose = Character.Movements["Falling"].At(tick++);
            speedX -= speedX * 0.05;
            speedY += 2 * Scale - speedY * 0.1;
            double before = Y;
            X += speedX;
            Y += speedY;

            if (speedY > 0 && OnWindows)
                foreach (OpenWindow w in around.Windows)
                    if (before <= w.Place.Top && Y >= w.Place.Top && Usable(w, work) && around.TopShows(w, X)) { StandOn(w); Land(); return; }
            if (Y >= work.Bottom)
            {
                X = Math.Max(work.Left, Math.Min(work.Right, X));
                Y = work.Bottom;
                Place = Place.Floor;
                Land();
            }
            else if (X <= work.Left || X >= work.Right)
            {
                bool left = X <= work.Left;
                if (Y < work.Top + 100 * Scale) { X = left ? work.Left + 1 : work.Right - 1; speedX = 0; return; }        // too high to hold on
                Hold(left);
                plan.Enqueue(new Step { Movement = "GrabWall", Ticks = 60 });
            }
        }

        void Land() { plan.Enqueue(new Step { Movement = "Bouncing", Ticks = Character.Movements["Bouncing"].Length }); }

        void Hold(bool left)
        {
            Place = left ? Place.LeftWall : Place.RightWall;
            X = left ? Work.Left : Work.Right;
            FacesRight = !left;
        }

        // There must be room to stand between the window and the top of the screen.
        bool Usable(OpenWindow w, Native.RECT work) { return w.Place.Top > work.Top + 100 * Scale && w.Place.Top < work.Bottom - 20 * Scale; }

        void StandOn(OpenWindow w)
        {
            Place = Place.Window;
            window = w.Handle;
            windowPlace = w.Place;
            Y = w.Place.Top;
        }

        // ---- on something

        // Stays on what it is on while that moves. Falls when it is gone.
        bool StillThere()
        {
            Native.RECT work = Work;
            switch (Place)
            {
                case Place.Floor:
                    if (Y < work.Bottom - 1) { Fall(0, 0); return false; }          // the taskbar went away
                    Y = work.Bottom;
                    X = Math.Max(work.Left, Math.Min(work.Right, X));
                    return true;
                case Place.LeftWall: X = work.Left; return true;
                case Place.RightWall: X = work.Right; return true;
                case Place.Ceiling: Y = work.Top; return true;
                default:
                    Native.RECT now;
                    OpenWindow w = around.Windows.Find(o => o.Handle == window);
                    if (!OnWindows || w == null || !Native.GetWindowRect(window, out now)) { Fall(0, 0); return false; }
                    double dx = now.Left - windowPlace.Left, dy = now.Top - windowPlace.Top;
                    w.Place = windowPlace = now;
                    if (Math.Abs(dx) > 150 * Scale || Math.Abs(dy) > 150 * Scale) { Fall(dx > 0 ? -5 : 5, 0); return false; }     // shaken off
                    X += dx;
                    Y = now.Top;
                    if (step != null && !double.IsNaN(step.Target)) step.Target += dx;
                    if (!Usable(w, work) || !around.TopShows(w, X)) { Fall(0, 0); return false; }
                    return true;
            }
        }

        public void Tick()
        {
            foreach (Prop p in Props) { p.Age++; p.X += p.Speed; }
            if (Held) { Hang(); return; }
            if (Stealing) { Rob(); return; }
            if (Place == Place.Air) { Fly(); return; }
            if (!StillThere()) return;

            if (step == null)
            {
                if (plan.Count == 0) Decide();
                if (Place == Place.Air || plan.Count == 0) return;                   // it decided to jump or to fall
                step = plan.Dequeue();
                tick = 0;
                if (step.Begin != null) step.Begin();
                if (step == null || Place == Place.Air) return;                      // that can end the scene
                if (!double.IsNaN(step.Target) && (Place == Place.Floor || Place == Place.Window || Place == Place.Ceiling)) FacesRight = step.Target > X;
            }

            Movement movement = Character.Movements[step.Movement];
            Pose = movement.At(tick++);
            bool done = tick >= (double.IsNaN(step.Target) ? step.Ticks : LongestStep);
            if (Place == Place.LeftWall || Place == Place.RightWall)
            {
                if (!double.IsNaN(step.Target))
                {
                    double way = step.Target < Y ? 1 : -1, next = Y + Pose.SpeedY * way * Scale;
                    if ((way > 0 && next <= step.Target) || (way < 0 && next >= step.Target)) { next = step.Target; done = true; }
                    Y = next;
                }
            }
            else
            {
                double next = X + (FacesRight ? -Pose.SpeedX : Pose.SpeedX) * Scale;
                if (!double.IsNaN(step.Target) && (FacesRight ? next >= step.Target : next <= step.Target)) { next = step.Target; done = true; }
                X = next;
            }
            if (!done) return;
            Action then = step.Then;
            step = null;
            if (then != null) then();
        }

        // ---- what to do next

        void Do(string movement, double low, double high) { plan.Enqueue(new Step { Movement = movement, Ticks = (int)Between(low, high) }); }

        void Go(string movement, double target, Action then = null) { plan.Enqueue(new Step { Movement = movement, Target = target, Then = then }); }

        // ---- scenes. Each is a list of steps; Decide goes on when the list is empty.

        public static readonly string[,] Scenes =
        {
            { "fish", "Go fishing" }, { "castle", "Build a sandcastle" }, { "bottle", "Find a message in a bottle" }, { "raft", "Work on the raft" }, { "campfire", "Make a campfire" },
            { "ship", "Look for ships" }, { "exercise", "Exercise" }, { "tea", "Have some tea" }, { "rain", "Walk in the rain" }, { "dance", "Dance" }, { "nap", "Take a nap" }
        };

        // What the calendar has for today, or null.
        public static string Season(DateTime day)
        {
            if (day.Month == 12 && day.Day <= 26) return "tree";
            if ((day.Month == 12 && day.Day == 31) || (day.Month == 1 && day.Day == 1)) return "fireworks";
            if (day.Month == 10 && day.Day == 31) return "pumpkin";
            if (day.Month == 2 && day.Day == 14) return "hearts";
            return null;
        }

        // Plays a scene now, or after it has come down to where that is possible.
        public bool Perform(string scene)
        {
            if (Held || Stealing || Listening) return false;
            wanted = scene;
            if (Place != Place.Air) Drop();
            return true;
        }

        void Act(string movement, int ticks, Action begin = null) { plan.Enqueue(new Step { Movement = movement, Ticks = ticks, Begin = begin }); }

        Prop Hold(string name, double forward, double down)
        {
            var p = new Prop { Name = name, Follows = true, X = forward, Y = down };
            Props.Add(p);
            return p;
        }

        // Stands on the ground, that far in front of the character.
        Prop Set(string name, double forward)
        {
            var p = new Prop { Name = name, X = X + (FacesRight ? forward : -forward) * Scale, Y = Y, FacesRight = FacesRight };
            Props.Add(p);
            return p;
        }

        void Swap(string name, double forward, string old)
        {
            Prop p = Props.Find(o => o.Name == old);
            if (p == null) Set(name, forward);
            else p.Name = name;
        }

        void Gone(string name) { Props.RemoveAll(p => p.Name == name); }

        string OneOf(params string[] lines) { return lines[random.Next(lines.Length)]; }

        // Where the screen has room in front of it for what it is going to do.
        void FaceRoom(Native.RECT work) { FacesRight = X - work.Left < work.Right - X; }

        void Stage(string scene)
        {
            Native.RECT work = Work;
            bool needsFloor = scene != "nap" && scene != "dance" && scene != "fish" && !Reactions.Lines.ContainsKey(scene);
            if (Place == Place.LeftWall || Place == Place.RightWall || Place == Place.Ceiling || (Place == Place.Window && needsFloor))
            {
                if (Place == Place.LeftWall) X += 1;
                else if (Place == Place.RightWall) X -= 1;
                else Y += Place == Place.Ceiling ? 80 * Scale : 1;
                Fall(0, 0);
                wanted = scene;                                                       // after the landing
                return;
            }
            acting = true;
            if (Place == Place.Floor)
            {
                FaceRoom(work);
                double inside = Math.Max(work.Left + 90 * Scale, Math.Min(work.Right - 90 * Scale, X));
                if (inside != X) Go("Walk", inside);                                  // into sight first
            }
            switch (scene)
            {
                case "fish":
                    string rod = "rod";
                    double reach = 74, low = 0;
                    if (Place == Place.Window)
                    {
                        FacesRight = X - windowPlace.Left > windowPlace.Right - X;     // over the nearest edge
                        Go("Walk", FacesRight ? windowPlace.Right - 40 * Scale : windowPlace.Left + 40 * Scale);
                        rod = "rodlong";
                        low = 64;
                    }
                    Act("Fish", random.Next(150, 300), delegate { if (rod == "rod") Set("pond", 100); Hold(rod, reach, low); });
                    Act("Tug", 50);
                    string caught = OneOf("boot", "fishy", "duck");
                    Act("Cheer", 70, delegate
                    {
                        Gone(rod);
                        Hold(caught, 44, -36);
                        Speak(caught == "boot" ? OneOf("A boot. Size 42. Again.", "Who keeps losing boots in there?") : caught == "duck" ? "It squeaks! I'm keeping it." : OneOf("Got one! ...I'll put it back.", "This big! You saw it!"));
                    });
                    break;
                case "castle":
                    Act("Build", 70);
                    Act("Build", 70, () => Set("castle1", 62));
                    Act("Build", 70, () => Swap("castle2", 62, "castle1"));
                    Act("Cheer", 40, () => Swap("castle3", 62, "castle2"));
                    Act("Sit", 60);
                    if (random.Next(2) == 0)
                    {
                        Act("Scare", 40, delegate { Prop p = Set("wave", 230); p.Speed = (FacesRight ? -4.5 : 4.5) * Scale; p.FacesRight = !FacesRight; });
                        Act("Scare", 26, () => Gone("castle3"));
                        Act("Sad", 90, delegate { Gone("wave"); Speak(OneOf("The sea has no respect for architecture.", "That was three bedrooms!")); });
                    }
                    else
                    {
                        Act("Spy", 50, delegate { Prop p = Set("crab", 250); p.Speed = (FacesRight ? -2 : 2) * Scale; });
                        Act("Stand", 45);
                        Act("Wave", 70, delegate { Props.FindAll(p => p.Name == "crab").ForEach(p => p.Speed = 0); Speak(OneOf("A tenant! The rent is one pebble.", "Welcome home, crab.")); });
                    }
                    break;
                case "bottle":
                    Act("Spy", 90, delegate { Prop p = Set("bottle", 230); p.Speed = (FacesRight ? -2 : 2) * Scale; });
                    Act("Build", 24, () => Props.ForEach(p => p.Speed = 0));
                    Act("Read", 150, delegate
                    {
                        Hold("paper", 40, 0);
                        Speak("It says: \"" + OneOf("Send snacks.", "You have won a free bottle.", "Please return this bottle.", "Wrong island, sorry.", "Turn over.", "Drink more water. Not this water.") + "\"");
                    });
                    break;
                case "raft":
                    int stage = Math.Max(1, Math.Min(5, RaftGrows()));
                    Act("Build", 110, delegate { if (stage > 1) Set("raft" + (stage - 1), 104); });
                    Act("Cheer", 60, delegate
                    {
                        Gone("raft" + (stage - 1));
                        Set("raft" + stage, 104);
                        Speak(stage == 1 ? "Day one. I have a log." : stage == 2 ? "Two logs. Practically a yacht." : stage == 3 ? "Rope! It holds together now." : stage == 4 ? "A mast. Or a flagpole. We'll see." : "She's ready. Goodbye, desktop!");
                    });
                    if (stage < 5) { Act("Sit", 80); break; }
                    double shore = X, far = FacesRight ? Math.Min(work.Right - 30 * Scale, X + 700 * Scale) : Math.Max(work.Left + 30 * Scale, X - 700 * Scale);
                    Act("Sit", 10, delegate { Props.Clear(); Hold("raft5", 0, 6); });
                    Go("Sail", far);
                    Act("Sit", 70, () => Speak(OneOf("I forgot my toothbrush.", "It's just more desktop out here.", "I miss my taskbar.")));
                    Go("Sail", shore);
                    Act("Sad", 60, delegate { Props.Clear(); Speak("I'll build a better one."); });
                    break;
                case "campfire":
                    Act("Build", 60);
                    Act("Fish", random.Next(250, 400), delegate { Set("fire", 84); Hold("stick", 70, 0); });
                    Act("Sip", 60, delegate { Gone("stick"); Speak(OneOf("Perfectly burnt.", "Don't tell the fan.", "Cosy.")); });
                    break;
                case "ship":
                    Act("Spy", 70, () => Hold("spyglass", 40, 7));
                    Act("Wave", 170, delegate
                    {
                        Props.Clear();
                        Prop p = Set("ship", 0);
                        bool right = random.Next(2) == 0;
                        p.X = right ? Math.Max(work.Left, X - 420 * Scale) : Math.Min(work.Right, X + 420 * Scale);
                        p.Speed = (right ? 5 : -5) * Scale;
                        Speak("Over here! OVER HERE!");
                    });
                    Act("Sad", 90, delegate { Props.Clear(); Speak(OneOf("They waved back. That's something.", "Next time I'll bring a bigger flag.")); });
                    break;
                case "exercise":
                    Act("PushUp", 160);
                    double there = FacesRight ? Math.Min(work.Right - 70 * Scale, X + 420 * Scale) : Math.Max(work.Left + 70 * Scale, X - 420 * Scale), back = X;
                    Go("Run", there);
                    Go("Run", back);
                    Act("Sweat", 90, delegate { Hold("sweat", 0, 0); Speak(OneOf("Eight! That's nearly ten.", "I feel stronger already. No, wait. Tired.")); });
                    break;
                case "tea": Act("Sip", random.Next(180, 300), () => Hold("mug", 36, -2)); break;
                case "rain":
                    Action shelter = delegate { if (Props.Count == 0) { Hold("rain", 0, -92); Hold("umbrella", 26, -18); } };
                    Act("Stand", 50, shelter);
                    Go("Walk", Between(work.Left + 100 * Scale, work.Right - 100 * Scale));
                    Act("Stand", 40, () => Speak(OneOf("Of course. Indoors, too.", "Who opened a cloud?")));
                    break;
                case "dance": Act("Dance", random.Next(140, 260), () => Hold("notes", 0, -20)); break;
                case "nap": Act("Yawn", 40); Act("Sleep", Away ? 1500 : random.Next(300, 600), () => Hold("zzz", -20, -14)); break;
                case "tree": Act("Build", 60); Act("Cheer", 120, delegate { Set("tree", 80); Speak(OneOf("Happy holidays!", "I hung every ball myself.")); }); Act("Sit", 120); break;
                case "fireworks": Act("Cheer", 170, delegate { Set("fireworks", 90); Set("fireworks", -90).Age = 14; Speak("Happy New Year!"); }); break;
                case "pumpkin": Act("Build", 60); Act("Scare", 90, delegate { Set("pumpkin", 74); Speak("Boo! Did I scare you? I scared me."); }); Act("Sit", 80); break;
                case "hearts": Act("Dance", 150, delegate { Hold("hearts", 0, -30); Speak("You are my favourite user."); }); break;

                // ---- something happened on the PC. The words come from Reactions.
                case "music": Act("Dance", 300, () => Hold("notes", 0, -20)); break;
                case "back": Act("Wave", 80); break;
                case "busy": Act("Sweat", 200, delegate { Set("fan", 84); Hold("sweat", 0, 0); }); break;
                case "crowded": Act("Scare", 90); break;
                case "lowbattery": Act("Yawn", 40, () => Set("battery", 70)); Act("Sad", 120); break;
                case "plugged": Act("Cheer", 90, () => Set("plug", 78)); break;
                case "unplugged": Act("Spy", 90); break;
                case "drivein": Act("Spy", 20, () => Set("drive", 74)); Act("Cheer", 70); break;
                case "driveout": Act("Wave", 80); break;
                case "offline": Act("Scare", 70, () => Set("cable", 86)); Act("Sad", 100); break;
                case "online": Act("Cheer", 80); break;
                case "download":
                    Act("Spy", 26, delegate { Set("parcel", 80); });
                    Act("Cheer", 90);
                    break;
                case "bin": Act("Build", 90, () => Hold("broom", 44, 0)); Act("Cheer", 40, Props.Clear); break;
                case "notice": Act("Spy", 30, () => Set("bell", 76)); Act("Wave", 80); break;
                case "frozen": Act("Scare", 60, () => Set("ice", 86)); Act("Spy", 110); break;
                case "thawed": Act("Cheer", 80); break;
                case "hour": Act("Ring", 70, () => Hold("ding", 0, -10)); break;
                case "late": Act("Yawn", 100); break;
            }
        }

        void Decide()
        {
            Native.RECT work = Work;
            double edge = 64 * Scale, luck = random.NextDouble();
            Props.Clear();
            acting = false;
            if (!Listening && Away && wanted == null) wanted = "nap";
            if (!Listening && wanted != null)
            {
                string scene = wanted;
                wanted = null;
                Stage(scene);
                return;
            }
            if (Listening)
            {
                wanted = null;
                string still = Place == Place.Floor ? "Sit" : Place == Place.Window ? "SitWithLegsDown" : Place == Place.Ceiling ? "GrabCeiling" : "GrabWall";
                Do(still, 50, 50);
                return;
            }
            switch (Place)
            {
                case Place.Floor:
                    if (luck < 0.20) Go("Walk", Between(work.Left + edge, work.Right - edge));
                    else if (luck < 0.28) { Go("Run", Between(work.Left + edge, work.Right - edge)); if (random.Next(3) == 0) Do("Tripping", 30, 30); }
                    else if (luck < 0.33) Go("Creep", X + Between(-200, 200) * Scale);
                    else if (luck < 0.38) Do("Sprawl", 200, 500);
                    else if (luck < 0.60) ClimbAWall(work);
                    else if (luck < 0.74 && JumpOntoWindow(work)) return;
                    else Rest();
                    break;
                case Place.Window:
                    double left = windowPlace.Left + 20 * Scale, right = windowPlace.Right - 20 * Scale;
                    if (luck < 0.35) Go("Walk", Between(left, right));
                    else if (luck < 0.60) { Do("SitWithLegsDown", 60, 120); Do("SitAndDangleLegs", 200, 400); }
                    else if (luck < 0.72)
                    {
                        bool toLeft = random.Next(2) == 0;                          // off the edge
                        Go("Walk", toLeft ? windowPlace.Left - 10 : windowPlace.Right + 10);
                    }
                    else Rest();
                    break;
                case Place.LeftWall:
                case Place.RightWall:
                    bool atLeft = Place == Place.LeftWall;
                    if (luck < 0.25) Do("GrabWall", 100, 300);
                    else if (luck < 0.55) Go("ClimbWall", Between(work.Top + 130 * Scale, work.Bottom - 20 * Scale));
                    else if (luck < 0.85) Go("ClimbWall", work.Top + 100 * Scale, delegate
                    {
                        Place = Place.Ceiling;
                        Y = Work.Top;
                        X = atLeft ? Work.Left + edge / 2 : Work.Right - edge / 2;
                    });
                    else { X += atLeft ? 1 : -1; Fall(atLeft ? 6 * Scale : -6 * Scale, 0); }
                    break;
                case Place.Ceiling:
                    if (luck < 0.30) Do("GrabCeiling", 100, 300);
                    else if (luck < 0.75) Go("ClimbCeiling", Between(work.Left + edge, work.Right - edge));
                    else { Y += Character.Movements["Falling"].At(0).AnchorY * Scale * 0.6; Fall(0, 0); }
                    break;
            }
        }

        void Rest()
        {
            switch (random.Next(8))
            {
                case 5: Do("Yawn", 60, 60); Do("Sprawl", 100, 250); break;
                case 6: Do("Wave", 60, 100); break;
                case 7: Do("Cheer", 24, 48); Do("Stand", 40, 100); break;
                case 0: Do("Stand", 100, 300); break;
                case 1: Do("Sit", 200, 500); break;
                case 2: Do("Sit", 40, 80); Do("SitAndSpinHeadAction", 40, 40); Do("Sit", 40, 120); break;
                default:
                    FacesRight = around.Cursor.X > X;                                 // it watches the mouse
                    Do(around.Cursor.Y < Y - 300 * Scale ? "SitAndLookUp" : "Sit", 100, 300);
                    break;
            }
        }

        void ClimbAWall(Native.RECT work)
        {
            bool left = X - work.Left < work.Right - X;
            Go(random.Next(2) == 0 ? "Walk" : "Run", left ? work.Left : work.Right, delegate
            {
                Hold(left);
                Go("ClimbWall", Between(Work.Top + 130 * Scale, Work.Bottom - 150 * Scale));
            });
        }

        bool JumpOntoWindow(Native.RECT work)
        {
            if (!OnWindows) return false;
            foreach (OpenWindow each in around.Windows.OrderBy(o => random.Next()))
            {
                OpenWindow w = each;
                double x = Between(Math.Max(w.Place.Left, work.Left) + 30 * Scale, Math.Min(w.Place.Right, work.Right) - 30 * Scale);
                if (x < work.Left || x > work.Right || w.Place.Top >= Y - 30 * Scale || !Usable(w, work) || !around.TopShows(w, x)) continue;
                JumpTo(x, w.Place.Top, delegate
                {
                    // The window may have moved during the jump.
                    OpenWindow now = around.Windows.Find(o => o.Handle == w.Handle);
                    if (now != null && Math.Abs(now.Place.Top - Y) < 30 * Scale && around.TopShows(now, X)) StandOn(now);
                    else Fall(0, 0);
                });
                return true;
            }
            return false;
        }

        // Stops what it does, to listen or to say something.
        public void Attend()
        {
            if (Held || Stealing || Place == Place.Air) return;
            Drop();
        }

        // A little show, of its own accord.
        public void Play()
        {
            if (Held || Stealing || Listening || Place != Place.Floor) return;
            switch (random.Next(3))
            {
                case 0: Call(); break;
                case 1:
                    Attend();
                    Go("Run", Between(Work.Left + 100 * Scale, Work.Right - 100 * Scale));
                    Do("Tripping", 30, 30);
                    Do("Sprawl", 40, 80);
                    break;
                default:
                    Attend();
                    for (int i = 0; i < 3; i++) Do("SitAndSpinHeadAction", 40, 40);
                    Do("Bouncing", 8, 8);
                    break;
            }
        }

        // Comes to the mouse, along the floor.
        public void Call()
        {
            if (Held || Stealing || Listening || Place == Place.Air) return;
            double target = around.Cursor.X;
            if (Place != Place.Floor)
            {
                if (Place == Place.LeftWall) X += 1;
                if (Place == Place.RightWall) X -= 1;
                if (Place == Place.Ceiling) Y += 80 * Scale;
                if (Place == Place.Window) Y += 1;                                    // past the edge that it stood on
                Fall(0, 0);
                return;
            }
            Drop();
            Native.RECT work = Work;
            Go("Run", Math.Max(work.Left + 20, Math.Min(work.Right - 20, target)));
            Do("SitAndLookUp", 100, 200);
        }
    }

    // ------------------------------------------------------- on the desktop

    // Shows one prop. Clicks go through it.
    public class PropWindow : Window
    {
        readonly Image image = new Image { Stretch = Stretch.Fill, RenderTransformOrigin = new Point(0.5, 0.5) };
        readonly double dpi;
        IntPtr handle;

        public PropWindow(double dpi)
        {
            this.dpi = dpi;
            Title = "Prop";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = null;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            IsHitTestVisible = false;
            Topmost = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = Top = -10000;
            Width = Height = 128;
            Content = image;
            SourceInitialized += delegate
            {
                const int ClickThrough = 0x20, ToolWindow = 0x80, NoActivate = 0x08000000;
                handle = new WindowInteropHelper(this).Handle;
                Native.SetWindowLong(handle, -20, Native.GetWindowLong(handle, -20) | ClickThrough | ToolWindow | NoActivate);
            };
        }

        public void Show(Prop p, Mind mind)
        {
            image.Source = Stuff.Image(p.Name, p.Age);
            double size = 128 * mind.Scale / dpi;
            if (Width != size) Width = Height = size;
            bool right = p.Follows ? mind.FacesRight : p.FacesRight, flipped = image.RenderTransform is ScaleTransform;
            if (flipped != right) image.RenderTransform = right ? (Transform)new ScaleTransform(-1, 1) : Transform.Identity;
            double x = p.Follows ? mind.X + (mind.FacesRight ? p.X : -p.X) * mind.Scale : p.X, y = p.Follows ? mind.Y + p.Y * mind.Scale : p.Y;
            if (!IsVisible) Show();
            const uint NoSize = 1, NoOrder = 4, NoActivate = 0x10;
            Native.SetWindowPos(handle, IntPtr.Zero, (int)Math.Round(x - 64 * mind.Scale), (int)Math.Round(y - 128 * mind.Scale), 0, 0, NoSize | NoOrder | NoActivate);
        }
    }

    // The small window that shows one character. Only the drawn parts can be clicked.
    public class CharacterWindow : Window
    {
        public readonly Mind Mind;
        readonly Desktop desktop;
        readonly Image image = new Image { Stretch = Stretch.Fill, RenderTransformOrigin = new Point(0.5, 0.5) };
        readonly double dpi;
        IntPtr handle;
        int lastX = int.MinValue, lastY;
        double throwX, throwY, grabX, grabY;
        bool pressed;                                                                 // held down, but not moved yet
        public readonly Bubble Bubble;
        readonly List<PropWindow> props = new List<PropWindow>();                     // reused from scene to scene
        public Native.RECT Box;                                                       // where the picture is on the screen

        public CharacterWindow(Desktop desktop, Mind mind, double dpi)
        {
            this.desktop = desktop;
            this.dpi = dpi;
            Mind = mind;
            Bubble = new Bubble(desktop, this, dpi);
            mind.Speak = line => Bubble.Say(line, false);
            Closed += delegate
            {
                Bubble.Close();
                props.ForEach(p => p.Close());
            };
            IsVisibleChanged += delegate { if (!IsVisible) props.ForEach(p => p.Hide()); };
            Title = mind.Character.Name;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = null;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = Top = -10000;                                                      // until the first tick
            Width = Height = 128;
            AllowDrop = true;
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            Content = image;

            SourceInitialized += delegate
            {
                const int ToolWindow = 0x80, NoActivate = 0x08000000;                 // not in Alt+Tab, never takes the keyboard
                handle = new WindowInteropHelper(this).Handle;
                Native.SetWindowLong(handle, -20, Native.GetWindowLong(handle, -20) | ToolWindow | NoActivate);
            };
            MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                if (!CaptureMouse()) return;
                throwX = throwY = 0;
                Native.POINT p = desktop.Around.Cursor;
                grabX = p.X;
                grabY = p.Y;
                pressed = true;
                e.Handled = true;
            };
            MouseLeftButtonUp += delegate
            {
                bool click = pressed && !Mind.Held;
                pressed = false;
                ReleaseMouseCapture();
                if (click) Bubble.Talk();
            };
            LostMouseCapture += delegate
            {
                pressed = false;
                if (Mind.Held) Mind.LetGo(throwX, throwY);
            };
            MouseRightButtonUp += delegate(object s, MouseButtonEventArgs e)
            {
                e.Handled = true;
                Native.SetForegroundWindow(handle);                                   // so that a click elsewhere closes the menu
                ContextMenu = desktop.Menu(this);
                ContextMenu.IsOpen = true;
            };
            DragOver += delegate(object s, DragEventArgs e)
            {
                e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            Drop += delegate(object s, DragEventArgs e)
            {
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files != null) desktop.Import(files, null);
                e.Handled = true;
            };
        }

        public void Tick()
        {
            if (ContextMenu != null && ContextMenu.IsOpen) return;                    // it waits while its menu is open
            if (pressed && !Mind.Held && Math.Abs(desktop.Around.Cursor.X - grabX) + Math.Abs(desktop.Around.Cursor.Y - grabY) > 5) Mind.PickUp();
            if (Mind.Held)
            {
                Native.POINT p = desktop.Around.Cursor;                              // the throw follows the last movements of the mouse
                throwX = throwX * 0.5 + (p.X - grabX) * 0.5;
                throwY = throwY * 0.5 + (p.Y - grabY) * 0.5;
                grabX = p.X;
                grabY = p.Y;
            }
            Mind.Tick();
            Show(Mind.Pose);
            while (props.Count < Mind.Props.Count) props.Add(new PropWindow(dpi));
            for (int i = 0; i < props.Count; i++)
                if (i < Mind.Props.Count) props[i].Show(Mind.Props[i], Mind);
                else if (props[i].IsVisible) props[i].Hide();
            Bubble.Follow();
        }

        void Show(Pose pose)
        {
            ImageSource source = Mind.Character.Image(pose.Image);
            if (image.Source != source)
            {
                image.Source = source;
                // The picture is drawn at its size in screen pixels, the window is sized in units of 1/96 inch.
                double w = source.Width * Mind.Scale / dpi, h = source.Height * Mind.Scale / dpi;
                if (Width != w) Width = w;
                if (Height != h) Height = h;
            }
            bool flipped = image.RenderTransform is ScaleTransform;
            if (flipped != Mind.FacesRight) image.RenderTransform = Mind.FacesRight ? (Transform)new ScaleTransform(-1, 1) : Transform.Identity;

            double anchor = Mind.FacesRight ? source.Width - pose.AnchorX : pose.AnchorX;
            int x = (int)Math.Round(Mind.X - anchor * Mind.Scale), y = (int)Math.Round(Mind.Y - pose.AnchorY * Mind.Scale);
            Box = new Native.RECT { Left = x, Top = y, Right = x + (int)(source.Width * Mind.Scale), Bottom = y + (int)(source.Height * Mind.Scale) };
            if (x == lastX && y == lastY) return;
            lastX = x;
            lastY = y;
            const uint NoSize = 1, NoOrder = 4, NoActivate = 0x10;
            Native.SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0, NoSize | NoOrder | NoActivate);
        }

        public void Resize(double scale)
        {
            Mind.Scale = scale;
            image.Source = null;
            lastX = int.MinValue;
        }
    }

    static class Look
    {
        public static readonly Brush Ink = Flat(0x1B1B1B), Faded = Flat(0x5D5D5D), Red = Flat(0xB3261E), Green = Flat(0x1E7A38), Line = Flat(0xE0E0E0),
            Edge = Flat(0xBDBDBD), Ground = Flat(0xF3F3F3), Accent = Flat(0x005FB8), Pale = Flat(0xE8F1FA);
        public static readonly FontFamily Body = new FontFamily("Segoe UI Variable Text, Segoe UI, Arial");

        static Brush Flat(int rgb)
        {
            var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
            brush.Freeze();
            return brush;
        }

        public static TextBlock Text(string text, double size, Brush colour)
        {
            return new TextBlock { Text = text, FontSize = size, Foreground = colour, FontFamily = Body, TextWrapping = TextWrapping.Wrap };
        }

        public static Button Button(string text, bool strong, Action action)
        {
            var button = new Button
            {
                Content = new TextBlock { Text = text }, FontFamily = Body, FontSize = 12, FontWeight = FontWeights.SemiBold, Padding = new Thickness(10, 3, 10, 4), Margin = new Thickness(0, 0, 6, 0),
                Background = strong ? Accent : Brushes.White, Foreground = strong ? Brushes.White : Ink, BorderBrush = strong ? Accent : Edge
            };
            AutomationProperties.SetName(button, text);
            button.Click += delegate { action(); };
            return button;
        }

        public static void Browse(string address)
        {
            try { Process.Start(new ProcessStartInfo(address) { UseShellExecute = true }); }
            catch (System.ComponentModel.Win32Exception) { }     // no browser
        }
    }

    // The speech bubble of one character: for something it says by itself, and for a talk.
    public class Bubble : Window
    {
        const int Remembered = 20;                               // lines of the talk that are sent along

        readonly Desktop desktop;
        readonly CharacterWindow owner;
        readonly double dpi;
        readonly StackPanel content = new StackPanel();
        readonly List<Line> talk = new List<Line>();             // kept until the character leaves
        StackPanel lines;
        ScrollViewer scroller;
        TextBox box;
        DateTime until = DateTime.MaxValue;                      // when a line of its own goes away
        string said;                                             // that line, to refer to in a talk
        bool talking, waiting, closed, saidPrivately;
        IntPtr handle;

        public bool Talking { get { return talking; } }

        public Bubble(Desktop desktop, CharacterWindow owner, double dpi)
        {
            this.desktop = desktop;
            this.owner = owner;
            this.dpi = dpi;
            Title = "Speech bubble";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = null;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = Top = -10000;
            Content = new Border
            {
                Child = content, Background = Brushes.White, BorderBrush = Look.Faded, BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 8, 12, 10), MaxWidth = 300
            };
            SourceInitialized += delegate
            {
                handle = new WindowInteropHelper(this).Handle;
                Native.SetWindowLong(handle, -20, Native.GetWindowLong(handle, -20) | 0x80);           // not in Alt+Tab
            };
            MouseLeftButtonUp += delegate { if (!talking) Talk(); };
            PreviewKeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Escape) { e.Handled = true; Leave(); } };
            Closed += delegate { closed = true; };
        }

        string Me { get { return owner.Mind.Character.Name; } }

        // ---- a line of its own

        // A private line tells something about the PC. It is shown, but never becomes part of what the AI gets.
        public void Say(string text, bool isPrivate)
        {
            if (talking) return;
            content.Children.Clear();
            content.Children.Add(Look.Text(text, 13, Look.Ink));
            content.Children.Add(Look.Text("Click to answer", 10.5, Look.Faded));
            Cursor = Cursors.Hand;
            said = text;
            saidPrivately = isPrivate;
            until = DateTime.Now.AddSeconds(12);
            Show();
            Follow();
        }

        // A line from the AI when that is allowed today, otherwise a built-in one.
        public async void Remark(string builtIn)
        {
            if (talking || waiting) return;
            Settings.Link link = desktop.Settings.For(Me);
            Provider provider = Provider.Find(link.Provider);
            string text = null;
            if (provider != null && provider.Ready && desktop.Settings.SpendRemark())
            {
                string model = desktop.Settings.Model(provider), system = Character(link.About);
                var ask = new List<Line>
                {
                    new Line { Text = "(It is " + DateTime.Now.ToString("dddd HH:mm", CultureInfo.InvariantCulture) + ". Nobody spoke to you. Say one short, playful remark or kind question of your own, at most 15 words.)" }
                };
                waiting = true;
                try { text = await Task.Run(() => provider.Ask(model, system, ask)); }
                catch (Problem) { }                              // no reason to bother anyone with it
                waiting = false;
                if (closed || !owner.IsVisible || owner.Mind.Held || owner.Mind.Stealing) return;
                if (text != null && text.Length > 300) text = null;
            }
            owner.Mind.Attend();
            Say(text ?? builtIn, false);
        }

        // ---- a talk

        public void Talk()
        {
            if (!talking)
            {
                talking = true;
                until = DateTime.MaxValue;
                Cursor = null;
                owner.Mind.Listening = true;
                owner.Mind.Attend();
                Build();
            }
            Show();
            Follow();
            Activate();
            Native.SetForegroundWindow(handle);
            if (box != null) box.Focus();
        }

        void Leave()
        {
            talking = false;
            said = null;
            owner.Mind.Listening = false;
            Hide();
        }

        void Build()
        {
            content.Children.Clear();
            box = null;
            Settings.Link link = desktop.Settings.For(Me);
            Provider provider = Provider.Find(link.Provider);

            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 6), Width = 270 };
            Button close = Look.Button("\u00D7", false, Leave);
            AutomationProperties.SetName(close, "Close the talk");
            close.Margin = new Thickness(0);
            close.Padding = new Thickness(6, 0, 6, 1);
            DockPanel.SetDock(close, Dock.Right);
            top.Children.Add(close);
            TextBlock name = Look.Text(Me, 13, Look.Ink);
            name.FontWeight = FontWeights.SemiBold;
            if (provider != null) name.Inlines.Add(new System.Windows.Documents.Run("  via " + provider.Name) { FontWeight = FontWeights.Normal, FontSize = 11, Foreground = Look.Faded });
            top.Children.Add(name);
            content.Children.Add(top);

            lines = new StackPanel();
            scroller = new ScrollViewer { Content = lines, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
            content.Children.Add(scroller);
            if (said != null) Add(said, true, Look.Ink);

            if (provider == null || !provider.Ready)
            {
                Add(provider == null ? "I can't talk yet. Link me to an AI first." : "I need your key for " + provider.Name + " before I can talk.", true, Look.Ink);
                Button choose = Look.Button("Choose an AI", true, delegate { Leave(); desktop.ShowCharacters(Me); });
                choose.Margin = new Thickness(0, 6, 0, 0);
                choose.HorizontalAlignment = HorizontalAlignment.Left;
                content.Children.Add(choose);
                return;
            }
            foreach (Line line in talk) Add(line.Text, line.Mine, Look.Ink);
            if (talk.Count == 0 && said == null) Add("Hello! What's on your mind?", true, Look.Ink);

            box = new TextBox { FontFamily = Look.Body, FontSize = 13, Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 6, 0, 0), MaxLength = 4000, TextWrapping = TextWrapping.Wrap, MaxHeight = 90 };
            AutomationProperties.SetName(box, "Say something to " + Me);
            box.PreviewKeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                Send();
            };
            content.Children.Add(box);
            TextBlock hint = Look.Text("Enter sends, Esc closes", 10.5, Look.Faded);
            hint.Margin = new Thickness(0, 3, 0, 0);
            content.Children.Add(hint);
        }

        TextBlock Add(string text, bool mine, Brush colour)
        {
            TextBlock block = Look.Text(text, 13, colour);
            lines.Children.Add(new Border
            {
                Child = block, Background = mine ? Look.Ground : Look.Pale, CornerRadius = new CornerRadius(7), Padding = new Thickness(8, 4, 8, 5),
                Margin = new Thickness(mine ? 0 : 30, 0, mine ? 30 : 0, 4), HorizontalAlignment = mine ? HorizontalAlignment.Left : HorizontalAlignment.Right
            });
            scroller.ScrollToEnd();
            return block;
        }

        async void Send()
        {
            string text = box.Text.Trim();
            if (text == "" || waiting) return;
            Settings.Link link = desktop.Settings.For(Me);
            Provider provider = Provider.Find(link.Provider);
            if (provider == null) return;
            string model = desktop.Settings.Model(provider), system = Character(link.About);
            box.Clear();
            Add(text, false, Look.Ink);
            TextBlock answer = Add("...", true, Look.Faded);
            waiting = true;

            talk.Add(new Line { Text = text });
            List<Line> sent = talk.Skip(Math.Max(0, talk.Count - Remembered)).SkipWhile(l => l.Mine).ToList();       // the user speaks first
            string reply = null, failure = null;
            try { reply = await Task.Run(() => provider.Ask(model, system, sent)); }
            catch (Problem e) { failure = e.Message; }
            waiting = false;
            if (reply != null) talk.Add(new Line { Mine = true, Text = reply });
            else talk.RemoveAt(talk.Count - 1);                  // not answered, so it is not part of the talk
            if (closed) return;
            answer.Text = reply ?? failure;
            answer.Foreground = reply == null ? Look.Red : Look.Ink;
            if (reply == null && box != null && box.Text == "") box.Text = text;                // to try again
            scroller.ScrollToEnd();
        }

        string Character(string about)
        {
            return "You are " + Me + ", a small character who lives on the user's Windows desktop. " +
                (about == "" ? "You are cheerful, curious and a little playful." : "This is how the user describes you: " + about) +
                " Your words appear in a small speech bubble, so answer in one to three short sentences of plain text without Markdown, in the user's language." +
                " You cannot see the screen or do anything on the PC; say so if you are asked to." +
                (said == null || saidPrivately ? "" : " You started this talk by saying: \"" + said + "\"");
        }

        // ---- place

        // Above the character, or below it when there is no room.
        public void Follow()
        {
            if (!IsVisible) return;
            if (!talking && DateTime.Now > until) { said = null; Hide(); return; }
            int w = (int)(ActualWidth * dpi), h = (int)(ActualHeight * dpi);
            Native.RECT b = owner.Box, work = desktop.Around.ScreenAt((b.Left + b.Right) / 2, b.Bottom - 1).Work;
            int x = Math.Max(work.Left + 4, Math.Min(work.Right - w - 4, (b.Left + b.Right - w) / 2)), y = b.Top - h + 4;
            if (y < work.Top + 4) y = Math.Min(b.Bottom + 2, work.Bottom - h - 4);
            const uint NoSize = 1, NoOrder = 4, NoActivate = 0x10;
            Native.SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0, NoSize | NoOrder | NoActivate);
        }
    }

    // Loading characters, and linking each of them to an AI provider. The widget manager opens this window too.
    public class CharactersWindow : Window
    {
        readonly Desktop desktop;
        readonly ListBox list = new ListBox { BorderBrush = Look.Line, Padding = new Thickness(2) };
        readonly StackPanel right = new StackPanel { Margin = new Thickness(16, 0, 4, 0) };
        bool filling;

        public CharactersWindow(Desktop desktop)
        {
            this.desktop = desktop;
            Title = "Shimeji characters";
            Icon = Picture();
            Background = Look.Ground;
            FontFamily = Look.Body;
            UseLayoutRounding = true;
            Width = 660;
            Height = 600;
            MinWidth = 560;
            MinHeight = 420;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;

            var left = new DockPanel { Width = 200 };
            var buttons = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            Button load = Look.Button("Load a Shimeji...", true, Load);
            Button browse = Look.Button("Browse shimejis.xyz", false, delegate { Look.Browse(Desktop.Directory); });
            load.Margin = browse.Margin = new Thickness(0, 0, 0, 6);
            buttons.Children.Add(load);
            buttons.Children.Add(browse);
            buttons.Children.Add(Look.Text("You can also drop a pack (.zip, .rar, .7z or folder) here.", 11, Look.Faded));
            DockPanel.SetDock(buttons, Dock.Bottom);
            left.Children.Add(buttons);
            left.Children.Add(list);
            AutomationProperties.SetName(list, "Characters");

            var all = new DockPanel { Margin = new Thickness(16) };
            DockPanel.SetDock(left, Dock.Left);
            all.Children.Add(left);
            all.Children.Add(new ScrollViewer { Content = right, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
            Content = all;

            list.SelectionChanged += delegate { if (!filling) Draw(); };
            AllowDrop = true;
            Drop += delegate(object s, DragEventArgs e)
            {
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files != null) desktop.Import(files, Fill);
            };
        }

        static ImageSource Picture() { return DesktopShimeji.Character.Load(DesktopShimeji.Character.BuiltIn).Image("shime1.png"); }

        string Selected { get { var item = list.SelectedItem as ListBoxItem; return item == null ? null : (string)item.Tag; } }

        // Fills the list and selects one character.
        public void Fill(string select)
        {
            select = select ?? Selected ?? DesktopShimeji.Character.BuiltIn;
            filling = true;
            list.Items.Clear();
            foreach (string name in new[] { DesktopShimeji.Character.BuiltIn }.Concat(Packs.Installed()))
            {
                var line = new StackPanel { Orientation = Orientation.Horizontal };
                line.Children.Add(new Image { Width = 36, Height = 36, Margin = new Thickness(0, 0, 8, 0), Source = desktop.Picture(name) });
                var text = new TextBlock { Text = name, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 125 };
                line.Children.Add(text);
                var item = new ListBoxItem { Content = line, Tag = name };
                AutomationProperties.SetName(item, name);
                list.Items.Add(item);
                if (name == select) list.SelectedItem = item;
            }
            if (list.SelectedItem == null) list.SelectedIndex = 0;
            filling = false;
            Draw();
        }

        void Load()
        {
            var dialog = new OpenFileDialog
            {
                Title = "Choose a Shimeji character pack", Filter = "Character packs (*.zip;*.rar;*.7z)|*.zip;*.rar;*.7z", Multiselect = true
            };
            if (dialog.ShowDialog(this) == true) desktop.Import(dialog.FileNames, Fill);
        }

        // ---- the chosen character

        StackPanel Group(string title)
        {
            var inner = new StackPanel();
            TextBlock head = Look.Text(title, 13.5, Look.Ink);
            head.FontWeight = FontWeights.SemiBold;
            head.Margin = new Thickness(0, 0, 0, 6);
            inner.Children.Add(head);
            right.Children.Add(new Border
            {
                Child = inner, Background = Brushes.White, BorderBrush = Look.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
                Padding = new Thickness(14, 10, 14, 12), Margin = new Thickness(0, 0, 0, 8)
            });
            return inner;
        }

        static void Label(StackPanel to, string text)
        {
            TextBlock label = Look.Text(text, 12, Look.Faded);
            label.Margin = new Thickness(0, 6, 0, 3);
            to.Children.Add(label);
        }

        void Draw()
        {
            right.Children.Clear();
            string name = Selected;
            if (name == null) return;
            Settings settings = desktop.Settings;
            Settings.Link link = settings.For(name);

            StackPanel desk = Group(name);
            int here = desktop.Characters.Count(c => c.Mind.Character.Name == name);
            desk.Children.Add(Look.Text(here == 0 ? "Not on the desktop." : here == 1 ? "On the desktop." : here + " on the desktop.", 12, Look.Faded));
            var row = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            row.Children.Add(Look.Button("Add to the desktop", here == 0, delegate { desktop.Add(name); Draw(); }));
            if (here > 0 && desktop.Characters.Count > 1) row.Children.Add(Look.Button("Send away", false, delegate { desktop.SendAway(desktop.Characters.Last(c => c.Mind.Character.Name == name)); Draw(); }));
            if (name != DesktopShimeji.Character.BuiltIn) row.Children.Add(Look.Button("Delete...", false, delegate { desktop.DeletePack(name); Fill(null); }));
            desk.Children.Add(row);

            StackPanel ai = Group("Link to an AI");
            var providers = new ComboBox { FontSize = 13 };
            AutomationProperties.SetName(providers, "AI provider");
            providers.Items.Add("None");
            foreach (Provider p in Provider.All) providers.Items.Add(p.Name);
            Provider provider = Provider.Find(link.Provider);
            providers.SelectedIndex = provider == null ? 0 : Array.IndexOf(Provider.All, provider) + 1;
            providers.SelectionChanged += delegate
            {
                link.Provider = providers.SelectedIndex <= 0 ? "" : Provider.All[providers.SelectedIndex - 1].Id;
                settings.Preferred = link.Provider;               // also for the ones that are loaded later
                settings.Save();
                Dispatcher.BeginInvoke(new Action(Draw));
            };
            ai.Children.Add(providers);
            if (provider == null)
            {
                TextBlock none = Look.Text("Choose one to talk with " + name + ": click the character on the desktop and type.", 12, Look.Faded);
                none.Margin = new Thickness(0, 6, 0, 0);
                ai.Children.Add(none);
            }
            else DrawLink(ai, provider);

            Label(ai, "What is " + name + " like? (optional)");
            var about = new TextBox { Text = link.About, FontSize = 13, Padding = new Thickness(6, 4, 6, 4), MaxLength = 1000, TextWrapping = TextWrapping.Wrap, MinHeight = 48, MaxHeight = 110, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            AutomationProperties.SetName(about, "What " + name + " is like");
            about.TextChanged += delegate { link.About = Settings.OneLine(about.Text); };
            about.LostKeyboardFocus += delegate { settings.Save(); };
            Closing += delegate { settings.Save(); };
            ai.Children.Add(about);

            StackPanel life = Group("All characters");
            Label(life, "Say or do something by themselves");
            string[] often = { "off", "sometimes", "often" };
            var checkIns = new ComboBox { FontSize = 13 };
            AutomationProperties.SetName(checkIns, "Say or do something by themselves");
            foreach (string text in new[] { "Never", "Now and then (every 5 to 15 minutes)", "Often (every 1 to 4 minutes)" }) checkIns.Items.Add(text);
            checkIns.SelectedIndex = Array.IndexOf(often, settings.CheckIns);
            checkIns.SelectionChanged += delegate { desktop.SetCheckIns(often[checkIns.SelectedIndex]); };
            life.Children.Add(checkIns);
            Label(life, "Play little stories");
            var stories = new ComboBox { FontSize = 13 };
            AutomationProperties.SetName(stories, "Play little stories");
            foreach (string text in new[] { "Never", "Now and then (every 4 to 10 minutes)", "Often (every 1 to 3 minutes)" }) stories.Items.Add(text);
            stories.SelectedIndex = Array.IndexOf(often, settings.Stories);
            stories.SelectionChanged += delegate { desktop.SetStories(often[stories.SelectedIndex]); };
            life.Children.Add(stories);
            var react = new CheckBox { Content = "React to what happens on this PC", IsChecked = settings.React, FontSize = 13, Margin = new Thickness(0, 10, 0, 0) };
            react.Click += delegate { desktop.SetReact(react.IsChecked == true); };
            life.Children.Add(react);
            life.Children.Add(new TextBlock { Text = "Such as a low battery, music, a USB drive, a notification or a program that stopped responding. It does not read notifications. This stays on the PC and is never sent to the AI.", FontSize = 11, Foreground = Look.Faded, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap });
            var remarks = new CheckBox { Content = "Let the linked AI make some of these remarks", IsChecked = settings.AiRemarks, FontSize = 13, Margin = new Thickness(0, 8, 0, 0) };
            var limit = new ComboBox { FontSize = 12, MinWidth = 60, IsEnabled = settings.AiRemarks };
            AutomationProperties.SetName(limit, "Most AI remarks a day");
            int[] amounts = { 5, 10, 25, 50 };
            foreach (int amount in amounts) limit.Items.Add(amount.ToString(CultureInfo.InvariantCulture));
            limit.SelectedIndex = Math.Max(0, Array.FindLastIndex(amounts, a => a <= settings.RemarksADay));
            limit.SelectionChanged += delegate { settings.RemarksADay = amounts[limit.SelectedIndex]; settings.Save(); };
            remarks.Click += delegate { limit.IsEnabled = settings.AiRemarks = remarks.IsChecked == true; settings.Save(); };
            life.Children.Add(remarks);
            var most = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(20, 4, 0, 0) };
            most.Children.Add(new TextBlock { Text = "At most", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            most.Children.Add(limit);
            most.Children.Add(new TextBlock { Text = "a day, for all characters together", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) });
            life.Children.Add(most);
            life.Children.Add(new TextBlock { Text = "Your AI account pays for these. Otherwise the lines are built in and free, and the AI is only used when you answer.", FontSize = 11, Foreground = Look.Faded, Margin = new Thickness(0, 3, 0, 8), TextWrapping = TextWrapping.Wrap });
            var naughty = new CheckBox { Content = "Naughty mode: they may steal the mouse", IsChecked = settings.Naughty, FontSize = 13 };
            naughty.Click += delegate { desktop.SetNaughty(naughty.IsChecked == true); };
            life.Children.Add(naughty);
            life.Children.Add(new TextBlock { Text = "For three seconds at most, every 2 to 8 minutes. Press Esc, click or tug to get it back at once.", FontSize = 11, Foreground = Look.Faded, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap });
        }

        void DrawLink(StackPanel ai, Provider provider)
        {
            Settings settings = desktop.Settings;
            TextBlock result = Look.Text("", 12, Look.Faded);
            result.Margin = new Thickness(0, 6, 0, 0);
            var model = new ComboBox { IsEditable = true, FontSize = 13, Text = settings.Model(provider) };
            AutomationProperties.SetName(model, "Model");
            Action keepModel = delegate { settings.SetModel(provider, model.Text); settings.Save(); };
            model.LostKeyboardFocus += delegate { keepModel(); };
            model.DropDownClosed += delegate { keepModel(); };

            Func<Task> check = async delegate
            {
                result.Foreground = Look.Faded;
                result.Text = "Checking...";
                List<string> found = null;
                string failure = null;
                try { found = await Task.Run(() => provider.Models()); }
                catch (Problem e) { failure = e.Message; }
                result.Foreground = failure == null ? Look.Green : Look.Red;
                result.Text = failure ?? (found.Count == 0 ? "The link works, but there are no models yet." : "The link works. " + found.Count + " models to choose from.");
                if (found == null) return;
                string chosen = model.Text;
                model.Items.Clear();
                found.ForEach(m => model.Items.Add(m));
                model.Text = chosen == "" && found.Count > 0 ? found[0] : chosen;
                keepModel();
            };

            if (provider.KeyPage == null)
            {
                Label(ai, "Runs on this PC, without a key or cost. Ollama must be installed and have a model.");
                var row = new WrapPanel();
                row.Children.Add(Look.Button("Check the link", true, delegate { check(); }));
                row.Children.Add(Look.Button("Get Ollama", false, delegate { Look.Browse("https://ollama.com/download"); }));
                ai.Children.Add(row);
            }
            else if (provider.Ready)
            {
                Label(ai, "Your key is saved in Windows Credential Manager. " + provider.Name + " bills its use to your account there.");
                var row = new WrapPanel();
                row.Children.Add(Look.Button("Check the link", true, delegate { check(); }));
                row.Children.Add(Look.Button("Forget the key", false, delegate { Keys.Delete(provider.Id); Draw(); }));
                ai.Children.Add(row);
            }
            else
            {
                Label(ai, "Your API key. A subscription to the chat website does not include one.");
                var key = new PasswordBox { FontSize = 13, Padding = new Thickness(6, 4, 6, 4), MaxLength = 1000 };
                AutomationProperties.SetName(key, "API key");
                ai.Children.Add(key);
                var row = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
                row.Children.Add(Look.Button("Save the key", true, delegate
                {
                    string value = key.Password.Trim();
                    if (value.Length == 0 || value.Any(c => c <= ' ' || c > '~')) { result.Foreground = Look.Red; result.Text = "That is not a key."; return; }
                    try { Keys.Write(provider.Id, value); }
                    catch (Problem e) { result.Foreground = Look.Red; result.Text = e.Message; return; }
                    Draw();
                }));
                row.Children.Add(Look.Button("Get a key", false, delegate { Look.Browse(provider.KeyPage); }));
                ai.Children.Add(row);
            }
            ai.Children.Add(result);
            Label(ai, "Model");
            ai.Children.Add(model);
        }
    }

    // All characters together, and their menu.
    public class Desktop
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "DesktopShimeji";
        public const string Directory = "https://shimejis.xyz/directory";
        const int Most = 12;

        public readonly Surroundings Around = new Surroundings();
        public readonly List<CharacterWindow> Characters = new List<CharacterWindow>();
        readonly Settings settings = DesktopShimeji.Settings.Load();
        public Settings Settings { get { return settings; } }
        readonly Dictionary<string, Character> loaded = new Dictionary<string, Character>();
        readonly Random random = new Random();
        readonly DispatcherTimer timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(40) };
        readonly double dpi = Native.SystemDpi() / 96.0;
        int tick;
        bool importing;
        CharactersWindow window;
        DateTime nextCheckIn, nextTheft, nextStory, nextLook;
        readonly Reactions reactions = new Reactions();
        readonly Queue<KeyValuePair<string, DateTime>> happened = new Queue<KeyValuePair<string, DateTime>>();
        bool looking;
        string lastStory;
        Native.POINT put;                                                              // where the mouse was last put by a thief
        bool wasPut;
        DateTime tookMouse;

        static readonly string[] Lines =
        {
            "Do you need anything?", "How is it going over there?", "Time for a stretch, maybe?", "Have you had some water today?", "I found a very nice pixel over there.",
            "What are we working on?", "Psst. Want to talk?", "I could use a snack. You?", "This window is very comfortable.", "Look what I can do!",
            "Is there something I can help you think about?", "I counted all your icons. Twice.", "You are doing fine, you know.", "Shall we take a short break?"
        };

        public void Start()
        {
            Around.Refresh();
            foreach (string name in settings.Shown.Take(Most).ToList())
                try { Show(name); }
                catch (Problem) { }                                                    // its pack was deleted by hand
            if (Characters.Count == 0) Show(Character.BuiltIn);
            Remember();
            PlanCheckIn();
            PlanTheft();
            PlanStory();
            PcState.WatchDownloads(settings.React);
            timer.Tick += delegate { Tick(); };
            timer.Start();
        }

        // ---- of their own accord

        void PlanCheckIn() { nextCheckIn = settings.CheckIns == "off" ? DateTime.MaxValue : DateTime.Now.AddMinutes(settings.CheckIns == "often" ? 1 + 3 * random.NextDouble() : 5 + 10 * random.NextDouble()); }

        void PlanTheft() { nextTheft = settings.Naughty ? DateTime.Now.AddMinutes(2 + 6 * random.NextDouble()) : DateTime.MaxValue; }

        void PlanStory() { nextStory = settings.Stories == "off" ? DateTime.MaxValue : DateTime.Now.AddMinutes(settings.Stories == "often" ? 1 + 2 * random.NextDouble() : 4 + 6 * random.NextDouble()); }

        public void SetStories(string how) { settings.Stories = how; settings.Save(); PlanStory(); }

        public void SetReact(bool on)
        {
            settings.React = on;
            settings.Save();
            PcState.WatchDownloads(on);
            happened.Clear();
            if (!on) Characters.ForEach(c => c.Mind.Away = false);
        }

        // Looks at the PC every three seconds, outside this thread because some of it can be slow.
        async void LookAround()
        {
            if (!settings.React || looking || DateTime.Now < nextLook) return;
            looking = true;
            PcState state = await Task.Run(() => PcState.Take());
            looking = false;
            nextLook = DateTime.Now.AddSeconds(3);
            if (!settings.React) return;
            bool wasAway = reactions.Away;
            List<string> news = reactions.Look(state);
            if (!reactions.Away) foreach (string what in news) if (happened.Count < 3) happened.Enqueue(new KeyValuePair<string, DateTime>(what, DateTime.Now));
            foreach (CharacterWindow c in Characters)
            {
                c.Mind.Away = reactions.Away;
                if (wasAway && !reactions.Away) c.Mind.Attend();                       // wakes up
            }
        }

        void PlayStory(CharacterWindow one)
        {
            string season = Mind.Season(DateTime.Today), story;
            int count = Mind.Scenes.GetLength(0);
            do story = season != null && random.Next(4) == 0 ? season : Mind.Scenes[random.Next(count), 0]; while (story == lastStory);
            if (one.Mind.Perform(story)) lastStory = story;
        }

        public void SetCheckIns(string how) { settings.CheckIns = how; settings.Save(); PlanCheckIn(); }

        public void SetNaughty(bool on)
        {
            settings.Naughty = on;
            settings.Save();
            PlanTheft();
            if (!on) Characters.ForEach(c => { if (c.Mind.Stealing) c.Mind.GiveMouseBack(); });
        }

        static bool Down(int key) { return (Native.GetAsyncKeyState(key) & 0x8000) != 0; }

        static bool Resisted { get { return Down(0x1B) || Down(1) || Down(2) || Down(4); } }                        // Esc or a mouse button

        void ActUp()
        {
            List<CharacterWindow> free = Characters.Where(c => c.Visibility == Visibility.Visible && !c.Bubble.Talking && !c.Mind.Held && (c.ContextMenu == null || !c.ContextMenu.IsOpen)).ToList();
            if (free.Count == 0) return;
            CharacterWindow one = free[random.Next(free.Count)];
            while (happened.Count > 0 && (DateTime.Now - happened.Peek().Value).TotalSeconds > 40) happened.Dequeue();      // old news
            if (happened.Count > 0)
            {
                if (!one.Mind.Ready) return;                                           // after what it is doing now
                string what = happened.Dequeue().Key, line = reactions.Line(what, random);
                if (one.Mind.Perform(what) && line != "") one.Bubble.Say(line, true);
                return;
            }
            if (reactions.Away && settings.React) return;                              // nobody is there to see it, or to pay for it
            if (DateTime.Now >= nextTheft)
            {
                // Not while someone is talking, dragging something, or choosing in our own window.
                if (free.Count == Characters.Count && !Resisted && (window == null || !window.IsActive) && one.Mind.Steal()) { wasPut = false; PlanTheft(); }
                return;
            }
            if (DateTime.Now >= nextStory)
            {
                if (!one.Mind.Ready) return;
                PlanStory();
                PlayStory(one);
                return;
            }
            if (DateTime.Now < nextCheckIn || !one.Mind.Ready) return;
            PlanCheckIn();
            if (random.Next(3) > 0) one.Bubble.Remark(Lines[random.Next(Lines.Length)]);
            if (random.Next(2) == 0) one.Mind.Play();
        }

        void MoveMouse(Mind thief)
        {
            bool tugged = wasPut && Math.Abs(Around.Cursor.X - put.X) + Math.Abs(Around.Cursor.Y - put.Y) > 30;
            if (thief.HasMouse && !wasPut) tookMouse = DateTime.UtcNow;
            // By the clock too, because the ticks come late on a busy PC.
            bool longEnough = thief.HasMouse && DateTime.UtcNow - tookMouse > TimeSpan.FromSeconds(2.9);
            if (Resisted || tugged || longEnough) { thief.GiveMouseBack(); return; }
            if (!thief.HasMouse) { wasPut = false; return; }
            Native.SetCursorPos(thief.MouseX, thief.MouseY);
            Native.GetCursorPos(out put);                                              // Windows keeps it on the screen
            wasPut = true;
        }

        public ImageSource Picture(string name)
        {
            try { return Get(name).Image("shime1.png"); }
            catch (Problem) { return null; }
        }

        public void ShowCharacters(string name)
        {
            if (window == null)
            {
                window = new CharactersWindow(this);
                window.Closed += delegate { window = null; };
            }
            window.Fill(name);
            window.Show();
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
        }

        void Tick()
        {
            Native.GetCursorPos(out Around.Cursor);
            if (++tick % 8 == 0)                                                       // three times a second
            {
                Around.Refresh();
                foreach (CharacterWindow c in Characters)
                {
                    // Out of the way of films, games and presentations on the same screen.
                    Native.RECT full;
                    bool hide = Around.FullScreen != IntPtr.Zero && Native.GetWindowRect(Around.FullScreen, out full) &&
                        Around.ScreenAt(c.Mind.X, c.Mind.Y - 1).All.Left == full.Left && Around.ScreenAt(c.Mind.X, c.Mind.Y - 1).All.Top == full.Top;
                    Visibility wanted = hide ? Visibility.Hidden : Visibility.Visible;
                    if (c.Visibility == wanted) continue;
                    if (hide)
                    {
                        c.Bubble.Hide();
                        if (c.Mind.Stealing) c.Mind.GiveMouseBack();
                    }
                    c.Visibility = wanted;
                }
                LookAround();
                ActUp();
            }
            foreach (CharacterWindow c in Characters.ToList())
                if (c.Visibility == Visibility.Visible)
                {
                    if (c.Mind.Stealing) MoveMouse(c.Mind);
                    c.Tick();
                }
        }

        Character Get(string name)
        {
            Character c;
            if (!loaded.TryGetValue(name, out c)) loaded[name] = c = Character.Load(name);
            return c;
        }

        void Show(string name)
        {
            var mind = new Mind(Get(name), Around, random) { Scale = settings.Size * dpi, OnWindows = settings.OnWindows };
            Native.RECT work = Around.Screens.Count > 0 ? Around.ScreenAt(0, 0).Work : new Native.RECT { Right = 800, Bottom = 600 };
            mind.X = work.Left + (0.15 + 0.7 * random.NextDouble()) * (work.Right - work.Left);       // it drops in from the top
            mind.Y = work.Top + 1;
            mind.RaftGrows = delegate
            {
                int stage = Math.Min(5, settings.Raft + 1);
                settings.Raft = stage % 5;                                             // after the voyage it starts over
                settings.Save();
                return stage;
            };
            var window = new CharacterWindow(this, mind, dpi);
            Characters.Add(window);
            window.Show();
        }

        public void Add(string name)
        {
            if (Characters.Count >= Most) { Tell("There are already " + Most + " characters. Send one away first."); return; }
            try { Show(name); }
            catch (Problem e) { Tell(e.Message); return; }
            Remember();
        }

        public void SendAway(CharacterWindow c)
        {
            Characters.Remove(c);
            c.Close();
            // The last one is kept in the settings, so that it is back the next time.
            if (Characters.Count == 0) Application.Current.Shutdown();
            else Remember();
        }

        void Remember()
        {
            settings.Shown = Characters.Select(c => c.Mind.Character.Name).ToList();
            settings.Save();
        }

        static void Tell(string message) { MessageBox.Show(message, "Shimeji characters", MessageBoxButton.OK, MessageBoxImage.Information); }

        // ---- packs

        // Afterwards the first new character is shown to whoever asked.
        public void Import(string[] paths, Action<string> done)
        {
            if (importing) return;
            importing = true;
            Task.Factory.StartNew(delegate
            {
                var added = new List<string>();
                var failed = new List<string>();
                foreach (string path in paths)
                    try { added.AddRange(Packs.Import(path)); }
                    catch (Exception e)
                    {
                        if (!(e is Problem || e is IOException || e is UnauthorizedAccessException || e is System.ComponentModel.Win32Exception)) throw;
                        failed.Add(Path.GetFileName(path) + ": " + e.Message);
                    }
                return Tuple.Create(added, failed);
            }).ContinueWith(delegate(Task<Tuple<List<string>, List<string>>> t)
            {
                importing = false;
                if (t.IsFaulted) { Tell("The pack could not be added: " + t.Exception.InnerException.Message); return; }
                List<string> added = t.Result.Item1;
                if (added.Count > 0) Add(added[0]);
                if (done != null) done(added.FirstOrDefault());
                var lines = new List<string>(t.Result.Item2);
                if (added.Count > 1) lines.Add(added.Count + " characters were added. " + added[0] + " is on its way. The others are in the list of characters.");
                if (lines.Count > 0) Tell(string.Join("\n\n", lines));
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        public void DeletePack(string name)
        {
            if (MessageBox.Show("Delete the character " + name + " from this PC? Its pack is needed to add it again.", "Shimeji characters",
                MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
            try { Packs.Delete(name); }
            catch (IOException e) { Tell(e.Message); return; }
            catch (UnauthorizedAccessException e) { Tell(e.Message); return; }
            loaded.Remove(name);
            settings.Forget(name);
            List<CharacterWindow> gone = Characters.Where(c => c.Mind.Character.Name == name).ToList();
            if (gone.Count == Characters.Count) Add(Character.BuiltIn);
            gone.ForEach(SendAway);
        }

        // ---- menu

        static MenuItem Item(string text, Action act)
        {
            var item = new MenuItem { Header = new TextBlock { Text = text } };              // a name may have an underscore
            if (act != null) item.Click += delegate { act(); };
            return item;
        }

        static MenuItem Choice(string text, bool on, Action act)
        {
            MenuItem item = Item(text, act);
            item.IsChecked = on;
            return item;
        }

        public ContextMenu Menu(CharacterWindow c)
        {
            var menu = new ContextMenu();
            List<string> packs = Packs.Installed();

            MenuItem add = Item("Add a character", null);
            foreach (string each in new[] { Character.BuiltIn }.Concat(packs))
            {
                string name = each;
                add.Items.Add(Item(name, () => Add(name)));
            }
            menu.Items.Add(Item("Talk", c.Bubble.Talk));
            menu.Items.Add(Item("Characters and AI...", () => ShowCharacters(c.Mind.Character.Name)));
            menu.Items.Add(add);
            menu.Items.Add(new Separator());
            MenuItem act = Item("Do something", null);
            for (int i = 0; i < Mind.Scenes.GetLength(0); i++)
            {
                string scene = Mind.Scenes[i, 0];
                act.Items.Add(Item(Mind.Scenes[i, 1], () => c.Mind.Perform(scene)));
            }
            string season = Mind.Season(DateTime.Today);
            if (season != null) act.Items.Add(Item("Celebrate", () => c.Mind.Perform(season)));
            menu.Items.Add(act);
            menu.Items.Add(Item("Call them to the mouse", () => Characters.ForEach(o => o.Mind.Call())));
            MenuItem size = Item("Size", null);
            foreach (double each in new[] { 0.5, 0.75, 1, 1.5, 2 })
            {
                double value = each;
                size.Items.Add(Choice((value * 100).ToString(CultureInfo.InvariantCulture) + "%", Math.Abs(settings.Size - value) < 0.01, delegate
                {
                    settings.Size = value;
                    settings.Save();
                    Characters.ForEach(o => o.Resize(value * dpi));
                }));
            }
            menu.Items.Add(size);
            menu.Items.Add(Choice("Walk on windows", settings.OnWindows, delegate
            {
                settings.OnWindows = !settings.OnWindows;
                settings.Save();
                Characters.ForEach(o => o.Mind.OnWindows = settings.OnWindows);
            }));
            menu.Items.Add(Choice("Naughty mode", settings.Naughty, () => SetNaughty(!settings.Naughty)));
            menu.Items.Add(Choice("Start with Windows", StartsWithWindows, () => StartsWithWindows = !StartsWithWindows));
            menu.Items.Add(new Separator());
            if (Characters.Count > 1) menu.Items.Add(Item("Send this one away", () => SendAway(c)));
            menu.Items.Add(Item("Close", () => Application.Current.Shutdown()));
            return menu;
        }

        static bool StartsWithWindows
        {
            get { using (var key = Registry.CurrentUser.OpenSubKey(RunKey)) return key != null && key.GetValue(RunName) != null; }
            set
            {
                using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (value) key.SetValue(RunName, "\"" + Process.GetCurrentProcess().MainModule.FileName + "\"");
                    else key.DeleteValue(RunName, false);
                }
            }
        }
    }

    // ------------------------------------------------------------- Windows

    public static class Native
    {
        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] public struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }

        public delegate bool WindowProc(IntPtr window, IntPtr data);
        public delegate bool MonitorProc(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);

        [DllImport("user32.dll")] public static extern bool EnumWindows(WindowProc proc, IntPtr data);
        [DllImport("user32.dll")] public static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorProc proc, IntPtr data);
        [DllImport("user32.dll")] public static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window, out RECT rect);
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr window, int index, int value);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr window, StringBuilder name, int max);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(int process);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT point);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr window);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr window, IntPtr dc);
        [DllImport("gdi32.dll")] static extern int GetDeviceCaps(IntPtr dc, int index);

        [StructLayout(LayoutKind.Sequential)] public struct LASTINPUTINFO { public int cbSize; public uint dwTime; }
        [StructLayout(LayoutKind.Sequential)] public struct POWERSTATUS { public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public int BatteryLifeTime, BatteryFullLifeTime; }
        [StructLayout(LayoutKind.Sequential)] public struct BININFO { public int cbSize; public long Size, Items; }
        [StructLayout(LayoutKind.Sequential)]
        public struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }

        [DllImport("user32.dll")] public static extern bool IsHungAppWindow(IntPtr w);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string name, string title);
        [DllImport("user32.dll")] public static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
        [DllImport("kernel32.dll")] public static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        [DllImport("kernel32.dll")] public static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);
        [DllImport("kernel32.dll")] public static extern bool GetSystemPowerStatus(out POWERSTATUS status);
        [DllImport("kernel32.dll")] public static extern uint GetLogicalDrives();
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern uint GetDriveType(string root);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SHQueryRecycleBin(string root, ref BININFO info);
        [DllImport("shell32.dll")] public static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int flow, int state, out IntPtr devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid id, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object found);
        }

        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IAudioMeterInformation
        {
            [PreserveSig] int GetPeakValue(out float peak);
        }

        public static int SystemDpi()
        {
            IntPtr dc = GetDC(IntPtr.Zero);
            try { return Math.Max(96, GetDeviceCaps(dc, 88)); }
            finally { ReleaseDC(IntPtr.Zero, dc); }
        }
    }

    public static class Program
    {
        // DesktopShimeji.exe                normal use
        // DesktopShimeji.exe --characters   also opens the window with the characters, in the one that already runs if there is one
        [STAThread]
        public static void Main(string[] args)
        {
            // Programs built this way start with protocols that the providers no longer accept. This adds TLS 1.2.
            // https://learn.microsoft.com/dotnet/framework/network-programming/tls
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;

            bool first, characters = args.Contains("--characters");
            using (var call = new EventWaitHandle(false, EventResetMode.AutoReset, "DesktopShimeji.Characters"))
            using (new Mutex(true, "DesktopShimeji.SingleInstance", out first))
            {
                if (!first)
                {
                    if (!characters) return;
                    // Windows lets only the program just started come to the front, so it passes that on.
                    Native.AllowSetForegroundWindow(-1);
                    call.Set();
                    return;
                }
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                RegisteredWaitHandle wait = null;
                app.Startup += delegate
                {
                    var desktop = new Desktop();
                    desktop.Start();
                    if (characters) desktop.ShowCharacters(null);
                    wait = ThreadPool.RegisterWaitForSingleObject(call,
                        delegate { app.Dispatcher.BeginInvoke(new Action(() => desktop.ShowCharacters(null))); }, null, Timeout.Infinite, false);
                };
                app.Run();
                if (wait != null) wait.Unregister(null);
            }
        }
    }
}
