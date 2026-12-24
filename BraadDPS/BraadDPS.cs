// Braad Cool's DPS meter for EverQuest.
// Reads the game's own log file (Logs\eqlog_*.txt). It never touches the game itself.
// Window art is loaded at run time from the installed skin "Lords of EverQuest" by Drakah (shakahr.com).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace BraadDps
{
    // ---------------------------------------------------------------- data
    class Ability { public string Name; public long Dmg; public int Hits, Crits; public long Max; }

    class Fighter
    {
        public string Name; public long Dmg;
        public Dictionary<string, Ability> By = new Dictionary<string, Ability>();
        public void Add(string what, long n, bool crit)
        {
            Dmg += n;
            Ability a;
            if (!By.TryGetValue(what, out a)) By[what] = a = new Ability { Name = what };
            a.Dmg += n; a.Hits++; if (crit) a.Crits++; if (n > a.Max) a.Max = n;
        }
        public void Merge(Fighter o)
        {
            Dmg += o.Dmg;
            foreach (var x in o.By.Values)
            {
                Ability a;
                if (!By.TryGetValue(x.Name, out a)) By[x.Name] = a = new Ability { Name = x.Name };
                a.Dmg += x.Dmg; a.Hits += x.Hits; a.Crits += x.Crits; a.Max = Math.Max(a.Max, x.Max);
            }
        }
    }

    class Fight
    {
        public DateTime First, Last, Activity;
        public double ExtraSeconds = -1;              // used by the session total
        public Dictionary<string, Fighter> Who = new Dictionary<string, Fighter>();
        public Dictionary<string, long> Mobs = new Dictionary<string, long>();
        public HashSet<string> Alive = new HashSet<string>();
        public string Label;
        public double Seconds { get { return ExtraSeconds >= 0 ? Math.Max(1, ExtraSeconds) : (Last - First).TotalSeconds + 1; } }
        public long Total { get { return Who.Values.Sum(f => f.Dmg); } }
        public string Title
        {
            get
            {
                if (Label != null) return Label;
                if (Mobs.Count == 0) return "";
                string top = Mobs.OrderByDescending(m => m.Value).First().Key;
                return Mobs.Count > 1 ? top + " +" + (Mobs.Count - 1) : top;
            }
        }
        public Fighter Get(string n)
        {
            Fighter f; if (!Who.TryGetValue(n, out f)) Who[n] = f = new Fighter { Name = n }; return f;
        }
        public List<Fighter> Ranked() { return Who.Values.OrderByDescending(f => f.Dmg).ToList(); }
    }

    // ---------------------------------------------------------------- log reading
    class Parser
    {
        const double IdleSeconds = 12, GraceSeconds = 3;
        const RegexOptions RO = RegexOptions.Compiled | RegexOptions.CultureInvariant;
        static readonly Regex Melee = new Regex(@"^(You|.+?) (slash|slashes|crush|crushes|pierce|pierces|hit|hits|kick|kicks|bash|bashes|punch|punches|bite|bites|claw|claws|maul|mauls|backstab|backstabs|strike|strikes|shoot|shoots|gore|gores|sting|stings|smash|smashes|slam|slams|slice|slices|rend|rends|sweep|sweeps|burn|burns|cleave|cleaves|reave|reaves|frenzy on|frenzies on|stab|stabs) (.+) for (\d+) points? of damage\.(?: \((.+)\))?$", RO);
        static readonly Regex Spell = new Regex(@"^(.+?) hit (.+) for (\d+) points? of (?:[\w-]+ )?damage by (.+?)\.(?: \((.+)\))?$", RO);
        static readonly Regex Dot = new Regex(@"^(.+?) (?:has|have) taken (\d+) damage from (?:(your) (.+?)|(.+) by (.+?))\.(?: \((.+)\))?$", RO);
        static readonly Regex Shield = new Regex(@"^(.+?) (?:is|are) \w+ by (YOUR|.+?'s) (\w+) for (\d+) points? of non-melee damage[.!](?: \((.+)\))?$", RO);
        static readonly Regex Slain = new Regex(@"^(?:You have slain (.+)!|(.+) (?:was|has been) slain by .+!|(.+) died\.)$", RO);
        static readonly Regex PetTold = new Regex(@"^(\S+) told you, 'Attacking .+ Master\.'$", RO);
        static readonly Regex Leader = new Regex(@"^(\S+) says?, 'My leader is (\S+?)\.'$", RO);
        static readonly Regex PetName = new Regex(@"^(.+?)[`'](?:s|S) (?:pet|warder|ward|doppelganger|familiar)$", RO);
        static readonly Regex Social = new Regex(@"^(\w+) (?:tells the (?:group|guild|raid|fellowship),|has joined the (?:group|raid))", RO);

        public readonly string Me;
        public readonly List<Fight> Fights = new List<Fight>();
        public int SessionStart;
        public DateTime LastLine;
        readonly Dictionary<string, int> side = new Dictionary<string, int>();   // + friend, - enemy
        readonly Dictionary<string, string> owner = new Dictionary<string, string>();
        Fight cur;

        public Parser(string me) { Me = me; }

        public bool InCombat { get { return cur != null; } }

        static string Cap(string s) { return s.Length > 0 && char.IsLower(s[0]) ? char.ToUpperInvariant(s[0]) + s.Substring(1) : s; }

        string Norm(string s) { return s == "You" || s == "YOU" || s == "you" || s == "YOUR" ? Me : Cap(s); }

        int Side(string n)
        {
            if (n == Me) return 1;
            if (owner.ContainsKey(n)) return 1;
            var p = PetName.Match(n);
            if (p.Success) return Side(p.Groups[1].Value);
            if (n.IndexOf(' ') >= 0) return -1;
            int v; side.TryGetValue(n, out v);
            return Math.Sign(v);
        }

        void Vote(string n, int v)
        {
            if (n == Me || n.IndexOf(' ') >= 0) return;
            int o; side.TryGetValue(n, out o);
            side[n] = Math.Max(-100000, Math.Min(100000, o + v));
        }

        public static bool ParseTime(string l, out DateTime t)
        {
            t = DateTime.MinValue;
            return l.Length > 27 && l[0] == '[' && l[25] == ']' &&
                DateTime.TryParseExact(l.Substring(5, 20), new[] { "MMM dd HH:mm:ss yyyy", "MMM  d HH:mm:ss yyyy" },
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out t);
        }

        public void Line(string l)
        {
            DateTime t;
            if (!ParseTime(l, out t)) return;
            LastLine = t;
            Tick(t);
            string b = l.Substring(27).TrimEnd();
            Match m;

            if (b.IndexOf(" damage", StringComparison.Ordinal) >= 0 && b.IndexOf('"') < 0 && b.IndexOf(", '", StringComparison.Ordinal) < 0)
            {
                if ((m = Spell.Match(b)).Success)
                    Hit(t, m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value, m.Groups[4].Value, m.Groups[5].Value);
                else if ((m = Melee.Match(b)).Success)
                    Hit(t, m.Groups[1].Value, m.Groups[3].Value, m.Groups[4].Value, Base(m.Groups[2].Value), m.Groups[5].Value);
                else if ((m = Dot.Match(b)).Success)
                {
                    bool mine = m.Groups[3].Success;
                    Hit(t, mine ? "You" : m.Groups[6].Value, m.Groups[1].Value, m.Groups[2].Value,
                        (mine ? m.Groups[4].Value : m.Groups[5].Value) + " (DoT)", m.Groups[7].Value);
                }
                else if ((m = Shield.Match(b)).Success)
                {
                    string who = m.Groups[2].Value;
                    if (who != "YOUR") who = who.Substring(0, who.Length - 2);
                    Hit(t, who, m.Groups[1].Value, m.Groups[4].Value, "Damage shield", m.Groups[5].Value);
                }
                return;
            }
            if ((m = Slain.Match(b)).Success)
            {
                string n = Cap(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value);
                if (cur != null) cur.Alive.Remove(n);
                return;
            }
            if ((m = PetTold.Match(b)).Success) { if (!PetName.IsMatch(m.Groups[1].Value)) owner[m.Groups[1].Value] = Me; return; }
            if ((m = Leader.Match(b)).Success) { owner[m.Groups[1].Value] = Norm(m.Groups[2].Value); return; }
            if ((m = Social.Match(b)).Success) Vote(m.Groups[1].Value, 1000);
        }

        static string Base(string v)
        {
            switch (v)
            {
                case "frenzies on": case "frenzy on": return "Frenzy";
                case "slashes": case "crushes": case "bashes": case "punches": case "smashes": v = v.Substring(0, v.Length - 2); break;
                default: if (v.EndsWith("s")) v = v.Substring(0, v.Length - 1); break;
            }
            return Cap(v);
        }

        void Hit(DateTime t, string a, string v, string amount, string what, string flags)
        {
            a = Norm(a); v = Norm(v);
            if (a == v || v == "Himself" || v == "Herself" || v == "Itself" || v == "Yourself") return;
            long n; if (!long.TryParse(amount, out n)) return;
            int sa = Side(a), sv = Side(v);

            // Work out who is a player and who is a monster from who is fighting whom.
            if (a == Me && !PetName.IsMatch(v) && !owner.ContainsKey(v)) { Vote(v, -1000); sv = Side(v); }
            else if (v == Me && !PetName.IsMatch(a) && !owner.ContainsKey(a)) { Vote(a, -1000); sa = Side(a); }
            else if (sa != 0 && sv <= 0 && sa > 0) { Vote(v, -1); sv = Side(v); }
            else if (sa == 0 && sv != 0) { Vote(a, -sv); sa = Side(a); }
            else if (sv == 0 && sa < 0) { Vote(v, 1); sv = Side(v); }

            if (sv > 0)
            {   // a monster hitting us keeps the fight open but is not DPS
                if (sa < 0 && cur != null && cur.Mobs.ContainsKey(a)) cur.Activity = t;
                return;
            }
            if (sv == 0 || sa == 0) return;
            // monster hitting monster = charmed pet, if its victim is one we are fighting and it is not
            if (sa < 0 && (cur == null || !cur.Mobs.ContainsKey(v) || cur.Mobs.ContainsKey(a))) return;

            if (cur == null) { cur = new Fight { First = t }; Fights.Add(cur); if (Fights.Count > 500) { Fights.RemoveAt(0); if (SessionStart > 0) SessionStart--; } }
            cur.Last = cur.Activity = t;
            cur.Alive.Add(v);
            long d; cur.Mobs.TryGetValue(v, out d); cur.Mobs[v] = d + n;

            string own;
            var p = PetName.Match(a);
            if (p.Success) { own = Norm(p.Groups[1].Value); what = "Pet: " + what; }
            else if (owner.TryGetValue(a, out own)) what = "Pet: " + what;
            else own = a;
            bool crit = flags.IndexOf("Critical", StringComparison.Ordinal) >= 0 || flags.IndexOf("Crippling", StringComparison.Ordinal) >= 0;
            cur.Get(own).Add(what, n, crit);
        }

        // Closes the current fight once everything is dead or it has gone quiet.
        public void Tick(DateTime now)
        {
            if (cur == null) return;
            double idle = (now - cur.Activity).TotalSeconds;
            if (idle > IdleSeconds || idle < -5 || (cur.Alive.Count == 0 && idle > GraceSeconds)) cur = null;
        }

        public Fight Session()
        {
            var s = new Fight { Label = "Session", ExtraSeconds = 0 };
            for (int i = SessionStart; i < Fights.Count; i++)
            {
                s.ExtraSeconds += Fights[i].Seconds;
                foreach (var f in Fights[i].Who.Values) s.Get(f.Name).Merge(f);
            }
            return s;
        }
    }

    class Tail
    {
        public readonly string Path; public readonly Parser P;
        long pos; readonly StringBuilder part = new StringBuilder();
        static readonly Encoding Enc = Encoding.GetEncoding(28591);
        public DateTime Grew = DateTime.Now;

        public Tail(string path, long back)
        {
            Path = path;
            P = new Parser(CharOf(path));
            long len = Len(path);
            pos = Math.Max(0, len - back);
            bool cut = pos > 0;
            Read(cut);
            P.SessionStart = P.Fights.Count;
        }
        public static string CharOf(string path) { var a = System.IO.Path.GetFileNameWithoutExtension(path).Split('_'); return a.Length > 1 ? a[1] : "You"; }
        public static string Pretty(string path) { var a = System.IO.Path.GetFileNameWithoutExtension(path).Split('_'); return a.Length > 2 ? a[1] + " (" + a[2] + ")" : a[a.Length - 1]; }
        public static long Len(string path)
        {
            try { using (var f = Open(path)) return f.Length; } catch { return 0; }
        }
        static FileStream Open(string p) { return new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }

        public bool Read(bool dropFirst)
        {
            try
            {
                using (var f = Open(Path))
                {
                    if (f.Length < pos) { pos = 0; part.Length = 0; }      // log was cleared
                    if (f.Length == pos) return false;
                    f.Position = pos;
                    var buf = new byte[65536]; int n;
                    while ((n = f.Read(buf, 0, buf.Length)) > 0)
                    {
                        pos += n;
                        foreach (char c in Enc.GetString(buf, 0, n))
                        {
                            if (c == '\n')
                            {
                                if (!dropFirst) P.Line(part.ToString().TrimEnd('\r'));
                                dropFirst = false; part.Length = 0;
                            }
                            else part.Append(c);
                        }
                    }
                }
                Grew = DateTime.Now;
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }

    // ---------------------------------------------------------------- skin art
    class Skin
    {
        public Bitmap Frame, Rock;
        public static Bitmap Tga(string path)
        {
            byte[] d = File.ReadAllBytes(path);
            int w = d[12] | d[13] << 8, h = d[14] | d[15] << 8, off = 18 + d[0];
            if (d[2] != 2 || d[16] != 32 || d.Length < off + w * h * 4) return null;
            bool top = (d[17] & 0x20) != 0;
            var b = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            var k = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, b.PixelFormat);
            for (int y = 0; y < h; y++)
                Marshal.Copy(d, off + (top ? y : h - 1 - y) * w * 4, new IntPtr(k.Scan0.ToInt64() + (long)y * k.Stride), w * 4);
            b.UnlockBits(k);
            return b;
        }
        public static Skin Load(string eq)
        {
            var s = new Skin();
            string active = null;
            try { foreach (var l in File.ReadAllLines(Path.Combine(eq, "eqclient.ini"))) if (l.StartsWith("UISkin=")) active = l.Substring(7).Trim(); } catch { }
            foreach (var n in new[] { active, "drakah_intg_loe" })
            {
                if (string.IsNullOrEmpty(n)) continue;
                try
                {
                    string dir = Path.Combine(Path.Combine(eq, "uifiles"), n);
                    if (!File.Exists(Path.Combine(dir, "drakah_loe_chatwindow.tga"))) continue;
                    s.Frame = Tga(Path.Combine(dir, "drakah_loe_chatwindow.tga"));
                    s.Rock = Tga(Path.Combine(dir, "wnd_bg_dark_rock.tga"));
                    if (s.Frame != null && s.Frame.Width == 256 && s.Frame.Height == 256) return s;
                    s.Frame = null;
                }
                catch { s.Frame = null; }
            }
            return s;
        }
    }

    // ---------------------------------------------------------------- window
    class Meter : Form
    {
        static readonly Color Key = Color.FromArgb(255, 9, 0, 11);
        static readonly Color Silver = Color.FromArgb(214, 214, 208), Dim = Color.FromArgb(158, 158, 152), Amber = Color.FromArgb(255, 176, 64);
        readonly string eq, logs, iniPath;
        readonly Skin skin;
        readonly Timer timer = new Timer { Interval = 250 };
        readonly Dictionary<string, long> sizes = new Dictionary<string, long>();
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        NotifyIcon tray;
        Tail tail; string pinned; DateTime lastScan;
        Bitmap back; int view = -1; bool session; string detail; int scroll; int textSize = 12; bool locked; DateTime copied;
        readonly List<KeyValuePair<Rectangle, string>> hot = new List<KeyValuePair<Rectangle, string>>();
        Point down, downLoc; Size downSize; bool pressed, dragging, sizing;

        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint f);
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        static bool Win { get { return Environment.OSVersion.Platform == PlatformID.Win32NT; } }
        public static void Dpi() { if (Win) try { SetProcessDPIAware(); } catch { } }

        public Meter(string eqDir, string dataDir)
        {
            eq = eqDir; logs = Path.Combine(eq, "Logs"); iniPath = Path.Combine(dataDir, "BraadDPS.ini");
            skin = Skin.Load(eq);
            Text = "Braad DPS"; FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
            StartPosition = FormStartPosition.Manual; MinimumSize = new Size(260, 170);
            Bounds = new Rectangle(60, 200, 330, 230);
            BackColor = Key; TransparencyKey = Key;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            LoadIni();
            menu.Opening += delegate { BuildMenu(); };
            BuildMenu();
            Scan();
            timer.Tick += delegate { Pump(); };
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { var c = base.CreateParams; if (Win) c.ExStyle |= 0x08000000 | 0x80; return c; }   // never steals focus from the game
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x21) { m.Result = (IntPtr)3; return; }   // clicks do not activate
            base.WndProc(ref m);
        }
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (Win)
            {
                tray = new NotifyIcon { Icon = SystemIcons.Application, Text = "Braad DPS", Visible = true, ContextMenuStrip = menu };
                tray.DoubleClick += delegate { Location = new Point(60, 200); };
            }
            timer.Start();
        }
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            timer.Stop(); SaveIni(); if (tray != null) tray.Visible = false; base.OnFormClosing(e);
        }

        void LoadIni()
        {
            try
            {
                foreach (var l in File.ReadAllLines(iniPath))
                {
                    int i = l.IndexOf('='); if (i < 0) continue;
                    string k = l.Substring(0, i), v = l.Substring(i + 1);
                    if (k == "bounds")
                    {
                        var a = v.Split(',').Select(int.Parse).ToArray();
                        var r = new Rectangle(a[0], a[1], Math.Max(260, a[2]), Math.Max(170, a[3]));
                        if (Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(r))) Bounds = r;
                    }
                    else if (k == "text") textSize = Math.Max(11, Math.Min(18, int.Parse(v)));
                    else if (k == "opacity") Opacity = Math.Max(0.4, Math.Min(1, int.Parse(v) / 100.0));
                    else if (k == "locked") locked = v == "1";
                    else if (k == "character" && v != "") pinned = v;
                }
            }
            catch { }
        }
        void SaveIni()
        {
            try
            {
                File.WriteAllLines(iniPath, new[] {
                    "bounds=" + Left + "," + Top + "," + Width + "," + Height, "text=" + textSize,
                    "opacity=" + (int)Math.Round(Opacity * 100), "locked=" + (locked ? 1 : 0), "character=" + pinned });
            }
            catch { }
        }

        string[] LogFiles()
        {
            try { return Directory.GetFiles(logs, "eqlog_*.txt").OrderByDescending(f => File.GetLastWriteTime(f)).ToArray(); }
            catch { return new string[0]; }
        }

        // Follows the character being played. With several boxes running it stays on one until that log goes quiet.
        void Scan()
        {
            lastScan = DateTime.Now;
            var files = LogFiles();
            if (pinned != null)
            {
                string p = files.FirstOrDefault(f => Path.GetFileName(f) == pinned);
                if (p != null) { if (tail == null || tail.Path != p) Use(p); return; }
            }
            if (tail == null) { if (files.Length > 0) Use(files[0]); }
            string busy = null;
            foreach (var f in files.Take(40))
            {
                long n = Tail.Len(f), o;
                if (sizes.TryGetValue(f, out o) && n > o && busy == null) busy = f;
                sizes[f] = n;
            }
            if (busy != null && tail != null && busy != tail.Path && (DateTime.Now - tail.Grew).TotalSeconds > 45) Use(busy);
        }
        void Use(string f) { tail = new Tail(f, 3000000); tail.Grew = DateTime.Now.AddSeconds(-40); view = -1; detail = null; scroll = 0; Invalidate(); }

        void Pump()
        {
            bool dirty = false;
            if (tail != null)
            {
                bool was = tail.P.InCombat;
                dirty = tail.Read(false);
                if (!dirty && (DateTime.Now - tail.Grew).TotalSeconds > 2) tail.P.Tick(DateTime.Now);
                if (was != tail.P.InCombat) dirty = true;
            }
            if ((DateTime.Now - lastScan).TotalSeconds > 3)
            {
                Scan();
                if (Win && IsHandleCreated && !menu.Visible) SetWindowPos(Handle, (IntPtr)(-1), 0, 0, 0, 0, 0x13);   // stay above the game
            }
            if (copied != DateTime.MinValue && (DateTime.Now - copied).TotalSeconds > 1.5) { copied = DateTime.MinValue; dirty = true; }
            if (dirty) Invalidate();
        }

        Fight Current()
        {
            if (tail == null) return null;
            if (session) return tail.P.Session();
            var f = tail.P.Fights;
            if (f.Count == 0) return null;
            return f[view < 0 || view >= f.Count ? f.Count - 1 : view];
        }

        // ---- menu
        void BuildMenu()
        {
            menu.Items.Clear();
            var who = new ToolStripMenuItem("Character");
            Item(who.DropDownItems, "Automatic", pinned == null, delegate { pinned = null; Scan(); });
            foreach (var f in LogFiles().Take(20))
            {
                string p = f, n = Path.GetFileName(f);
                Item(who.DropDownItems, Tail.Pretty(p), pinned == n, delegate { pinned = n; Use(p); });
            }
            menu.Items.Add(who);
            var size = new ToolStripMenuItem("Text size");
            foreach (int s in new[] { 11, 12, 14, 16, 18 }) { int k = s; Item(size.DropDownItems, k + " px", textSize == k, delegate { textSize = k; Invalidate(); }); }
            menu.Items.Add(size);
            var op = new ToolStripMenuItem("Opacity");
            foreach (int s in new[] { 100, 90, 80, 70, 60 }) { int k = s; Item(op.DropDownItems, k + "%", (int)Math.Round(Opacity * 100) == k, delegate { Opacity = k / 100.0; }); }
            menu.Items.Add(op);
            Item(menu.Items, "Lock position", locked, delegate { locked = !locked; });
            Item(menu.Items, "Reset session", false, delegate { if (tail != null) tail.P.SessionStart = tail.P.Fights.Count; Invalidate(); });
            menu.Items.Add(new ToolStripSeparator());
            Item(menu.Items, "Close meter", false, delegate { Close(); });
        }
        static void Item(ToolStripItemCollection c, string t, bool on, EventHandler h) { c.Add(new ToolStripMenuItem(t, null, h) { Checked = on }); }

        // ---- mouse
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right) { if (Win) SetForegroundWindow(Handle); menu.Show(Cursor.Position); return; }
            if (e.Button != MouseButtons.Left) return;
            pressed = true; dragging = false; down = Cursor.Position; downLoc = Location; downSize = Size;
            sizing = e.X > Width - 24 && e.Y > Height - 24;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            Cursor = !locked && e.X > Width - 24 && e.Y > Height - 24 ? Cursors.SizeNWSE : Cursors.Default;
            if (!pressed || locked) return;
            int dx = Cursor.Position.X - down.X, dy = Cursor.Position.Y - down.Y;
            if (!dragging && Math.Abs(dx) + Math.Abs(dy) < 5) return;
            dragging = true;
            if (sizing) Size = new Size(Math.Max(260, downSize.Width + dx), Math.Max(170, downSize.Height + dy));
            else Location = new Point(downLoc.X + dx, downLoc.Y + dy);
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || !pressed) return;
            pressed = false;
            if (dragging) { SaveIni(); return; }
            if (e.X > Width - 19 && e.Y < 19) { Close(); return; }
            foreach (var h in hot) if (h.Key.Contains(e.Location)) { Act(h.Value); return; }
        }
        protected override void OnMouseWheel(MouseEventArgs e) { scroll = Math.Max(0, scroll - Math.Sign(e.Delta)); Invalidate(); }

        void Act(string a)
        {
            if (tail == null) return;
            int n = tail.P.Fights.Count;
            if (a == "prev" && !session && n > 0) { view = Math.Max(0, (view < 0 ? n - 1 : view) - 1); scroll = 0; }
            else if (a == "next" && !session && view >= 0) { view++; if (view >= n - 1) view = -1; scroll = 0; }
            else if (a == "session") { session = !session; scroll = 0; }
            else if (a == "copy") { string s = Summary(); if (s != "") try { Clipboard.SetText(s); copied = DateTime.Now; } catch { } }
            else if (a == "back") { detail = null; scroll = 0; }
            else if (a.StartsWith("who:")) { detail = a.Substring(4); scroll = 0; }
            Invalidate();
        }

        public string Summary()
        {
            var f = Current(); if (f == null || f.Total == 0) return "";
            var s = new StringBuilder(f.Title + " in " + Clock(f.Seconds) + ", " + Num(f.Total / f.Seconds) + " dps");
            int i = 0;
            foreach (var w in f.Ranked())
            {
                string x = " | " + ++i + ". " + w.Name + " " + Num(w.Dmg / f.Seconds) + " (" + Num(w.Dmg) + ")";
                if (s.Length + x.Length > 240) break;
                s.Append(x);
            }
            return s.ToString();
        }

        public static string Num(double v)
        {
            var c = CultureInfo.InvariantCulture;
            if (v >= 999950) return (v / 1e6).ToString("0.00", c) + "m";
            if (v >= 10000) return (v / 1e3).ToString("0.0", c) + "k";
            return v.ToString("#,0", c);
        }
        static string Clock(double s) { int n = (int)s; return n >= 3600 ? n / 3600 + ":" + (n / 60 % 60).ToString("00") + ":" + (n % 60).ToString("00") : n / 60 + ":" + (n % 60).ToString("00"); }

        // ---- drawing
        void BuildBack()
        {
            int w = Width, h = Height;
            if (back != null) { if (back.Width == w && back.Height == h) return; back.Dispose(); }
            back = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(back))
            {
                g.InterpolationMode = InterpolationMode.NearestNeighbor; g.PixelOffsetMode = PixelOffsetMode.Half; g.CompositingMode = CompositingMode.SourceOver;
                var inner = new Rectangle(15, 14, w - 30, h - 28);
                using (var b = new SolidBrush(Color.FromArgb(255, 34, 34, 34))) g.FillRectangle(b, inner);
                if (skin.Rock != null) using (var tb = new TextureBrush(skin.Rock, WrapMode.TileFlipXY)) g.FillRectangle(tb, inner);
                using (var b = new SolidBrush(Color.FromArgb(70, 0, 0, 0))) g.FillRectangle(b, inner);
                if (skin.Frame == null)
                {
                    using (var p = new Pen(Silver, 2)) g.DrawRectangle(p, 13, 6, w - 26, h - 16);
                    using (var b = new SolidBrush(Color.Black)) g.FillRectangle(b, 70, 3, w - 140, 13);
                    using (var p = new Pen(Silver)) { g.DrawRectangle(p, 70, 3, w - 140, 13); g.DrawLine(p, w - 16, 5, w - 7, 14); g.DrawLine(p, w - 7, 5, w - 16, 14); }
                }
                else
                {
                    const int C = 72, E = 16;
                    P(g, 0, 0, C, E, 0, 0, C, E); P(g, 184, 0, C, E, w - C, 0, C, E);              // top corners
                    P(g, 72, 0, 16, E, C, 0, 16, E); P(g, 100, 0, 40, E, C + 16, 0, w - 2 * C - 32, E); P(g, 168, 0, 16, E, w - C - 16, 0, 16, E);
                    P(g, 0, E, E, C - E, 0, E, E, C - E); P(g, 240, E, E, C - E, w - E, E, E, C - E);  // sides
                    P(g, 0, 80, E, 90, 0, C, E, h - 2 * C); P(g, 240, 80, E, 90, w - E, C, E, h - 2 * C);
                    P(g, 0, 184, E, 56, 0, h - C, E, 56); P(g, 240, 184, E, 56, w - E, h - C, E, 56);
                    P(g, 0, 240, C, E, 0, h - E, C, E); P(g, 80, 240, 90, E, C, h - E, w - 2 * C, E); P(g, 184, 240, C, E, w - C, h - E, C, E);
                }
            }
            // Windows can only cut out one exact colour, so make the soft outer edge solid or clear.
            var k = back.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, back.PixelFormat);
            var d = new byte[k.Stride * h]; Marshal.Copy(k.Scan0, d, 0, d.Length);
            for (int i = 0; i < d.Length; i += 4)
            {
                if (d[i + 3] < 150) { d[i] = Key.B; d[i + 1] = Key.G; d[i + 2] = Key.R; }
                d[i + 3] = 255;
            }
            Marshal.Copy(d, 0, k.Scan0, d.Length); back.UnlockBits(k);
        }
        // Copies one piece of the skin's frame, stretching it if needed. Done by hand so every edge pixel is exact.
        void P(Graphics g, int sx, int sy, int sw, int sh, int x, int y, int w, int h)
        {
            if (w <= 0 || h <= 0) return;
            using (var b = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            {
                for (int j = 0; j < h; j++) for (int i = 0; i < w; i++) b.SetPixel(i, j, skin.Frame.GetPixel(sx + i * sw / w, sy + j * sh / h));
                g.DrawImage(b, new Rectangle(x, y, w, h), 0, 0, w, h, GraphicsUnit.Pixel);
            }
        }

        static readonly StringFormat L = new StringFormat(StringFormatFlags.NoWrap) { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
        static readonly StringFormat R = new StringFormat(StringFormatFlags.NoWrap) { LineAlignment = StringAlignment.Center, Alignment = StringAlignment.Far };
        static readonly StringFormat M = new StringFormat(StringFormatFlags.NoWrap) { LineAlignment = StringAlignment.Center, Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };

        static void T(Graphics g, string s, Font f, Color c, RectangleF r, StringFormat sf)
        {
            using (var b = new SolidBrush(Color.Black)) g.DrawString(s, f, b, new RectangleF(r.X + 1, r.Y + 1, r.Width, r.Height), sf);
            using (var b = new SolidBrush(c)) g.DrawString(s, f, b, r, sf);
        }
        void Btn(Graphics g, Rectangle r, string s, string act, bool on, bool enabled, Font f)
        {
            using (var b = new LinearGradientBrush(r, on ? Color.FromArgb(150, 92, 20) : Color.FromArgb(74, 74, 74), on ? Color.FromArgb(84, 48, 8) : Color.FromArgb(32, 32, 32), 90f)) g.FillRectangle(b, r);
            using (var p = new Pen(enabled ? Color.FromArgb(150, 150, 145) : Color.FromArgb(80, 80, 78))) g.DrawRectangle(p, r);
            T(g, s, f, enabled ? Silver : Color.FromArgb(100, 100, 96), r, M);
            hot.Add(new KeyValuePair<Rectangle, string>(r, act));
        }
        static void Bar(Graphics g, Rectangle r, double frac, bool me)
        {
            using (var b = new SolidBrush(Color.FromArgb(110, 0, 0, 0))) g.FillRectangle(b, r);
            int w = (int)Math.Round(r.Width * Math.Max(0, Math.Min(1, frac)));
            if (w < 1) return;
            var q = new Rectangle(r.X, r.Y, w, r.Height);
            Color a = me ? Color.FromArgb(196, 110, 22) : Color.FromArgb(58, 92, 128), z = me ? Color.FromArgb(104, 52, 6) : Color.FromArgb(24, 44, 68);
            using (var b = new LinearGradientBrush(q, a, z, 90f)) g.FillRectangle(b, q);
            using (var p = new Pen(Color.FromArgb(70, 255, 255, 255))) g.DrawLine(p, q.X, q.Y, q.Right - 1, q.Y);
        }

        protected override void OnPaint(PaintEventArgs e) { Render(e.Graphics); }

        public void Render(Graphics g)
        {
            BuildBack();
            g.DrawImageUnscaled(back, 0, 0);
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            hot.Clear();
            var f = Current();
            int x0 = 20, x1 = Width - 20, rowH = textSize + 7, rowsTop = 24 + textSize + 10, footY = Height - 20 - (textSize + 6);
            using (var small = new Font("Tahoma", 10, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var font = new Font("Tahoma", textSize, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var bold = new Font("Tahoma", textSize, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var big = new Font("Tahoma", textSize + 4, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                T(g, f == null ? "DPS" : f.Title, small, Silver, new RectangleF(86, 3, Width - 172, 14), M);
                var head = new RectangleF(x0, 20, x1 - x0, textSize + 10);
                if (tail == null) T(g, "No log yet. Type /log on in EverQuest.", font, Silver, head, L);
                else if (f == null || f.Total == 0)
                    T(g, tail.P.Me + ": waiting for combat", font, Silver, head, L);
                else
                {
                    bool live = !session && view < 0 && tail.P.InCombat;
                    T(g, Num(f.Total / f.Seconds) + " dps", big, live ? Amber : Silver, head, L);
                    T(g, Num(f.Total) + "  in  " + Clock(f.Seconds), font, Silver, head, R);
                    Fighter one;
                    if (detail != null && f.Who.TryGetValue(detail, out one)) Detail(g, f, one, x0, x1, rowsTop, rowH, footY, font, bold);
                    else Rows(g, f, x0, x1, rowsTop, rowH, footY, font, bold);
                }
                // footer
                int bh = textSize + 5, bw = bh + 4, total = tail == null ? 0 : tail.P.Fights.Count, at = view < 0 ? total : view + 1;
                int copyW = textSize * 5, sesW = textSize * 5;
                Btn(g, new Rectangle(x0, footY, bw, bh), "<", "prev", false, !session && at > 1, bold);
                Btn(g, new Rectangle(x0 + bw + 3, footY, bw, bh), ">", "next", false, !session && view >= 0, bold);
                Btn(g, new Rectangle(x1 - copyW - 4, footY, copyW, bh), copied != DateTime.MinValue ? "Copied" : "Copy", "copy", false, f != null, font);
                Btn(g, new Rectangle(x1 - copyW - sesW - 8, footY, sesW, bh), "Session", "session", session, true, font);
                int lx = x0 + 2 * bw + 8;
                string lab = session ? "" : at + "/" + total;
                T(g, lab, font, Dim, new RectangleF(lx, footY, x1 - copyW - sesW - 10 - lx, bh), L);
            }
        }

        void Rows(Graphics g, Fight f, int x0, int x1, int y, int rowH, int bottom, Font font, Font bold)
        {
            var all = f.Ranked();
            int fit = Math.Max(1, (bottom - 4 - y) / rowH);
            scroll = Math.Max(0, Math.Min(scroll, all.Count - fit));
            var idx = Enumerable.Range(scroll, Math.Min(fit, all.Count - scroll)).ToList();
            int mine = all.FindIndex(w => w.Name == tail.P.Me);
            if (scroll == 0 && mine >= fit) idx[idx.Count - 1] = mine;       // always keep yourself on the list
            double top = all[0].Dmg; long tot = Math.Max(1, f.Total);
            int cp = (int)(textSize * 2.9), cd = textSize * 4, cs = (int)(textSize * 3.9);
            foreach (int i in idx)
            {
                var w = all[i]; bool me = i == mine;
                var r = new Rectangle(x0, y, x1 - x0, rowH - 2);
                Bar(g, r, w.Dmg / top, me);
                T(g, (i + 1) + ". " + w.Name, me ? bold : font, Color.White, new RectangleF(r.X + 3, r.Y, r.Width - cp - cd - cs - 5, r.Height), L);
                T(g, Num(w.Dmg / f.Seconds), bold, Color.White, new RectangleF(r.Right - cp - cd - cs, r.Y, cs, r.Height), R);
                T(g, Num(w.Dmg), font, Silver, new RectangleF(r.Right - cp - cd, r.Y, cd, r.Height), R);
                T(g, (100.0 * w.Dmg / tot).ToString("0", CultureInfo.InvariantCulture) + "%", font, Silver, new RectangleF(r.Right - cp, r.Y, cp - 3, r.Height), R);
                hot.Add(new KeyValuePair<Rectangle, string>(r, "who:" + w.Name));
                y += rowH;
            }
        }

        void Detail(Graphics g, Fight f, Fighter w, int x0, int x1, int y, int rowH, int bottom, Font font, Font bold)
        {
            hot.Add(new KeyValuePair<Rectangle, string>(new Rectangle(x0, y, x1 - x0, bottom - 4 - y), "back"));
            T(g, "< " + w.Name + "  " + Num(w.Dmg / f.Seconds) + " dps", bold, w.Name == tail.P.Me ? Amber : Silver, new RectangleF(x0, y, x1 - x0, rowH), L);
            int ch = (int)(textSize * 3.4), cc = (int)(textSize * 3.4), cx = (int)(textSize * 3.6), cd = (int)(textSize * 3.8);
            float r1 = x1 - 3;
            T(g, "max", font, Dim, new RectangleF(r1 - cx, y, cx, rowH), R);
            T(g, "crit", font, Dim, new RectangleF(r1 - cx - cc, y, cc, rowH), R);
            T(g, "hits", font, Dim, new RectangleF(r1 - cx - cc - ch, y, ch, rowH), R);
            y += rowH;
            var all = w.By.Values.OrderByDescending(a => a.Dmg).ToList();
            int fit = Math.Max(1, (bottom - 4 - y) / rowH);
            scroll = Math.Max(0, Math.Min(scroll, all.Count - fit));
            foreach (var a in all.Skip(scroll).Take(fit))
            {
                var r = new Rectangle(x0, y, x1 - x0, rowH - 2);
                Bar(g, r, (double)a.Dmg / Math.Max(1, all[0].Dmg), w.Name == tail.P.Me);
                T(g, a.Name, font, Color.White, new RectangleF(r.X + 3, r.Y, r.Width - cx - cc - ch - cd - 5, r.Height), L);
                T(g, Num(a.Dmg), bold, Color.White, new RectangleF(r1 - cx - cc - ch - cd, r.Y, cd, r.Height), R);
                T(g, a.Hits.ToString(), font, Silver, new RectangleF(r1 - cx - cc - ch, r.Y, ch, r.Height), R);
                T(g, (100 * a.Crits / a.Hits) + "%", font, Silver, new RectangleF(r1 - cx - cc, r.Y, cc, r.Height), R);
                T(g, Num(a.Max), font, Silver, new RectangleF(r1 - cx, r.Y, cx, r.Height), R);
                y += rowH;
            }
        }

        public void Shot(string log, string png, int v, string who, bool ses)
        {
            Use(log); view = v; detail = who; if (ses) { session = true; tail.P.SessionStart = 0; }
            using (var b = new Bitmap(Width, Height)) { using (var g = Graphics.FromImage(b)) Render(g); b.Save(png, ImageFormat.Png); }
            Console.WriteLine(Summary());
        }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] a)
        {
            string here = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');
            if (a.Length == 2 && a[0] == "--parse")
            {
                var t = new Tail(a[1], long.MaxValue);
                foreach (var f in t.P.Fights)
                    Console.WriteLine(f.First.ToString("MM-dd HH:mm:ss") + "\t" + f.Seconds + "\t" + f.Title + "\t" + f.Total + "\t" +
                        string.Join("; ", f.Ranked().Select(w => w.Name + "=" + w.Dmg).ToArray()));
                return;
            }
            string eq = a.Length > 1 && a[0] == "--eq" ? a[1] : Path.GetDirectoryName(here);
            if (!Directory.Exists(Path.Combine(eq, "uifiles")))
            {
                MessageBox.Show("Put the BraadDPS folder inside your EverQuest folder, then start it again.", "Braad DPS");
                return;
            }
            Meter.Dpi();
            Application.EnableVisualStyles();
            var m = new Meter(eq, here);
            if (a.Length > 4 && a[2] == "--shot") { m.Shot(a[3], a[4], a.Length > 5 ? int.Parse(a[5]) : -1, a.Length > 6 && a[6] != "-" ? a[6] : null, a.Length > 7); return; }
            bool first;
            using (new System.Threading.Mutex(true, "BraadDPS", out first)) { if (first) Application.Run(m); }
        }
    }
}
