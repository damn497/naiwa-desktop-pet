using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace NaiWaPet
{
    enum Mood { Normal, Happy, Laugh, Surprised, Sleepy, Dizzy, Love }

    class Particle
    {
        public float X, Y, VX, VY, Born, Life, Size;
        public string Text;
        public Color Color;
    }

    public class PetForm : Form
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Point32 { public int X; public int Y; public Point32(int x, int y) { X = x; Y = y; } }
        [StructLayout(LayoutKind.Sequential)]
        struct Size32 { public int CX; public int CY; public Size32(int cx, int cy) { CX = cx; CY = cy; } }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        struct BlendFunction { public byte BlendOp; public byte BlendFlags; public byte SourceConstantAlpha; public byte AlphaFormat; }

        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref Point32 pptDst, ref Size32 psize,
            IntPtr hdcSrc, ref Point32 pptSrc, int crKey, ref BlendFunction pblend, int dwFlags);
        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll", ExactSpelling = true)]
        static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        static extern IntPtr CreateCompatibleDC(IntPtr hDC);
        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll", ExactSpelling = true)]
        static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);
        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        static extern bool DeleteObject(IntPtr hObject);

        const int WS_EX_LAYERED = 0x80000;
        const int WS_EX_TOOLWINDOW = 0x80;
        const int ULW_ALPHA = 0x02;

        Bitmap frog;
        System.Windows.Forms.Timer timer;
        Random rnd = new Random();
        double time = 0;
        double userScale = 1.0;
        bool facingLeft = false;

        Mood mood = Mood.Normal;
        double moodUntil = 0;
        double nextBlink = 2, blinkStart = -1;
        double gazeX = 0, gazeY = 0, gazeTargetX = 0, gazeTargetY = 0, nextWander = 4;

        double walkUntil = -1; int walkDir = -1;
        double danceUntil = -1;
        double jumpStart = -10; bool spinJump = false;
        double waveStart = -10;
        double sneezeStart = -10;
        double stretchStart = -10;
        bool sleeping = false;
        double lastInteract = 0;
        double nextAction = 5;

        // spring squash
        double squash = 0, squashVel = 0;
        double belly = 0; // feed fatness 0..1
        double burpAt = -1;

        // physics / throw
        bool flying = false;
        double velX = 0, velY = 0;
        double posX, posY;

        // drag / press
        bool dragging = false, dragMoved = false;
        Point dragOffset, downPos;
        double downTime = 0;
        List<double[]> dragTrail = new List<double[]>(); // t, x, y

        // poke combo
        int pokeCount = 0; double pokeWindowStart = 0;

        // bubble
        string bubbleText = "";
        double bubbleStart = 0, bubbleUntil = 0;

        List<Particle> particles = new List<Particle>();

        // features
        bool followMouse = false;
        bool soundOn = true;
        DateTime pomodoroEnd = DateTime.MinValue;
        bool waterReminder = false;
        DateTime nextWater = DateTime.MaxValue;
        int lastHourChimed = -1;

        ToolStripMenuItem miFollow, miWater, miSound, miAutoStart, miPomodoro;

        string[] phrases = new string[] {
            "呱！", "今天也要加油呀", "摸摸肚子，财运滚滚", "我在陪你干活呢",
            "TK 大卖！", "休息一下眼睛吧", "奶蛙报道！", "喝口水再继续",
            "订单来啦订单来啦", "你真棒，呱！", "眼珠子在看你哦",
            "把我扔出去试试？", "长按我有惊喜", "连戳我会怎样呢…"
        };
        string[] jokes = new string[] {
            "为什么青蛙不吃辣？因为它怕呱（挂）掉！",
            "奶蛙去面试，面试官问特长，它说：我特别能装，装可爱。",
            "什么蛙最有钱？金蟾。但我最可爱，呱。",
            "为什么电脑不怕冷？因为它有 Windows（窗户）还开着机。",
            "我昨天去健身了，练的是…肚子，越练越大。",
            "青蛙和奶茶的区别？一个呱呱叫，一个甜甜的，我两个都是。"
        };
        string[] fortunes = new string[] {
            "大吉 ★★★★★ 今天适合上新品，流量会眷顾你",
            "吉 ★★★★☆ 适合谈达人合作，佣金别定太低",
            "中吉 ★★★☆☆ 稳扎稳打，检查一下库存和售后",
            "小吉 ★★★☆☆ 适合学习，刷十条带货视频记钩子",
            "末吉 ★★☆☆☆ 今天别冲动进货，先测品再说",
            "大吉 ★★★★★ 财运在肚子里，摸摸我沾沾喜气"
        };

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_LAYERED | WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        public PetForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;

            Assembly asm = Assembly.GetExecutingAssembly();
            using (Stream s = asm.GetManifestResourceStream("NaiWaPet.frog.png"))
                frog = new Bitmap(s);

            Size = new Size(CanvasW(), CanvasH());
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            posX = wa.Right - Width - 30;
            posY = wa.Bottom - Height - 6;
            Location = new Point((int)posX, (int)posY);

            BuildMenu();

            MouseDown += OnMouseDown;
            MouseMove += OnMouseMove;
            MouseUp += OnMouseUp;
            MouseDoubleClick += delegate { SpinJump(); };
            MouseWheel += delegate(object sender, MouseEventArgs e) { ResizePet(e.Delta > 0 ? 1.08 : 0.93); };

            timer = new System.Windows.Forms.Timer();
            timer.Interval = 33;
            timer.Tick += delegate { Tick(); };
            timer.Start();

            int h = DateTime.Now.Hour;
            if (h >= 23 || h < 5) Say("这么晚还不睡？奶蛙陪你，但别熬太久");
            else Say("奶蛙 2.0 报道！眼睛会动了哦");
            Render();
        }

        int CanvasW() { return (int)(380 * userScale); }
        int CanvasH() { return (int)(410 * userScale); }
        Rectangle WorkArea() { return Screen.FromControl(this).WorkingArea; }
        double GroundY() { return WorkArea().Bottom - Height - 6; }

        // ---------- menu ----------
        ToolStripMenuItem Item(string text, EventHandler onClick)
        {
            ToolStripMenuItem it = new ToolStripMenuItem(text);
            if (onClick != null) it.Click += onClick;
            return it;
        }

        void BuildMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();

            ToolStripMenuItem play = Item("陪我玩", null);
            play.DropDownItems.Add(Item("摸摸头", delegate { PatHead(); }));
            play.DropDownItems.Add(Item("戳肚子", delegate { PokeBelly(); }));
            play.DropDownItems.Add(Item("喂块蛋糕", delegate { Feed(); }));
            play.DropDownItems.Add(Item("跳支舞", delegate { Dance(); }));
            play.DropDownItems.Add(Item("转圈跳", delegate { SpinJump(); }));
            play.DropDownItems.Add(Item("去散步", delegate { StartWalk(); }));
            menu.Items.Add(play);

            ToolStripMenuItem tools = Item("小工具", null);
            tools.DropDownItems.Add(Item("今日运势", delegate { Fortune(); }));
            tools.DropDownItems.Add(Item("讲个笑话", delegate { Say(jokes[rnd.Next(jokes.Length)]); SetMood(Mood.Laugh, 2); }));
            tools.DropDownItems.Add(Item("现在几点", delegate { ReportTime(); }));
            miPomodoro = Item("专注 25 分钟", delegate { TogglePomodoro(); });
            tools.DropDownItems.Add(miPomodoro);
            miWater = Item("提醒我喝水", delegate { ToggleWater(); });
            tools.DropDownItems.Add(miWater);
            miFollow = Item("跟随鼠标", delegate { followMouse = !followMouse; Say(followMouse ? "好，我跟着你的鼠标走" : "不跟了，我歇会儿"); Wake(); });
            tools.DropDownItems.Add(miFollow);
            menu.Items.Add(tools);

            ToolStripMenuItem settings = Item("设置", null);
            settings.DropDownItems.Add(Item("变大一点", delegate { ResizePet(1.15); }));
            settings.DropDownItems.Add(Item("变小一点", delegate { ResizePet(0.87); }));
            miSound = Item("声音", delegate { soundOn = !soundOn; if (soundOn) Beep(880, 80); });
            settings.DropDownItems.Add(miSound);
            miAutoStart = Item("开机自启", delegate { ToggleAutoStart(); });
            settings.DropDownItems.Add(miAutoStart);
            menu.Items.Add(settings);

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Item("退出桌宠", delegate { Close(); }));

            menu.Opening += delegate
            {
                miFollow.Checked = followMouse;
                miWater.Checked = waterReminder;
                miSound.Checked = soundOn;
                miAutoStart.Checked = IsAutoStart();
                miPomodoro.Checked = pomodoroEnd > DateTime.Now;
                miPomodoro.Text = pomodoroEnd > DateTime.Now ? "取消专注" : "专注 25 分钟";
            };
            ContextMenuStrip = menu;
        }

        bool IsAutoStart()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                    return k != null && k.GetValue("NaiWaPet") != null;
            }
            catch { return false; }
        }

        void ToggleAutoStart()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (IsAutoStart()) { k.DeleteValue("NaiWaPet", false); Say("开机自启关啦"); }
                    else { k.SetValue("NaiWaPet", "\"" + Application.ExecutablePath + "\""); Say("好，开机我就自己出来陪你"); }
                }
            }
            catch { Say("设置失败了，呱"); }
        }

        // ---------- actions ----------
        void Wake() { lastInteract = time; if (sleeping) { sleeping = false; bubbleUntil = 0; } }
        void SetMood(Mood m, double seconds) { mood = m; moodUntil = time + seconds; }
        void Say() { Say(phrases[rnd.Next(phrases.Length)]); }
        void Say(string text)
        {
            bubbleText = text;
            bubbleStart = time;
            bubbleUntil = time + Math.Max(2.6, text.Length * 0.22);
        }

        void Beep(int freq, int ms)
        {
            if (!soundOn) return;
            ThreadPool.QueueUserWorkItem(delegate { try { Console.Beep(freq, ms); } catch { } });
        }
        void Boing()
        {
            if (!soundOn) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { Console.Beep(320, 60); Console.Beep(520, 60); Console.Beep(760, 90); } catch { }
            });
        }

        void PatHead()
        {
            Wake(); SetMood(Mood.Love, 1.8);
            Say(new string[] { "嘿嘿，摸头杀", "头顶暖暖的", "再摸一下嘛" }[rnd.Next(3)]);
            SpawnParticles("♥", 6, Color.FromArgb(240, 90, 130));
            squashVel -= 2.2;
        }

        void PokeBelly()
        {
            Wake(); SetMood(Mood.Laugh, 1.4);
            Say(new string[] { "哈哈痒痒的", "肚子是财运开关", "呱哈哈" }[rnd.Next(3)]);
            SpawnParticles("♥", 4, Color.FromArgb(240, 90, 130));
            squashVel -= 3.2; Beep(620, 70);
        }

        void TickleFoot()
        {
            Wake(); SetMood(Mood.Surprised, 1.2);
            Say("哎呀脚底板痒！");
            Jump(false);
        }

        void Feed()
        {
            Wake(); SetMood(Mood.Happy, 2.5);
            belly = Math.Min(1.0, belly + 0.55);
            burpAt = time + 4 + rnd.NextDouble() * 3;
            Say(new string[] { "啊呜，好吃！", "蛋糕！奶蛙最爱", "肚子又圆了一点" }[rnd.Next(3)]);
            SpawnParticles("♥", 8, Color.FromArgb(240, 90, 130));
            squashVel -= 2.5;
        }

        void Dance()
        {
            Wake(); danceUntil = time + 9; walkUntil = -1;
            SetMood(Mood.Happy, 9);
            Say("音乐起！奶蛙开跳");
            Boing();
        }

        void Jump(bool spin)
        {
            Wake();
            if (jumpStart > time - 0.8) return;
            jumpStart = time; spinJump = spin;
            squashVel += 2.0;
            Boing();
        }
        void SpinJump() { Jump(true); Say("看我转圈圈！"); SetMood(Mood.Happy, 1.5); }

        void StartWalk()
        {
            Wake();
            walkDir = rnd.Next(2) == 0 ? -1 : 1;
            facingLeft = walkDir < 0;
            walkUntil = time + 3.5 + rnd.NextDouble() * 4;
        }

        void Fortune()
        {
            Wake();
            int seed = DateTime.Now.Year * 10000 + DateTime.Now.Month * 100 + DateTime.Now.Day;
            Random dayRnd = new Random(seed);
            Say("今日运势：" + fortunes[dayRnd.Next(fortunes.Length)]);
            SetMood(Mood.Happy, 3);
            SpawnParticles("✦", 7, Color.FromArgb(245, 180, 40));
        }

        void ReportTime()
        {
            Wake();
            DateTime now = DateTime.Now;
            string[] week = new string[] { "日", "一", "二", "三", "四", "五", "六" };
            Say("现在是 " + now.ToString("HH:mm") + "，星期" + week[(int)now.DayOfWeek] + "，呱");
        }

        void TogglePomodoro()
        {
            Wake();
            if (pomodoroEnd > DateTime.Now)
            {
                pomodoroEnd = DateTime.MinValue;
                Say("专注取消啦，休息一下也好");
            }
            else
            {
                pomodoroEnd = DateTime.Now.AddMinutes(25);
                Say("开始专注 25 分钟，我陪你，不吵你");
                SetMood(Mood.Happy, 2);
            }
        }

        void ToggleWater()
        {
            Wake();
            waterReminder = !waterReminder;
            if (waterReminder)
            {
                nextWater = DateTime.Now.AddMinutes(30);
                Say("好，每 30 分钟提醒你喝水");
            }
            else Say("喝水提醒关啦，自己记得喝哦");
        }

        void ResizePet(double factor)
        {
            double old = userScale;
            userScale = Math.Max(0.55, Math.Min(1.8, userScale * factor));
            if (Math.Abs(userScale - old) < 0.001) return;
            double bottom = posY + Height, centerX = posX + Width / 2.0;
            Size = new Size(CanvasW(), CanvasH());
            posX = centerX - Width / 2.0;
            posY = bottom - Height;
            ClampPos();
            Wake();
            Render();
        }

        void ClampPos()
        {
            Rectangle wa = WorkArea();
            posX = Math.Max(wa.Left - Width / 3.0, Math.Min(wa.Right - Width * 2.0 / 3.0, posX));
            posY = Math.Max(wa.Top - Height / 3.0, Math.Min(wa.Bottom - Height / 2.0, posY));
        }

        void SpawnParticles(string text, int count, Color color)
        {
            float cx = CanvasW() / 2f, cy = CanvasH() - 200f * (float)userScale;
            for (int i = 0; i < count; i++)
            {
                Particle p = new Particle();
                p.X = cx + (float)(rnd.NextDouble() - 0.5) * 130 * (float)userScale;
                p.Y = cy + (float)(rnd.NextDouble() - 0.5) * 60 * (float)userScale;
                p.VX = (float)(rnd.NextDouble() - 0.5) * 36;
                p.VY = -46 - (float)rnd.NextDouble() * 42;
                p.Born = (float)time; p.Life = 1.5f;
                p.Text = text; p.Color = color;
                p.Size = 14 + (float)rnd.NextDouble() * 10;
                particles.Add(p);
            }
        }

        // ---------- mouse ----------
        void OnMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            dragging = true; dragMoved = false;
            flying = false;
            downPos = Cursor.Position;
            downTime = time;
            dragOffset = new Point(Cursor.Position.X - (int)posX, Cursor.Position.Y - (int)posY);
            dragTrail.Clear();
            dragTrail.Add(new double[] { time, Cursor.Position.X, Cursor.Position.Y });
            Wake();
            if (mood == Mood.Sleepy) { SetMood(Mood.Surprised, 0.8); Say("醒啦醒啦"); }
        }

        void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (!dragging) return;
            Point p = Cursor.Position;
            if (Math.Abs(p.X - downPos.X) + Math.Abs(p.Y - downPos.Y) > 7) dragMoved = true;
            dragTrail.Add(new double[] { time, p.X, p.Y });
            while (dragTrail.Count > 2 && time - dragTrail[0][0] > 0.16) dragTrail.RemoveAt(0);
            if (dragMoved)
            {
                double newX = p.X - dragOffset.X, newY = p.Y - dragOffset.Y;
                facingLeft = newX < posX - 2 ? true : (newX > posX + 2 ? false : facingLeft);
                posX = newX; posY = newY;
                walkUntil = -1; danceUntil = -1;
                Render();
            }
        }

        void OnMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || !dragging) return;
            dragging = false;
            Wake();
            double held = time - downTime;

            if (!dragMoved)
            {
                if (held > 0.55)
                {
                    // charged launch easter egg
                    double power = Math.Min(1.0, (held - 0.55) / 1.1);
                    flying = true;
                    velX = (rnd.NextDouble() - 0.5) * 260;
                    velY = -(620 + power * 780);
                    spinJump = power > 0.55;
                    jumpStart = time;
                    SetMood(Mood.Surprised, 1.4);
                    Say(power > 0.55 ? "蓄力发射——！" : "弹起来啦！");
                    Boing();
                    return;
                }
                RegisterPoke(e.Location);
                return;
            }

            // throw physics from drag velocity
            if (dragTrail.Count >= 2)
            {
                double[] first = dragTrail[0], last = dragTrail[dragTrail.Count - 1];
                double dt = Math.Max(0.03, last[0] - first[0]);
                velX = (last[1] - first[1]) / dt;
                velY = (last[2] - first[2]) / dt;
                double speed = Math.Sqrt(velX * velX + velY * velY);
                if (speed > 260)
                {
                    flying = true;
                    velX = Math.Max(-1500, Math.Min(1500, velX));
                    velY = Math.Max(-1500, Math.Min(1500, velY));
                    SetMood(Mood.Surprised, 1.2);
                    Say(speed > 950 ? "飞——起——来——啦！" : "哇，扔我！");
                    return;
                }
            }
            // gentle drop: fall to ground if high up
            if (posY < GroundY() - 130)
            {
                flying = true; velX = 0; velY = 60;
                SetMood(Mood.Surprised, 1);
                Say("啊——要掉下去了");
            }
            else ClampPos();
        }

        void RegisterPoke(Point loc)
        {
            if (time - pokeWindowStart > 4) { pokeWindowStart = time; pokeCount = 0; }
            pokeCount++;

            if (pokeCount >= 10)
            {
                pokeCount = 0; pokeWindowStart = time;
                SetMood(Mood.Dizzy, 3.2);
                spinJump = true; jumpStart = time;
                Say("别戳啦…奶蛙要晕了，天旋地转呱…");
                SpawnParticles("✦", 10, Color.FromArgb(245, 180, 40));
                Beep(300, 160);
                return;
            }

            float frogTop = CanvasH() - 14f * (float)userScale - 235f * (float)userScale;
            float frogH = 235f * (float)userScale;
            double rel = (loc.Y - frogTop) / frogH;
            if (rel < 0.24) PatHead();
            else if (rel > 0.82) TickleFoot();
            else PokeBelly();
        }

        // ---------- tick ----------
        void Tick()
        {
            double dt = 0.033;
            time += dt;

            if (mood != Mood.Normal && time > moodUntil && !sleeping) mood = Mood.Normal;
            belly = Math.Max(0, belly - dt * 0.02);

            if (burpAt > 0 && time >= burpAt)
            {
                burpAt = -1;
                Say("嗝~ 吃饱了，呱");
                SetMood(Mood.Happy, 1.5);
                squashVel -= 1.6;
                Beep(210, 110);
            }

            // blink
            if (time >= nextBlink) { blinkStart = time; nextBlink = time + 1.8 + rnd.NextDouble() * 3.2; }
            // gaze wander
            if (time >= nextWander)
            {
                nextWander = time + 2.5 + rnd.NextDouble() * 3;
                gazeTargetX = (rnd.NextDouble() - 0.5) * 1.4;
                gazeTargetY = (rnd.NextDouble() - 0.5) * 0.9;
            }
            UpdateGaze(dt);

            // sleep
            if (!sleeping && time - lastInteract > 90 && pomodoroEnd <= DateTime.Now)
            {
                sleeping = true;
                SetMood(Mood.Sleepy, 9999);
                Say("Zzz…");
                bubbleUntil = time + 9999;
            }

            // autonomous actions
            if (!sleeping && !dragging && !flying && time >= nextAction)
            {
                nextAction = time + 6 + rnd.NextDouble() * 9;
                int act = rnd.Next(10);
                if (pomodoroEnd > DateTime.Now)
                {
                    if (act < 3) waveStart = time;
                }
                else if (act <= 2) StartWalk();
                else if (act == 3) Say();
                else if (act == 4) waveStart = time;
                else if (act == 5) Jump(false);
                else if (act == 6) { sneezeStart = time; SetMood(Mood.Surprised, 0.9); Say("阿嚏！"); Beep(980, 60); }
                else if (act == 7) { stretchStart = time; Say("伸个懒腰~"); }
                else if (act == 8) Dance();
                else Say();
            }

            // timers: pomodoro / water / hourly
            if (pomodoroEnd != DateTime.MinValue && pomodoroEnd <= DateTime.Now)
            {
                pomodoroEnd = DateTime.MinValue;
                Say("专注完成！你太棒了，休息五分钟吧");
                Dance();
                SpawnParticles("✦", 12, Color.FromArgb(245, 180, 40));
            }
            if (waterReminder && DateTime.Now >= nextWater)
            {
                nextWater = DateTime.Now.AddMinutes(30);
                Say("喝水时间到！奶蛙监督你喝一杯");
                SetMood(Mood.Happy, 2.5);
                Beep(880, 120);
            }
            DateTime now = DateTime.Now;
            if (now.Minute == 0 && lastHourChimed != now.Hour && now.Hour >= 8 && now.Hour <= 22)
            {
                lastHourChimed = now.Hour;
                if (!sleeping) Say("整点啦，现在 " + now.Hour + " 点，起来活动一下");
            }

            // movement
            if (flying) StepPhysics(dt);
            else if (!dragging && followMouse && !sleeping) StepFollow(dt);
            else if (!dragging && time < walkUntil) StepWalk(dt);

            if (time < danceUntil && rnd.NextDouble() < 0.10)
                SpawnParticles("♪", 1, Color.FromArgb(120, 90, 220));

            // spring squash physics
            double springK = 90, damping = 9;
            squashVel += (-springK * squash - damping * squashVel) * dt;
            squash += squashVel * dt;
            squash = Math.Max(-0.45, Math.Min(0.45, squash));

            particles.RemoveAll(delegate(Particle p) { return time - p.Born > p.Life; });
            foreach (Particle p in particles) { p.X += p.VX * (float)dt; p.Y += p.VY * (float)dt; p.VY -= 14 * (float)dt; }

            Location = new Point((int)Math.Round(posX), (int)Math.Round(posY));
            Render();
        }

        void UpdateGaze(double dt)
        {
            double tx = gazeTargetX, ty = gazeTargetY;
            Point cur = Cursor.Position;
            double eyeScreenX = posX + Width / 2.0;
            double eyeScreenY = posY + Height - 235 * userScale;
            double dx = cur.X - eyeScreenX, dy = cur.Y - eyeScreenY;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            if (dist < 620 && !sleeping)
            {
                tx = Math.Max(-1, Math.Min(1, dx / 260.0));
                ty = Math.Max(-0.8, Math.Min(0.9, dy / 260.0));
            }
            if (dragging) { tx = 0; ty = 1; }
            double k = Math.Min(1, dt * 9);
            gazeX += (tx - gazeX) * k;
            gazeY += (ty - gazeY) * k;
        }

        void StepWalk(double dt)
        {
            Rectangle wa = WorkArea();
            posX += walkDir * 68 * userScale * dt;
            if (posX < wa.Left - 30) { walkDir = 1; facingLeft = false; }
            if (posX + Width > wa.Right + 30) { walkDir = -1; facingLeft = true; }
        }

        void StepFollow(double dt)
        {
            Point cur = Cursor.Position;
            double targetX = cur.X - Width / 2.0 - 90;
            double targetY = Math.Min(GroundY(), cur.Y - Height + 130);
            double dx = targetX - posX, dy = targetY - posY;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            if (dist > 46)
            {
                double speed = Math.Min(430, 130 + dist * 1.5);
                posX += dx / dist * speed * dt;
                posY += dy / dist * speed * dt;
                facingLeft = dx < -6 ? true : (dx > 6 ? false : facingLeft);
                walkUntil = time + 0.2; // reuse walk bobbing
                walkDir = dx < 0 ? -1 : 1;
            }
        }

        void StepPhysics(double dt)
        {
            Rectangle wa = WorkArea();
            velY += 2100 * dt;
            posX += velX * dt;
            posY += velY * dt;
            double ground = GroundY();

            if (posX < wa.Left - Width * 0.25) { posX = wa.Left - Width * 0.25; velX = Math.Abs(velX) * 0.72; squashVel -= 2; Beep(240, 50); }
            if (posX > wa.Right - Width * 0.75) { posX = wa.Right - Width * 0.75; velX = -Math.Abs(velX) * 0.72; squashVel -= 2; Beep(240, 50); }
            if (posY < wa.Top - Height * 0.4) { posY = wa.Top - Height * 0.4; velY = Math.Abs(velY) * 0.6; }

            if (posY >= ground)
            {
                posY = ground;
                if (Math.Abs(velY) > 340)
                {
                    double impact = Math.Min(1, Math.Abs(velY) / 1300.0);
                    squashVel -= 3 + impact * 6;
                    velY = -velY * 0.46;
                    velX *= 0.78;
                    if (impact > 0.55) { Say("哎哟，肚子着地！"); SetMood(Mood.Dizzy, 1.6); }
                    Beep(180, 70);
                    SpawnParticles("✦", 5, Color.FromArgb(200, 180, 140));
                }
                else
                {
                    flying = false;
                    velX = 0; velY = 0;
                    squashVel -= 2.4;
                    if (mood == Mood.Surprised) SetMood(Mood.Happy, 1.4);
                }
            }
            if (Math.Abs(velX) > 40) facingLeft = velX < 0;
        }

        // ---------- render ----------
        void Render()
        {
            int cw = CanvasW(), ch = CanvasH();
            if (Width != cw || Height != ch) Size = new Size(cw, ch);
            float s = (float)userScale;

            using (Bitmap bmp = new Bitmap(cw, ch, PixelFormat.Format32bppPArgb))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                g.Clear(Color.Transparent);

                float frogH = 235f * s;
                float frogW = frogH * frog.Width / frog.Height;
                float centerX = cw / 2f;
                float groundY = ch - 14f * s;

                bool walking = time < walkUntil && !dragging && !flying;
                bool dancing = time < danceUntil && !dragging && !flying;
                double bob = 0, tilt = 0, lift = 0, extraRot = 0;
                double scaleX = 1 + belly * 0.16, scaleY = 1;

                if (sleeping)
                {
                    bob = Math.Sin(time * 1.15) * 2.2 * s;
                    tilt = Math.Sin(time * 1.15) * 1.6;
                    scaleY = 1 + Math.Sin(time * 1.15) * 0.012;
                }
                else if (dancing)
                {
                    double beat = time * 7.2;
                    bob = -Math.Abs(Math.Sin(beat)) * 17 * s;
                    tilt = Math.Sin(beat) * 10;
                    scaleX *= 1 + Math.Sin(beat * 2) * 0.05;
                    scaleY *= 1 - Math.Sin(beat * 2) * 0.05;
                    if (Math.Sin(time * 0.9) > 0.985) extraRot = 0;
                }
                else if (walking)
                {
                    bob = -Math.Abs(Math.Sin(time * 10)) * 10 * s;
                    tilt = Math.Sin(time * 10) * 5.5;
                    scaleY *= 1 + Math.Sin(time * 20) * 0.02;
                }
                else
                {
                    bob = Math.Sin(time * 2.3) * 3.6 * s;
                    tilt = Math.Sin(time * 1.7) * 2.2;
                    scaleY *= 1 + Math.Sin(time * 2.3) * 0.014; // breathing
                    scaleX *= 1 - Math.Sin(time * 2.3) * 0.008;
                }

                double waveAge = time - waveStart;
                if (waveAge >= 0 && waveAge < 1.3)
                    tilt += Math.Sin(waveAge * 17) * 7 * (1 - waveAge / 1.3);

                double sneezeAge = time - sneezeStart;
                if (sneezeAge >= 0 && sneezeAge < 0.55)
                {
                    double k = Math.Sin(sneezeAge / 0.55 * Math.PI);
                    tilt += k * 13; bob += k * 7 * s;
                }

                double stretchAge = time - stretchStart;
                if (stretchAge >= 0 && stretchAge < 1.6)
                {
                    double k = Math.Sin(stretchAge / 1.6 * Math.PI);
                    scaleY *= 1 + 0.13 * k; scaleX *= 1 - 0.06 * k; bob -= k * 5 * s;
                }

                double jumpAge = time - jumpStart;
                if (jumpAge >= 0 && jumpAge < 0.8 && !flying)
                {
                    double p = jumpAge / 0.8;
                    lift = Math.Sin(p * Math.PI) * 100 * s;
                    if (spinJump) extraRot = p * 360;
                    else tilt += Math.Sin(p * Math.PI * 2) * 6;
                }
                if (flying)
                {
                    tilt = Math.Max(-24, Math.Min(24, velX * 0.018));
                    scaleY *= 1 + Math.Min(0.16, Math.Abs(velY) / 7000.0);
                    scaleX *= 1 - Math.Min(0.09, Math.Abs(velY) / 12000.0);
                    if (spinJump && Math.Abs(velY) > 500) extraRot = (time * 540) % 360;
                }
                if (dragging && dragMoved)
                {
                    tilt = Math.Sin(time * 9) * 6;
                    scaleY *= 1.07; scaleX *= 0.94;
                }
                if (dragging && !dragMoved && time - downTime > 0.55)
                {
                    double charge = Math.Min(1, (time - downTime - 0.55) / 1.1);
                    scaleY *= 1 - 0.24 * charge;
                    scaleX *= 1 + 0.20 * charge;
                    bob += charge * 10 * s;
                    tilt += Math.Sin(time * 42) * 2.2 * charge; // trembling
                }

                // spring squash applied last
                scaleY *= 1 + squash * 0.55;
                scaleX *= 1 - squash * 0.42;

                // shadow
                float liftFrac = (float)Math.Max(0, Math.Min(1, lift / (200 * s) + (flying ? 0.35 : 0)));
                float shadowW = frogW * 0.74f * (1 - liftFrac * 0.45f);
                using (SolidBrush sb = new SolidBrush(Color.FromArgb((int)(58 * (1 - liftFrac * 0.55f)), 0, 0, 0)))
                    g.FillEllipse(sb, centerX - shadowW / 2, groundY - 8 * s, shadowW, 16 * s);

                GraphicsState state = g.Save();
                g.TranslateTransform(centerX, (float)(groundY + bob - lift));
                g.RotateTransform((float)(tilt + extraRot));
                g.ScaleTransform((facingLeft ? -1f : 1f) * (float)scaleX, (float)scaleY);
                g.DrawImage(frog, -frogW / 2, -frogH, frogW, frogH);
                DrawFace(g, frogW, frogH, s);
                g.Restore(state);

                DrawParticles(g, s);
                DrawBubble(g, cw, centerX, groundY - frogH + (float)(bob - lift) * 0.35f, s);

                PushToWindow(bmp);
            }
        }

        PointF FacePoint(float frogW, float frogH, double relX, double relY)
        {
            return new PointF(-frogW / 2 + (float)relX * frogW, -frogH + (float)relY * frogH);
        }

        void DrawFace(Graphics g, float frogW, float frogH, float s)
        {
            // face landmarks in frog-blank.png (598x720)
            PointF eyeL = FacePoint(frogW, frogH, 272.0 / 598, 52.0 / 720);
            PointF eyeR = FacePoint(frogW, frogH, 357.0 / 598, 43.0 / 720);
            PointF mouth = FacePoint(frogW, frogH, 322.0 / 598, 90.0 / 720);
            float rxL = frogW * 0.046f, ryL = frogH * 0.031f;
            float rxR = frogW * 0.035f, ryR = frogH * 0.027f;

            double blinkAge = time - blinkStart;
            double blinkK = (blinkAge >= 0 && blinkAge < 0.18) ? Math.Sin(blinkAge / 0.18 * Math.PI) : 0;
            bool talking = time < bubbleUntil && !sleeping && (time - bubbleStart) < bubbleText.Length * 0.09 + 0.4;

            // blush
            if (mood == Mood.Happy || mood == Mood.Love || mood == Mood.Laugh)
            {
                using (SolidBrush blush = new SolidBrush(Color.FromArgb(105, 248, 130, 140)))
                {
                    PointF c1 = FacePoint(frogW, frogH, 238.0 / 598, 88.0 / 720);
                    PointF c2 = FacePoint(frogW, frogH, 385.0 / 598, 78.0 / 720);
                    g.FillEllipse(blush, c1.X - 13 * s, c1.Y - 6 * s, 26 * s, 12 * s);
                    g.FillEllipse(blush, c2.X - 10 * s, c2.Y - 5 * s, 20 * s, 10 * s);
                }
            }

            DrawEye(g, eyeL, rxL, ryL, blinkK, s, true);
            DrawEye(g, eyeR, rxR, ryR, blinkK, s, false);

            // brows
            if (mood == Mood.Surprised || mood == Mood.Dizzy)
            {
                using (Pen brow = new Pen(Color.FromArgb(120, 85, 40), 2.2f * s))
                {
                    brow.StartCap = LineCap.Round; brow.EndCap = LineCap.Round;
                    float raise = mood == Mood.Surprised ? 5 * s : 0;
                    g.DrawArc(brow, eyeL.X - rxL, eyeL.Y - ryL - 9 * s - raise, rxL * 2, ryL * 1.5f, 200, 140);
                    g.DrawArc(brow, eyeR.X - rxR, eyeR.Y - ryR - 8 * s - raise, rxR * 2, ryR * 1.5f, 200, 140);
                }
            }

            DrawMouth(g, mouth, frogW, s, talking);
        }

        void DrawEye(Graphics g, PointF c, float rx, float ry, double blinkK, float s, bool isLeft)
        {
            if (mood == Mood.Happy || mood == Mood.Laugh)
            {
                using (Pen pen = new Pen(Color.FromArgb(45, 40, 30), 3.2f * s))
                {
                    pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                    g.DrawArc(pen, c.X - rx, c.Y - ry * 0.4f, rx * 2, ry * 1.9f, 180, 180);
                }
                return;
            }
            if (mood == Mood.Sleepy || sleeping)
            {
                using (Pen pen = new Pen(Color.FromArgb(45, 40, 30), 3f * s))
                {
                    pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                    g.DrawArc(pen, c.X - rx, c.Y - ry * 1.5f, rx * 2, ry * 1.9f, 15, 150);
                }
                return;
            }
            if (mood == Mood.Dizzy)
            {
                using (Pen pen = new Pen(Color.FromArgb(45, 40, 30), 3.2f * s))
                {
                    pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                    float r = rx * 0.72f;
                    g.DrawLine(pen, c.X - r, c.Y - r, c.X + r, c.Y + r);
                    g.DrawLine(pen, c.X + r, c.Y - r, c.X - r, c.Y + r);
                }
                return;
            }
            if (mood == Mood.Love)
            {
                using (Font f = new Font("Segoe UI Symbol", rx * 1.7f, FontStyle.Bold))
                using (SolidBrush b = new SolidBrush(Color.FromArgb(238, 80, 120)))
                {
                    SizeF ts = g.MeasureString("♥", f);
                    g.DrawString("♥", f, b, c.X - ts.Width / 2, c.Y - ts.Height / 2);
                }
                return;
            }

            float openK = (float)(1 - blinkK * 0.92);
            float eyeRy = Math.Max(1.2f * s, ry * openK * (mood == Mood.Surprised ? 1.18f : 1f));
            float eyeRx = rx * (mood == Mood.Surprised ? 1.12f : 1f);

            using (SolidBrush white = new SolidBrush(Color.FromArgb(172, 208, 178)))
                g.FillEllipse(white, c.X - eyeRx, c.Y - eyeRy, eyeRx * 2, eyeRy * 2);
            using (Pen rim = new Pen(Color.FromArgb(90, 120, 95, 80), 1.2f * s))
                g.DrawEllipse(rim, c.X - eyeRx, c.Y - eyeRy, eyeRx * 2, eyeRy * 2);

            if (openK > 0.25f)
            {
                double gx = facingLeft ? -gazeX : gazeX;
                float pupilR = eyeRx * (mood == Mood.Surprised ? 0.42f : 0.58f);
                float px = c.X + (float)gx * eyeRx * 0.38f;
                float py = c.Y + (float)gazeY * eyeRy * 0.42f;
                using (SolidBrush pupil = new SolidBrush(Color.FromArgb(22, 20, 18)))
                    g.FillEllipse(pupil, px - pupilR, py - pupilR * openK, pupilR * 2, pupilR * 2 * openK);
                using (SolidBrush hi = new SolidBrush(Color.FromArgb(235, 255, 255, 255)))
                    g.FillEllipse(hi, px - pupilR * 0.45f, py - pupilR * 0.62f, pupilR * 0.55f, pupilR * 0.55f);
            }
        }

        void DrawMouth(Graphics g, PointF m, float frogW, float s, bool talking)
        {
            float mw = frogW * 0.125f;
            Color dark = Color.FromArgb(88, 42, 26);

            if (mood == Mood.Sleepy || sleeping)
            {
                using (Pen pen = new Pen(dark, 2.6f * s))
                {
                    pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                    g.DrawArc(pen, m.X - mw * 0.32f, m.Y - 7 * s, mw * 0.64f, 13 * s, 20, 140);
                }
                return;
            }
            if (mood == Mood.Surprised || mood == Mood.Dizzy)
            {
                using (SolidBrush b = new SolidBrush(dark))
                    g.FillEllipse(b, m.X - 7 * s, m.Y - 8 * s, 14 * s, 17 * s);
                return;
            }
            if (talking || mood == Mood.Laugh)
            {
                double open = talking ? (0.45 + 0.55 * Math.Abs(Math.Sin(time * 13))) : 1.0;
                float mh = (float)(15 * s * open) + 4 * s;
                using (GraphicsPath path = new GraphicsPath())
                {
                    path.AddArc(m.X - mw / 2, m.Y - mh * 0.55f, mw, mh * 1.5f, 0, 180);
                    path.CloseFigure();
                    using (SolidBrush b = new SolidBrush(dark)) g.FillPath(b, path);
                }
                using (SolidBrush tongue = new SolidBrush(Color.FromArgb(238, 130, 140)))
                    g.FillEllipse(tongue, m.X - mw * 0.26f, m.Y + mh * 0.42f, mw * 0.52f, mh * 0.5f);
                return;
            }
            // gentle smile
            using (Pen pen = new Pen(dark, 3f * s))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                float smileW = mw * (mood == Mood.Happy || mood == Mood.Love ? 1.05f : 0.82f);
                g.DrawArc(pen, m.X - smileW / 2, m.Y - 11 * s, smileW, 20 * s, 15, 150);
            }
        }

        void DrawParticles(Graphics g, float s)
        {
            foreach (Particle p in particles)
            {
                double age = time - p.Born;
                int alpha = (int)(255 * Math.Max(0, 1 - age / p.Life));
                using (Font f = new Font("Segoe UI Symbol", p.Size * s, FontStyle.Bold))
                using (SolidBrush b = new SolidBrush(Color.FromArgb(alpha, p.Color)))
                    g.DrawString(p.Text, f, b, p.X, p.Y);
            }
        }

        string WrapText(Graphics g, string text, Font font, float maxWidth)
        {
            List<string> lines = new List<string>();
            string cur = "";
            foreach (char ch in text)
            {
                if (g.MeasureString(cur + ch, font).Width > maxWidth && cur.Length > 0)
                {
                    lines.Add(cur); cur = ch.ToString();
                }
                else cur += ch;
            }
            if (cur.Length > 0) lines.Add(cur);
            return string.Join("\n", lines.ToArray());
        }

        void DrawBubble(Graphics g, int cw, float centerX, float frogTopY, float s)
        {
            string text = null;
            if (pomodoroEnd > DateTime.Now && time >= bubbleUntil)
            {
                TimeSpan remain = pomodoroEnd - DateTime.Now;
                text = "专注中 " + ((int)remain.TotalMinutes).ToString("00") + ":" + remain.Seconds.ToString("00");
            }
            else if (time < bubbleUntil && bubbleText.Length > 0)
            {
                int chars = sleeping ? bubbleText.Length
                    : Math.Min(bubbleText.Length, (int)((time - bubbleStart) * 16) + 1);
                text = bubbleText.Substring(0, chars);
            }
            if (string.IsNullOrEmpty(text)) return;

            using (Font font = new Font("Microsoft YaHei UI", 13.5f * s, FontStyle.Bold))
            {
                string wrapped = WrapText(g, text, font, 265 * s);
                SizeF ts = g.MeasureString(wrapped, font);
                float bw = ts.Width + 32 * s;
                float bh = ts.Height + 22 * s;
                float bx = Math.Max(4, Math.Min(cw - bw - 4, centerX - bw / 2));
                float by = Math.Max(4, frogTopY - bh - 30 * s);
                using (GraphicsPath path = RoundedRect(bx, by, bw, bh, 16 * s))
                using (SolidBrush fill = new SolidBrush(Color.FromArgb(244, 255, 255, 255)))
                using (Pen border = new Pen(Color.FromArgb(95, 120, 80, 40), 1.6f * s))
                {
                    g.FillPath(fill, path);
                    g.DrawPath(border, path);
                    PointF[] tail = new PointF[] {
                        new PointF(centerX - 9 * s, by + bh - 2),
                        new PointF(centerX + 9 * s, by + bh - 2),
                        new PointF(centerX, by + bh + 13 * s)
                    };
                    g.FillPolygon(fill, tail);
                }
                using (SolidBrush tb = new SolidBrush(Color.FromArgb(70, 55, 30)))
                {
                    StringFormat fmt = new StringFormat();
                    fmt.Alignment = StringAlignment.Center;
                    g.DrawString(wrapped, font, tb, new RectangleF(bx + 8 * s, by + 10 * s, bw - 16 * s, bh - 14 * s), fmt);
                }
            }
        }

        GraphicsPath RoundedRect(float x, float y, float w, float h, float r)
        {
            GraphicsPath p = new GraphicsPath();
            p.AddArc(x, y, r * 2, r * 2, 180, 90);
            p.AddArc(x + w - r * 2, y, r * 2, r * 2, 270, 90);
            p.AddArc(x + w - r * 2, y + h - r * 2, r * 2, r * 2, 0, 90);
            p.AddArc(x, y + h - r * 2, r * 2, r * 2, 90, 90);
            p.CloseFigure();
            return p;
        }

        void PushToWindow(Bitmap bmp)
        {
            IntPtr screenDc = GetDC(IntPtr.Zero);
            IntPtr memDc = CreateCompatibleDC(screenDc);
            IntPtr hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
            IntPtr old = SelectObject(memDc, hBitmap);
            try
            {
                Point32 dst = new Point32(Left, Top);
                Size32 size = new Size32(bmp.Width, bmp.Height);
                Point32 src = new Point32(0, 0);
                BlendFunction blend = new BlendFunction();
                blend.BlendOp = 0; blend.BlendFlags = 0;
                blend.SourceConstantAlpha = 255;
                blend.AlphaFormat = 1;
                UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, ULW_ALPHA);
            }
            finally
            {
                SelectObject(memDc, old);
                DeleteObject(hBitmap);
                DeleteDC(memDc);
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new PetForm());
        }
    }
}
