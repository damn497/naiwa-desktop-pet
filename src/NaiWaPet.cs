// 奶蛙桌宠 3.0 — 严格参照 DSH 大肥鱼 (QCYTSN/dsh-dafeiyu v0.1.23) 的
// 设定 / 行为逻辑 / 交互规则 / 状态流程开发，仅将角色形象替换为奶蛙，
// 动作与表情按奶蛙人设适配。状态源由 DSH 会话事件替换为 Muse 状态同步。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace NaiWaPet
{
    enum AgentState { Idle, Thinking, Working, Waiting, Success, Error, Disconnected }
    enum Clip { Idle, Thinking, Working, WorkingSearch, WorkingCommand, Waiting, Success, Error,
                Dragging, DragRelease, HeadPat, Poke, Tail, Eat, Stretch, Yawn }
    enum Mood { Normal, Happy, Laugh, Surprised, Sleepy, Dizzy, Love }

    class Particle
    {
        public float X, Y, VX, VY, Born, Life, Size;
        public string Text; public Color Color;
    }

    class TaskRow { public AgentState State; public string Text; }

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
        const double CLIP_LONG = 10.122;      // 241 帧 @42ms
        const double CLIP_ERROR = 4.956;      // 118 帧
        const double CLIP_RELEASE = 2.058;    // 49 帧
        const double INTERACTION_COOLDOWN = 1.2;

        Bitmap frog;
        NotifyIcon tray;
        EventWaitHandle showEvent;
        System.Windows.Forms.Timer timer;
        Random rnd = new Random();
        double time = 0;

        // ---- settings (defaults mirror dafeiyu) ----
        double scale = 1.0;            // 0.55–1.4
        double bubbleScale = 1.0;      // 0.8–1.2
        bool reducedMotion = false;
        string activityLevel = "normal"; // quiet / normal / lively
        bool soundEnabled = true;
        List<string> soundStates = new List<string>(new string[] { "SUCCESS", "ERROR" });
        string bubbleMode = "always";  // always / hidden / custom
        List<string> bubbleStates = new List<string>(new string[] { "SUCCESS", "ERROR", "WAITING" });
        string statusUrl = "https://raw.githubusercontent.com/damn497/naiwa-desktop-pet/main/status.json";
        string githubToken = "";
        double posX = -1, posY = -1;
        string configDir, configPath;

        // ---- state machine: base + pulse + overlay ----
        AgentState baseState = AgentState.Idle;
        string activity = "";          // searching/editing/testing/commanding/using-tool
        AgentState pulseState = AgentState.Idle;
        double pulseUntil = -1;
        Clip overlayClip = Clip.Idle;
        bool hasOverlay = false;
        bool overlayIsMicro = false;
        double overlayStart = 0, overlayDuration = 0;
        Clip currentClip = Clip.Idle;
        double clipStart = 0;
        double lastInteractionAt = -10;
        Clip lastMicro = Clip.Idle;
        double nextMicroAt = 0;
        int copySeq = 0;

        // ---- status card ----
        string cardTitle = "", cardDetail = "";
        AgentState cardState = AgentState.Idle;
        double cardUntil = 0;
        string statusDetail = "Muse · 等待下一次任务";
        List<TaskRow> tasks = new List<TaskRow>();

        // ---- drag ----
        bool mouseDown = false, dragging = false;
        Point downPos; double downPetX, downPetY;
        double dragOffsetX, dragOffsetY;

        double nextBlink = 2, blinkStart = -1;
        List<Particle> particles = new List<Particle>();

        // ---- status sync ----
        double nextPollAt = 0;
        long lastSeq = -1;
        int pollFailures = 0;
        bool everPolled = false;
        string lastApprovalId = "";

        Dictionary<string, string[]> copy = new Dictionary<string, string[]>();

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
            Text = "奶蛙";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            Cursor = Cursors.Hand;

            InitCopy();
            configDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NaiWaPet");
            configPath = Path.Combine(configDir, "config.json");
            LoadConfig();

            Assembly asm = Assembly.GetExecutingAssembly();
            using (Stream s = asm.GetManifestResourceStream("NaiWaPet.frog.png"))
                frog = new Bitmap(s);

            Size = new Size(WindowW(), WindowH());
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            if (posX < 0 || posY < 0)
            {
                posX = wa.Right - Width - 24;
                posY = wa.Bottom - Height - 24;
            }
            ClampPos();
            Location = new Point((int)posX, (int)posY);

            BuildMenu();
            SetupTray();
            MouseDown += OnMouseDown;
            MouseMove += OnMouseMove;
            MouseUp += OnMouseUp;
            MouseDoubleClick += delegate { Interact(Clip.HeadPat, "好啦好啦，知道你喜欢我~"); };

            FormClosed += delegate { if (tray != null) { tray.Visible = false; tray.Dispose(); } };
            timer = new System.Windows.Forms.Timer();
            timer.Interval = 33;
            timer.Tick += delegate { Tick(); };
            timer.Start();

            // initial card (dafeiyu: 4200ms)
            ShowCard(PickCopy("idle"), "Muse · 等待下一次任务", AgentState.Idle, 4.2);
#if DIAG
            Rectangle wa2 = Screen.PrimaryScreen.WorkingArea;
            posX = wa2.Left + (wa2.Width - Width) / 2;
            posY = wa2.Top + (wa2.Height - Height) / 2;
            Location = new Point((int)posX, (int)posY);
            CrashLog("DIAG start pos=" + posX + "," + posY + " size=" + Width + "x" + Height + " scale=" + scale);
#endif
            ScheduleMicro();
            nextPollAt = 1.0;
            Render();
        }

        void InitCopy()
        {
            copy["idle"] = new string[] { "我在这儿等新任务哦", "现在暂时没任务呢", "奶蛙正在待命中~" };
            copy["preparing"] = new string[] { "新任务正在梳理中哦~", "让我先看看项目呢", "正在理清接下来要做什么呀" };
            copy["thinking"] = new string[] { "正在认真想下一步呢", "正在梳理思路哦~", "让我整理一下刚才的结果呢" };
            copy["searching"] = new string[] { "正在帮你找相关内容呢", "正在项目里仔细找找哦~", "正在查看相关文件呢" };
            copy["editing"] = new string[] { "这部分正在修改中哦", "正在把改动写进去呢", "正在认真调整实现呢" };
            copy["testing"] = new string[] { "正在认真检查结果呢", "正在跑测试确认一下哦", "正在验证改动有没有问题呢" };
            copy["commanding"] = new string[] { "正在执行项目命令呢", "正在让项目跑起来哦", "正在看看命令执行得怎么样呢" };
            copy["working"] = new string[] { "正在继续处理任务呢", "这一步正在进行中哦", "奶蛙还在认真干活呢" };
            copy["result"] = new string[] { "正在整理刚才的结果呢", "这一步处理好了，继续看看哦", "正在确认下一步怎么做呢" };
            copy["waiting"] = new string[] { "需要你确认一下后续呢", "这里要等你看一下哦", "轮到你来决定下一步啦" };
            copy["approval"] = new string[] { "需要你审批一下哦", "这里在等你的批准呢", "有个权限操作要你确认一下啦" };
            copy["success"] = new string[] { "这次的任务搞定啦~", "这一轮顺利完成啦", "任务完成咯~" };
            copy["toolError"] = new string[] { "这一步好像没跑通呢", "刚才的操作遇到一点问题哦", "这里卡了一下，我再等等你呢" };
            copy["error"] = new string[] { "任务好像遇到一点问题呢", "这里需要回来看看啦", "这次没有顺利跑完呢" };
            copy["stopped"] = new string[] { "任务已经停下来啦", "这次任务先停在这里哦" };
            copy["limit"] = new string[] { "内容有点多，到上限啦", "这次输出已经到上限咯" };
        }

        string PickCopy(string group)
        {
            string[] arr;
            if (!copy.TryGetValue(group, out arr) || arr.Length == 0) return "";
            return arr[Math.Abs(copySeq) % arr.Length];
        }

        // ---------- sizing (dafeiyu formulas) ----------
        int PetW() { return (int)Math.Round(412 * scale); }
        int PetH() { return (int)Math.Round(344 * scale); }
        int CardW() { return (int)Math.Round(420 * bubbleScale); }
        int CardH()
        {
            double s = bubbleScale;
            if (tasks.Count >= 2)
                return (int)Math.Round((58 + Math.Min(tasks.Count, 3) * 26 + (tasks.Count > 3 ? 26 : 0)) * s);
            return (int)Math.Round(84 * s);
        }
        bool CardReserved() { return bubbleMode != "hidden"; }
        int WindowW() { return Math.Max(PetW() + 50, CardW() + 28); }
        int WindowH() { return CardReserved() ? PetH() + CardH() + 34 : PetH() + 26; }

        void ApplySize()
        {
            double bottom = posY + Height, centerX = posX + Width / 2.0;
            Size = new Size(WindowW(), WindowH());
            posX = centerX - Width / 2.0;
            posY = bottom - Height;
            ClampPos();
            Location = new Point((int)Math.Round(posX), (int)Math.Round(posY));
        }

        void ClampPos()
        {
            Rectangle wa = Screen.FromPoint(new Point((int)posX + Width / 2, (int)posY + Height / 2)).WorkingArea;
            if (Width <= wa.Width) posX = Math.Max(wa.Left, Math.Min(wa.Right - Width, posX));
            else posX = Math.Max(wa.Left - Width + 80, Math.Min(wa.Right - 80, posX));
            if (Height <= wa.Height) posY = Math.Max(wa.Top, Math.Min(wa.Bottom - Height, posY));
            else posY = Math.Max(wa.Top - Height + 80, Math.Min(wa.Bottom - 80, posY));
        }

        // ---------- config / layout persistence ----------
        void LoadConfig()
        {
            try
            {
                if (!File.Exists(configPath)) { SaveConfig(); return; }
                string t = File.ReadAllText(configPath, Encoding.UTF8);
                scale = Clamp(GetNum(t, "scale", 1.0), 0.55, 1.4);
                bubbleScale = Clamp(GetNum(t, "bubbleScale", 1.0), 0.8, 1.2);
                reducedMotion = GetBool(t, "reducedMotion", false);
                activityLevel = GetStr(t, "activityLevel", "normal");
                soundEnabled = GetBool(t, "soundEnabled", true);
                bubbleMode = GetStr(t, "bubbleMode", "always");
                statusUrl = GetStr(t, "statusUrl", statusUrl);
                githubToken = GetStr(t, "githubToken", "");
                posX = GetNum(t, "posX", -1);
                posY = GetNum(t, "posY", -1);
                string ss = GetStr(t, "soundStates", "SUCCESS,ERROR");
                soundStates = new List<string>(ss.Split(new char[]{','}));
                string bs = GetStr(t, "bubbleStates", "SUCCESS,ERROR,WAITING");
                bubbleStates = new List<string>(bs.Split(new char[]{','}));
            }
            catch { }
        }

        void SaveConfig()
        {
            try
            {
                Directory.CreateDirectory(configDir);
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("{");
                sb.AppendLine("  \"scale\": " + scale.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + ",");
                sb.AppendLine("  \"bubbleScale\": " + bubbleScale.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + ",");
                sb.AppendLine("  \"reducedMotion\": " + (reducedMotion ? "true" : "false") + ",");
                sb.AppendLine("  \"activityLevel\": \"" + activityLevel + "\",");
                sb.AppendLine("  \"soundEnabled\": " + (soundEnabled ? "true" : "false") + ",");
                sb.AppendLine("  \"soundStates\": \"" + string.Join(",", soundStates.ToArray()) + "\",");
                sb.AppendLine("  \"bubbleMode\": \"" + bubbleMode + "\",");
                sb.AppendLine("  \"bubbleStates\": \"" + string.Join(",", bubbleStates.ToArray()) + "\",");
                sb.AppendLine("  \"statusUrl\": \"" + statusUrl + "\",");
                sb.AppendLine("  \"githubToken\": \"" + githubToken + "\",");
                sb.AppendLine("  \"posX\": " + ((int)posX) + ",");
                sb.AppendLine("  \"posY\": " + ((int)posY));
                sb.AppendLine("}");
                string tmp = configPath + ".tmp";
                File.WriteAllText(tmp, sb.ToString(), Encoding.UTF8);
                if (File.Exists(configPath)) File.Delete(configPath);
                File.Move(tmp, configPath);
            }
            catch { }
        }

        static double Clamp(double v, double lo, double hi) { return Math.Max(lo, Math.Min(hi, v)); }
        static double GetNum(string t, string key, double def)
        {
            Match m = Regex.Match(t, "\"" + key + "\"\\s*:\\s*(-?[0-9.]+)");
            double v;
            return m.Success && double.TryParse(m.Groups[1].Value,
                System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out v) ? v : def;
        }
        static bool GetBool(string t, string key, bool def)
        {
            Match m = Regex.Match(t, "\"" + key + "\"\\s*:\\s*(true|false)");
            return m.Success ? m.Groups[1].Value == "true" : def;
        }
        static string GetStr(string t, string key, string def)
        {
            Match m = Regex.Match(t, "\"" + key + "\"\\s*:\\s*\"([^\"]*)\"");
            return m.Success ? m.Groups[1].Value : def;
        }

        // ---------- menu (dafeiyu order) ----------
        void BuildMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();

            ToolStripMenuItem sizeMenu = new ToolStripMenuItem("大小");
            double[] sizePresets = new double[] { 0.6, 0.8, 1.0, 1.25 };
            string[] sizeNames = new string[] { "迷你", "小", "标准", "大" };
            for (int i = 0; i < sizePresets.Length; i++)
            {
                double preset = sizePresets[i];
                ToolStripMenuItem it = new ToolStripMenuItem(sizeNames[i]);
                it.Tag = preset;
                it.Click += delegate { scale = preset; ApplySize(); SaveConfig(); Render(); };
                sizeMenu.DropDownItems.Add(it);
            }
            menu.Items.Add(sizeMenu);

            ToolStripMenuItem bubbleMenu = new ToolStripMenuItem("气泡大小");
            double[] bubblePresets = new double[] { 0.8, 1.0, 1.2 };
            string[] bubbleNames = new string[] { "小", "标准", "大" };
            for (int i = 0; i < bubblePresets.Length; i++)
            {
                double preset = bubblePresets[i];
                ToolStripMenuItem it = new ToolStripMenuItem(bubbleNames[i]);
                it.Tag = preset;
                it.Click += delegate { bubbleScale = preset; ApplySize(); SaveConfig(); Render(); };
                bubbleMenu.DropDownItems.Add(it);
            }
            menu.Items.Add(bubbleMenu);

            ToolStripMenuItem miReduced = new ToolStripMenuItem("减少动态");
            miReduced.Click += delegate { reducedMotion = !reducedMotion; SaveConfig(); Render(); };
            menu.Items.Add(miReduced);

            menu.Items.Add(new ToolStripMenuItem("打开 Muse", null, delegate { OpenClaude(); }));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("本次隐藏", null, delegate { SaveConfig(); Hide(); if (tray != null) tray.ShowBalloonTip(2500, "奶蛙", "我躲起来啦，点托盘图标叫我回来", ToolTipIcon.None); }));
            menu.Items.Add(new ToolStripMenuItem("本次关闭", null, delegate { SaveConfig(); Close(); }));

            menu.Opening += delegate
            {
                foreach (ToolStripItem it in sizeMenu.DropDownItems)
                    ((ToolStripMenuItem)it).Checked = Math.Abs(scale - (double)it.Tag) < 0.05;
                foreach (ToolStripItem it in bubbleMenu.DropDownItems)
                    ((ToolStripMenuItem)it).Checked = Math.Abs(bubbleScale - (double)it.Tag) < 0.05;
                miReduced.Checked = reducedMotion;
            };
            ContextMenuStrip = menu;
        }

        void SetupTray()
        {
            try
            {
                tray = new NotifyIcon();
                Assembly asm = Assembly.GetExecutingAssembly();
                using (Stream s = asm.GetManifestResourceStream("NaiWaPet.frog.ico"))
                {
                    if (s != null) tray.Icon = new Icon(s);
                }
                tray.Text = "奶蛙";
                tray.Visible = true;
                ContextMenuStrip trayMenu = new ContextMenuStrip();
                trayMenu.Items.Add(new ToolStripMenuItem("显示奶蛙", null, delegate { ShowPet(); }));
                trayMenu.Items.Add(new ToolStripMenuItem("打开 Muse", null, delegate { OpenClaude(); }));
                trayMenu.Items.Add(new ToolStripSeparator());
                trayMenu.Items.Add(new ToolStripMenuItem("本次关闭", null, delegate { SaveConfig(); Close(); }));
                tray.ContextMenuStrip = trayMenu;
                tray.DoubleClick += delegate { ShowPet(); };
                bool created;
                showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "NaiWaPetShowEvent", out created);
            }
            catch { }
        }

        void ShowPet()
        {
            Show();
            ClampPos();
            Location = new Point((int)Math.Round(posX), (int)Math.Round(posY));
            TopMost = true;
            Render();
        }

        void OpenClaude()
        {
            try { Process.Start("https://muse.ai"); }
            catch
            {
                ShowCard("无法打开 Muse", "请确认网络正常，或手动打开 muse.ai", AgentState.Error, 4.0);
            }
        }

        // ---------- state machine ----------
        Clip BaseClip()
        {
            AgentState st = time < pulseUntil ? pulseState : baseState;
            switch (st)
            {
                case AgentState.Thinking: return Clip.Thinking;
                case AgentState.Waiting: return Clip.Waiting;
                case AgentState.Success: return Clip.Success;
                case AgentState.Error: return Clip.Error;
                case AgentState.Working:
                    if (activity == "searching") return Clip.WorkingSearch;
                    if (activity == "commanding" || activity == "testing") return Clip.WorkingCommand;
                    return Clip.Working;
                default: return Clip.Idle;
            }
        }

        void SetBaseState(AgentState st, string act, string title, string detail, string copyGroup)
        {
            bool changed = st != baseState || act != activity;
            baseState = st;
            activity = act ?? "";
            if (detail != null && detail.Length > 0) statusDetail = detail;
            if (st != AgentState.Idle)
            {
                // non-idle cancels pulse and non-drag overlay
                pulseUntil = -1;
                if (hasOverlay && overlayClip != Clip.Dragging) hasOverlay = false;
            }
            if (changed || title != null)
            {
                string t = title != null && title.Length > 0 ? title : PickCopy(copyGroup ?? GroupFor(st, act));
                double ttl = (st == AgentState.Thinking || st == AgentState.Working ||
                              st == AgentState.Waiting || st == AgentState.Error)
                              ? double.MaxValue : 4.2;
                ShowCard(t, statusDetail, st, ttl);
            }
            ScheduleMicro();
        }

        string GroupFor(AgentState st, string act)
        {
            switch (st)
            {
                case AgentState.Thinking: return "thinking";
                case AgentState.Waiting: return "waiting";
                case AgentState.Error: return "error";
                case AgentState.Working:
                    if (act == "searching") return "searching";
                    if (act == "editing") return "editing";
                    if (act == "testing") return "testing";
                    if (act == "commanding") return "commanding";
                    return "working";
                default: return "idle";
            }
        }

        void Pulse(AgentState st, string title, string detail, string copyGroup)
        {
            double ttl = st == AgentState.Success ? 2.2 : 1.8;
            double clipDur = st == AgentState.Success ? CLIP_LONG : CLIP_ERROR;
            double dur = reducedMotion ? ttl : Math.Max(ttl, clipDur);
            double until = time + dur;
            if (pulseState == st && pulseUntil > until) until = pulseUntil; // merge/extend
            pulseState = st;
            pulseUntil = until;
            if (detail != null && detail.Length > 0) statusDetail = detail;
            string t = title != null && title.Length > 0 ? title : PickCopy(copyGroup);
            ShowCard(t, statusDetail, st, dur);
            PlaySound(st == AgentState.Success ? "SUCCESS" : "ERROR");
        }

        void ShowCard(string title, string detail, AgentState st, double ttlSeconds)
        {
            cardTitle = title ?? "";
            cardDetail = detail ?? "";
            cardState = st;
            cardUntil = ttlSeconds >= double.MaxValue / 2 ? double.MaxValue : time + ttlSeconds;
        }

        bool CardVisible()
        {
            if (bubbleMode == "hidden") return false;
            if (time >= cardUntil || cardTitle.Length == 0) return false;
            if (bubbleMode == "custom" && !bubbleStates.Contains(StateName(cardState))) return false;
            return true;
        }

        static string StateName(AgentState st)
        {
            switch (st)
            {
                case AgentState.Thinking: return "THINKING";
                case AgentState.Working: return "WORKING";
                case AgentState.Waiting: return "WAITING";
                case AgentState.Success: return "SUCCESS";
                case AgentState.Error: return "ERROR";
                case AgentState.Disconnected: return "DISCONNECTED";
                default: return "IDLE";
            }
        }

        void PlaySound(string stateName)
        {
            if (!soundEnabled || !soundStates.Contains(stateName)) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    if (stateName == "SUCCESS") { Console.Beep(784, 110); Console.Beep(1047, 160); }
                    else if (stateName == "ERROR") { Console.Beep(392, 140); Console.Beep(311, 200); }
                    else if (stateName == "APPROVAL") { Console.Beep(988, 120); }
                }
                catch { }
            });
        }

        // ---------- interaction ----------
        void OnMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            mouseDown = true; dragging = false;
            downPos = Cursor.Position;
            downPetX = posX; downPetY = posY;
            dragOffsetX = Cursor.Position.X - posX;
            dragOffsetY = Cursor.Position.Y - posY;
        }

        void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (!mouseDown) return;
            Point p = Cursor.Position;
            int manhattan = Math.Abs(p.X - downPos.X) + Math.Abs(p.Y - downPos.Y);
            posX = p.X - dragOffsetX;
            posY = p.Y - dragOffsetY;
            if (!dragging && manhattan > 5)
            {
                dragging = true;
                hasOverlay = true; overlayIsMicro = false;
                overlayClip = Clip.Dragging; overlayStart = time; overlayDuration = double.MaxValue;
            }
            Render();
        }

        void OnMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || !mouseDown) return;
            mouseDown = false;
            if (dragging)
            {
                dragging = false;
                ClampPos();
                SaveConfig();
                if (reducedMotion)
                {
                    hasOverlay = false;
                }
                else
                {
                    hasOverlay = true; overlayIsMicro = false;
                    overlayClip = Clip.DragRelease; overlayStart = time; overlayDuration = CLIP_RELEASE;
                }
                ScheduleMicro();
                Render();
                return;
            }
            // click zones relative to pet rect (pet is centered, bottom area)
            float petTop = Height - PetH() - 13;
            float petLeft = (Width - PetW()) / 2f;
            double relX = e.Location.X - petLeft;
            double relY = e.Location.Y - petTop;
            if (relY < PetH() * 0.45) Interact(Clip.HeadPat, "摸摸也不能让我少干活哦~");
            else if (relX > PetW() * 0.72) Interact(Clip.Tail, "这里不是尾巴啦！");
            else Interact(Clip.Poke, "戳我干嘛，任务还在跑呢");
        }

        void Interact(Clip clip, string text)
        {
            // guard: pulse / interaction overlay / cooldown -> fully rejected
            if (time < pulseUntil) return;
            if (hasOverlay && !overlayIsMicro) return;
            if (time - lastInteractionAt < INTERACTION_COOLDOWN) return;
            lastInteractionAt = time;
            if (!reducedMotion)
            {
                hasOverlay = true; overlayIsMicro = false;
                overlayClip = clip; overlayStart = time; overlayDuration = CLIP_LONG;
            }
            ShowCard(text, statusDetail, DisplayState(), 1.8);
            if (clip == Clip.HeadPat) SpawnParticles("♥", 5, Color.FromArgb(240, 90, 130));
            if (clip == Clip.Tail) SpawnParticles("○", 6, Color.FromArgb(120, 180, 230));
            ScheduleMicro();
            Render();
        }

        AgentState DisplayState()
        {
            return time < pulseUntil ? pulseState : baseState;
        }

        // ---------- idle micro actions ----------
        void ScheduleMicro()
        {
            double lo, hi;
            if (activityLevel == "quiet") { lo = 45; hi = 90; }
            else if (activityLevel == "lively") { lo = 12; hi = 22; }
            else { lo = 25; hi = 45; }
            nextMicroAt = time + lo + rnd.NextDouble() * (hi - lo);
        }

        void MaybeMicro()
        {
            if (time < nextMicroAt) return;
            ScheduleMicro();
            if (reducedMotion || baseState != AgentState.Idle || hasOverlay || time < pulseUntil) return;
            Clip[] micros = new Clip[] { Clip.Stretch, Clip.Yawn, Clip.Eat };
            Clip pick;
            do { pick = micros[rnd.Next(micros.Length)]; } while (pick == lastMicro);
            lastMicro = pick;
            hasOverlay = true; overlayIsMicro = true;
            overlayClip = pick; overlayStart = time; overlayDuration = CLIP_LONG;
        }

        // ---------- status sync (Muse binding) ----------
        void MaybePoll()
        {
            if (time < nextPollAt) return;
            nextPollAt = time + 15;
            ThreadPool.QueueUserWorkItem(delegate { PollStatus(); });
        }

        void PollStatus()
        {
            string json = null;
            try
            {
                string local = Path.Combine(configDir, "status.json");
                if (File.Exists(local)) json = File.ReadAllText(local, Encoding.UTF8);
            }
            catch { }
            if (json == null)
            {
                try
                {
                    using (WebClient wc = new WebClient())
                    {
                        wc.Encoding = Encoding.UTF8;
                        wc.Headers[HttpRequestHeader.UserAgent] = "NaiWaPet";
                        string url = statusUrl;
                        if (githubToken.Length > 0)
                        {
                            url = "https://api.github.com/repos/damn497/naiwa-desktop-pet/contents/status.json?ref=main";
                            wc.Headers[HttpRequestHeader.Authorization] = "Bearer " + githubToken;
                            wc.Headers[HttpRequestHeader.Accept] = "application/vnd.github.raw+json";
                        }
                        else
                        {
                            url += (url.Contains("?") ? "&" : "?") + "t=" + DateTime.UtcNow.Ticks;
                        }
                        json = wc.DownloadString(url);
                    }
                }
                catch { json = null; }
            }

            if (json == null)
            {
                pollFailures++;
                if (everPolled && pollFailures >= 3 && baseState != AgentState.Disconnected)
                {
                    BeginInvoke(new Action(delegate
                    {
                        SetBaseState(AgentState.Disconnected, "", "和 Muse 断开啦", "Muse · 状态同步中断", "idle");
                    }));
                }
                return;
            }
            pollFailures = 0;
            everPolled = true;
            string captured = json;
            try { BeginInvoke(new Action(delegate { ApplyStatus(captured); })); }
            catch { }
        }

        void ApplyStatus(string json)
        {
            long seq = (long)GetNum(json, "seq", -1);
            if (seq == lastSeq) return;
            lastSeq = seq;
            copySeq = (int)(seq < 0 ? 0 : seq);
            string state = GetStr(json, "state", "idle").ToLowerInvariant();
            string act = GetStr(json, "activity", "");
            string title = GetStr(json, "title", "");
            string detail = GetStr(json, "detail", "");
            string group = GetStr(json, "copy", "");
            string approvalId = GetStr(json, "approvalId", "");

            tasks = ParseTasks(json);

            if (state == "success")
            {
                Pulse(AgentState.Success, title, detail, group.Length > 0 ? group : "success");
                SetBaseStateQuiet(AgentState.Idle);
            }
            else if (state == "error-pulse")
            {
                Pulse(AgentState.Error, title, detail, group.Length > 0 ? group : "toolError");
            }
            else if (state == "error")
            {
                SetBaseState(AgentState.Error, "", title, detail, group.Length > 0 ? group : "error");
            }
            else if (state == "thinking")
                SetBaseState(AgentState.Thinking, "", title, detail, group.Length > 0 ? group : "thinking");
            else if (state == "working")
                SetBaseState(AgentState.Working, act, title, detail, group.Length > 0 ? group : GroupFor(AgentState.Working, act));
            else if (state == "waiting")
            {
                SetBaseState(AgentState.Waiting, "", title, detail, group.Length > 0 ? group : "waiting");
                if (approvalId.Length > 0 && approvalId != lastApprovalId)
                {
                    lastApprovalId = approvalId;
                    PlaySound("APPROVAL");
                }
            }
            else if (state == "stopped")
            {
                SetBaseState(AgentState.Idle, "", title.Length > 0 ? title : PickCopy("stopped"), detail, "stopped");
            }
            else
            {
                SetBaseState(AgentState.Idle, "", title, detail, group.Length > 0 ? group : "idle");
            }
            ApplySize();
            Render();
        }

        void SetBaseStateQuiet(AgentState st)
        {
            baseState = st; activity = "";
            ScheduleMicro();
        }

        List<TaskRow> ParseTasks(string json)
        {
            List<TaskRow> list = new List<TaskRow>();
            Match arr = Regex.Match(json, "\"tasks\"\\s*:\\s*\\[(.*?)\\]", RegexOptions.Singleline);
            if (!arr.Success) return list;
            foreach (Match m in Regex.Matches(arr.Groups[1].Value, "\\{[^}]*\\}"))
            {
                string st = GetStr(m.Value, "state", "idle").ToLowerInvariant();
                TaskRow row = new TaskRow();
                row.Text = GetStr(m.Value, "text", "");
                row.State = st == "thinking" ? AgentState.Thinking
                    : st == "working" ? AgentState.Working
                    : st == "waiting" ? AgentState.Waiting
                    : st == "error" ? AgentState.Error
                    : st == "success" ? AgentState.Success : AgentState.Idle;
                if (row.Text.Length > 0) list.Add(row);
            }
            return list;
        }

        // ---------- tick ----------
        void Tick()
        {
            time += 0.033;

            if (time >= nextBlink) { blinkStart = time; nextBlink = time + 1.8 + rnd.NextDouble() * 3.2; }

            if (hasOverlay && overlayClip != Clip.Dragging && time - overlayStart >= overlayDuration)
            {
                hasOverlay = false;
                ScheduleMicro();
            }

            // pulse end -> resume base card
            if (pulseUntil > 0 && time >= pulseUntil)
            {
                pulseUntil = -1;
                AgentState st = baseState;
                double ttl = (st == AgentState.Thinking || st == AgentState.Working ||
                              st == AgentState.Waiting || st == AgentState.Error)
                              ? double.MaxValue : 4.2;
                if (time >= cardUntil || cardState == AgentState.Success || cardState == AgentState.Error)
                    ShowCard(PickCopy(GroupFor(st, activity)), statusDetail, st, ttl);
                ScheduleMicro();
            }

            if (showEvent != null && showEvent.WaitOne(0)) ShowPet();
            MaybeMicro();
            MaybePoll();

            particles.RemoveAll(delegate(Particle p) { return time - p.Born > p.Life; });
            foreach (Particle p in particles)
            {
                p.X += p.VX * 0.033f; p.Y += p.VY * 0.033f;
            }

            Location = new Point((int)Math.Round(posX), (int)Math.Round(posY));
            Render();
        }

        Clip ActiveClip(out double clipTime)
        {
            if (hasOverlay)
            {
                clipTime = time - overlayStart;
                return overlayClip;
            }
            Clip c = BaseClip();
            if (c != currentClip) { currentClip = c; clipStart = time; }
            clipTime = time - clipStart;
            return c;
        }

        void SpawnParticles(string text, int count, Color color)
        {
            float cx = Width / 2f, cy = Height - PetH() * 0.72f;
            for (int i = 0; i < count; i++)
            {
                Particle p = new Particle();
                p.X = cx + (float)(rnd.NextDouble() - 0.5) * 120 * (float)scale;
                p.Y = cy + (float)(rnd.NextDouble() - 0.5) * 50 * (float)scale;
                p.VX = (float)(rnd.NextDouble() - 0.5) * 30;
                p.VY = -40 - (float)rnd.NextDouble() * 36;
                p.Born = (float)time; p.Life = 1.6f;
                p.Text = text; p.Color = color;
                p.Size = 13 + (float)rnd.NextDouble() * 9;
                particles.Add(p);
            }
        }

        // ---------- render ----------
        void Render()
        {
            int cw = WindowW(), ch = WindowH();
            if (Width != cw || Height != ch) Size = new Size(cw, ch);

            using (Bitmap bmp = new Bitmap(cw, ch, PixelFormat.Format32bppPArgb))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                g.Clear(Color.Transparent);

                if (CardVisible()) DrawCard(g, cw);

                DrawPet(g, cw, ch);
                DrawParticles(g);
                PushToWindow(bmp);
            }
        }

        void DrawPet(Graphics g, int cw, int ch)
        {
            float s = (float)scale;
            float petW = PetW(), petH = PetH();
            float frogH = petH * 0.96f;
            float frogW = frogH * frog.Width / frog.Height;
            float centerX = cw / 2f;
            float groundY = ch - 13f;

            double clipTime;
            Clip clip = ActiveClip(out clipTime);
            double t = reducedMotion ? 0 : clipTime;
            double bob = 0, tilt = 0, lift = 0, scaleX = 1, scaleY = 1;
            Mood mood = Mood.Normal;
            bool eyesUp = false;
            double lookSide = 0;

            switch (clip)
            {
                case Clip.Idle:
                    bob = Math.Sin(t * 1.9) * 3 * s;
                    scaleY = 1 + Math.Sin(t * 1.9) * 0.012;
                    break;
                case Clip.Thinking:
                    tilt = Math.Sin(t * 1.4) * 4 - 2;
                    bob = Math.Sin(t * 1.9) * 2.4 * s;
                    eyesUp = true;
                    if (!reducedMotion && rnd.NextDouble() < 0.05)
                        SpawnParticles("○", 1, Color.FromArgb(150, 175, 220));
                    break;
                case Clip.Working:
                    bob = -Math.Abs(Math.Sin(t * 7.5)) * 7 * s;
                    tilt = Math.Sin(t * 7.5) * 3.5;
                    break;
                case Clip.WorkingSearch:
                    tilt = Math.Sin(t * 1.8) * 6;
                    bob = Math.Sin(t * 3.6) * 2.6 * s;
                    lookSide = Math.Sin(t * 1.8);
                    break;
                case Clip.WorkingCommand:
                    bob = Math.Sin(t * 5.2) * 4.5 * s;
                    tilt = Math.Sin(t * 5.2) * 2.5;
                    break;
                case Clip.Waiting:
                    tilt = Math.Sin(t * 1.6) * 3.5;
                    bob = Math.Sin(t * 1.6) * 2.6 * s;
                    mood = Mood.Surprised;
                    break;
                case Clip.Success:
                    mood = Mood.Happy;
                    if (t < 3.2)
                    {
                        lift = Math.Abs(Math.Sin(t * 5.4)) * 34 * s * Math.Max(0, 1 - t / 3.6);
                        tilt = Math.Sin(t * 5.4) * 7;
                        if (!reducedMotion && rnd.NextDouble() < 0.12)
                            SpawnParticles("✦", 1, Color.FromArgb(245, 180, 40));
                    }
                    else { bob = Math.Sin(t * 2.2) * 3 * s; }
                    break;
                case Clip.Error:
                    mood = Mood.Dizzy;
                    tilt = 7 + Math.Sin(t * 1.3) * 1.6;
                    bob = 5 * s + Math.Sin(t * 1.3) * 1.6 * s;
                    scaleY = 0.97;
                    break;
                case Clip.Dragging:
                    mood = Mood.Surprised;
                    tilt = Math.Sin(t * 4.6) * 8;
                    scaleY = 1.06; scaleX = 0.95;
                    lift = 8 * s;
                    break;
                case Clip.DragRelease:
                    {
                        double p = Math.Min(1, t / CLIP_RELEASE);
                        double k = Math.Sin(Math.Min(1, p * 2.2) * Math.PI);
                        scaleY = 1 - 0.17 * k * (1 - p);
                        scaleX = 1 + 0.14 * k * (1 - p);
                        tilt = Math.Sin(p * Math.PI * 3) * 4 * (1 - p);
                        mood = p < 0.4 ? Mood.Surprised : Mood.Happy;
                    }
                    break;
                case Clip.HeadPat:
                    mood = Mood.Laugh;
                    if (t < 3) { tilt = Math.Sin(t * 6) * 5; bob = Math.Sin(t * 6) * 3 * s; }
                    else bob = Math.Sin(t * 1.9) * 3 * s;
                    break;
                case Clip.Poke:
                    mood = Mood.Happy;
                    if (t < 3) { tilt = Math.Sin(t * 4.4) * 8; lift = Math.Abs(Math.Sin(t * 4.4)) * 12 * s; }
                    else bob = Math.Sin(t * 1.9) * 3 * s;
                    break;
                case Clip.Tail:
                    mood = t < 1.2 ? Mood.Surprised : Mood.Happy;
                    tilt = Math.Sin(t * 3.4) * 5;
                    if (!reducedMotion && t < 3 && rnd.NextDouble() < 0.14)
                        SpawnParticles("○", 1, Color.FromArgb(120, 180, 230));
                    break;
                case Clip.Stretch:
                    {
                        double k = Math.Sin(Math.Min(1, t / 4.5) * Math.PI);
                        scaleY = 1 + 0.14 * k; scaleX = 1 - 0.06 * k;
                        bob = -k * 6 * s; mood = Mood.Sleepy;
                    }
                    break;
                case Clip.Yawn:
                    mood = Mood.Sleepy;
                    bob = Math.Sin(t * 1.4) * 2.4 * s;
                    if (!reducedMotion && t < 4 && rnd.NextDouble() < 0.03)
                        SpawnParticles("○", 1, Color.FromArgb(170, 180, 200));
                    break;
                case Clip.Eat:
                    mood = Mood.Happy;
                    scaleX = 1 + 0.05 * Math.Abs(Math.Sin(t * 3.2)) * Math.Max(0, 1 - t / 6);
                    bob = Math.Abs(Math.Sin(t * 3.2)) * 3 * s;
                    break;
            }

            // shadow
            float shadowW = frogW * 0.72f;
            using (SolidBrush sb = new SolidBrush(Color.FromArgb(46, 0, 0, 0)))
                g.FillEllipse(sb, centerX - shadowW / 2, groundY - 7 * s, shadowW, 14 * s);

            GraphicsState state = g.Save();
            g.TranslateTransform(centerX, (float)(groundY + bob - lift));
            g.RotateTransform((float)tilt);
            g.ScaleTransform((float)scaleX, (float)scaleY);
            g.DrawImage(frog, -frogW / 2, -frogH, frogW, frogH);
            DrawFace(g, frogW, frogH, s, mood, clip, t, eyesUp, lookSide);
            g.Restore(state);

            // waiting hourglass
            if (clip == Clip.Waiting && !reducedMotion)
            {
                float hx = centerX + frogW * 0.42f, hy = groundY - frogH * 0.72f + (float)Math.Sin(t * 1.6) * 4 * s;
                using (Pen pen = new Pen(Color.FromArgb(216, 138, 0), 2.4f * s))
                {
                    pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                    float w = 11 * s, h = 15 * s;
                    g.DrawLine(pen, hx - w, hy - h, hx + w, hy - h);
                    g.DrawLine(pen, hx - w, hy + h, hx + w, hy + h);
                    g.DrawLine(pen, hx - w, hy - h, hx + w, hy + h);
                    g.DrawLine(pen, hx + w, hy - h, hx - w, hy + h);
                }
            }
            // error sweat
            if (clip == Clip.Error && !reducedMotion)
            {
                float sx = centerX + frogW * 0.30f;
                float sy = groundY - frogH * 0.94f + (float)((t * 26) % 34) * s;
                using (SolidBrush b = new SolidBrush(Color.FromArgb(170, 110, 180, 240)))
                    g.FillEllipse(b, sx, sy, 8 * s, 12 * s);
            }
        }

        PointF FacePoint(float frogW, float frogH, double relX, double relY)
        {
            return new PointF(-frogW / 2 + (float)relX * frogW, -frogH + (float)relY * frogH);
        }

        void DrawFace(Graphics g, float frogW, float frogH, float s, Mood mood, Clip clip, double t, bool eyesUp, double lookSide)
        {
            PointF eyeL = FacePoint(frogW, frogH, 272.0 / 598, 52.0 / 720);
            PointF eyeR = FacePoint(frogW, frogH, 357.0 / 598, 43.0 / 720);
            PointF mouth = FacePoint(frogW, frogH, 322.0 / 598, 90.0 / 720);
            float rxL = frogW * 0.046f, ryL = frogH * 0.031f;
            float rxR = frogW * 0.035f, ryR = frogH * 0.027f;

            double blinkAge = time - blinkStart;
            double blinkK = (!reducedMotion && blinkAge >= 0 && blinkAge < 0.18)
                ? Math.Sin(blinkAge / 0.18 * Math.PI) : 0;

            if (mood == Mood.Happy || mood == Mood.Laugh)
            {
                using (SolidBrush blush = new SolidBrush(Color.FromArgb(105, 248, 130, 140)))
                {
                    PointF c1 = FacePoint(frogW, frogH, 238.0 / 598, 88.0 / 720);
                    PointF c2 = FacePoint(frogW, frogH, 385.0 / 598, 78.0 / 720);
                    g.FillEllipse(blush, c1.X - 13 * s, c1.Y - 6 * s, 26 * s, 12 * s);
                    g.FillEllipse(blush, c2.X - 10 * s, c2.Y - 5 * s, 20 * s, 10 * s);
                }
            }

            DrawEye(g, eyeL, rxL, ryL, blinkK, s, mood, eyesUp, lookSide);
            DrawEye(g, eyeR, rxR, ryR, blinkK, s, mood, eyesUp, lookSide);
            DrawMouth(g, mouth, frogW, s, mood, clip, t);
        }

        void DrawEye(Graphics g, PointF c, float rx, float ry, double blinkK, float s, Mood mood, bool eyesUp, double lookSide)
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
            if (mood == Mood.Sleepy)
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
                    float r = rx * 0.7f;
                    g.DrawLine(pen, c.X - r, c.Y - r, c.X + r, c.Y + r);
                    g.DrawLine(pen, c.X + r, c.Y - r, c.X - r, c.Y + r);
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
                float pupilR = eyeRx * (mood == Mood.Surprised ? 0.42f : 0.58f);
                float px = c.X + (float)lookSide * eyeRx * 0.36f;
                float py = c.Y + (eyesUp ? -eyeRy * 0.38f : 0);
                using (SolidBrush pupil = new SolidBrush(Color.FromArgb(22, 20, 18)))
                    g.FillEllipse(pupil, px - pupilR, py - pupilR * openK, pupilR * 2, pupilR * 2 * openK);
                using (SolidBrush hi = new SolidBrush(Color.FromArgb(235, 255, 255, 255)))
                    g.FillEllipse(hi, px - pupilR * 0.45f, py - pupilR * 0.62f, pupilR * 0.55f, pupilR * 0.55f);
            }
        }

        void DrawMouth(Graphics g, PointF m, float frogW, float s, Mood mood, Clip clip, double t)
        {
            float mw = frogW * 0.125f;
            Color dark = Color.FromArgb(88, 42, 26);
            if (clip == Clip.Yawn || clip == Clip.Stretch)
            {
                float open = (float)Math.Sin(Math.Min(1, t / 4.5) * Math.PI);
                using (SolidBrush b = new SolidBrush(dark))
                    g.FillEllipse(b, m.X - 8 * s, m.Y - 6 * s, 16 * s, (6 + 15 * open) * s);
                return;
            }
            if (clip == Clip.Eat)
            {
                float chew = (float)Math.Abs(Math.Sin(t * 6));
                using (SolidBrush b = new SolidBrush(dark))
                    g.FillEllipse(b, m.X - mw * 0.3f, m.Y - 4 * s, mw * 0.6f, (4 + 9 * chew) * s);
                return;
            }
            if (mood == Mood.Surprised || mood == Mood.Dizzy)
            {
                using (SolidBrush b = new SolidBrush(dark))
                    g.FillEllipse(b, m.X - 7 * s, m.Y - 8 * s, 14 * s, 17 * s);
                return;
            }
            if (mood == Mood.Laugh)
            {
                float mh = 17 * s;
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
            using (Pen pen = new Pen(dark, 3f * s))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                float smileW = mw * (mood == Mood.Happy ? 1.05f : 0.82f);
                g.DrawArc(pen, m.X - smileW / 2, m.Y - 11 * s, smileW, 20 * s, 15, 150);
            }
        }

        void DrawParticles(Graphics g)
        {
            float s = (float)scale;
            foreach (Particle p in particles)
            {
                double age = time - p.Born;
                int alpha = (int)(255 * Math.Max(0, 1 - age / p.Life));
                using (Font f = new Font("Segoe UI Symbol", p.Size * s, FontStyle.Bold))
                using (SolidBrush b = new SolidBrush(Color.FromArgb(alpha, p.Color)))
                    g.DrawString(p.Text, f, b, p.X, p.Y);
            }
        }

        // ---------- status card (dafeiyu style) ----------
        void StateColors(AgentState st, out Color bg, out Color fg)
        {
            switch (st)
            {
                case AgentState.Success: bg = ColorTranslator.FromHtml("#D9F7E4"); fg = ColorTranslator.FromHtml("#12B85A"); break;
                case AgentState.Error: bg = ColorTranslator.FromHtml("#FDE3E3"); fg = ColorTranslator.FromHtml("#E5484D"); break;
                case AgentState.Waiting: bg = ColorTranslator.FromHtml("#FFF0CE"); fg = ColorTranslator.FromHtml("#D88A00"); break;
                case AgentState.Thinking: bg = ColorTranslator.FromHtml("#E2ECFF"); fg = ColorTranslator.FromHtml("#4C78E8"); break;
                case AgentState.Working: bg = ColorTranslator.FromHtml("#DDEBFF"); fg = ColorTranslator.FromHtml("#3478F6"); break;
                case AgentState.Disconnected: bg = ColorTranslator.FromHtml("#ECEEF1"); fg = ColorTranslator.FromHtml("#7B818A"); break;
                default: bg = ColorTranslator.FromHtml("#ECEEF1"); fg = ColorTranslator.FromHtml("#747A84"); break;
            }
        }

        string StateLabel(AgentState st)
        {
            switch (st)
            {
                case AgentState.Success: return "完成啦";
                case AgentState.Error: return "出问题了";
                case AgentState.Waiting: return "等你呢";
                case AgentState.Thinking: return "思考中";
                case AgentState.Working: return "干活中";
                case AgentState.Disconnected: return "已断开";
                default: return "休息中";
            }
        }

        void DrawCard(Graphics g, int cw)
        {
            float s = (float)bubbleScale;
            float cardW = CardW(), cardH = CardH();
            float bx = Math.Max(14, (cw - cardW) / 2f);
            float by = 8;

            // shadows
            using (GraphicsPath sp = RoundedRect(bx, by + 13 * s, cardW, cardH, 30 * s))
            using (SolidBrush sb = new SolidBrush(Color.FromArgb(13, 17, 24, 39)))
                g.FillPath(sb, sp);
            using (GraphicsPath sp = RoundedRect(bx, by + 7 * s, cardW, cardH, 30 * s))
            using (SolidBrush sb = new SolidBrush(Color.FromArgb(18, 17, 24, 39)))
                g.FillPath(sb, sp);
            using (GraphicsPath path = RoundedRect(bx, by, cardW, cardH, 30 * s))
            using (SolidBrush fill = new SolidBrush(Color.FromArgb(248, 252, 252, 253)))
            using (Pen border = new Pen(Color.FromArgb(205, 218, 221, 226), 1f))
            {
                g.FillPath(fill, path);
                g.DrawPath(border, path);
            }

            if (tasks.Count >= 2)
            {
                using (Font titleFont = new Font("Microsoft YaHei UI", 11f * Math.Max(1f, s), FontStyle.Bold))
                using (SolidBrush tb = new SolidBrush(ColorTranslator.FromHtml("#25282D")))
                    g.DrawString(tasks.Count + " 个任务进行中", titleFont, tb, bx + 24 * s, by + 13 * s);
                int rows = Math.Min(tasks.Count, 3);
                for (int i = 0; i < rows; i++)
                {
                    Color bg, fg; StateColors(tasks[i].State, out bg, out fg);
                    float ry = by + (44 + i * 26) * s;
                    using (SolidBrush dot = new SolidBrush(fg))
                        g.FillEllipse(dot, bx + 24 * s, ry + 4 * s, 8 * s, 8 * s);
                    using (Font f = new Font("Microsoft YaHei UI", 9f * s))
                    using (SolidBrush tb = new SolidBrush(ColorTranslator.FromHtml("#747981")))
                        g.DrawString(StateLabel(tasks[i].State) + " · " + tasks[i].Text, f, tb, bx + 42 * s, ry);
                }
                if (tasks.Count > 3)
                {
                    using (Font f = new Font("Microsoft YaHei UI", 9f * s))
                    using (SolidBrush tb = new SolidBrush(ColorTranslator.FromHtml("#9AA0A6")))
                        g.DrawString("还有 " + (tasks.Count - 3) + " 个任务…", f, tb, bx + 42 * s, by + (44 + 3 * 26) * s);
                }
                return;
            }

            using (Font titleFont = new Font("Microsoft YaHei UI", 11f * Math.Max(1f, s), FontStyle.Bold))
            using (SolidBrush tb = new SolidBrush(ColorTranslator.FromHtml("#25282D")))
            {
                StringFormat fmt = new StringFormat();
                fmt.Trimming = StringTrimming.EllipsisCharacter;
                fmt.FormatFlags = StringFormatFlags.NoWrap;
                g.DrawString(cardTitle, titleFont, tb,
                    new RectangleF(bx + 24 * s, by + 15 * s, cardW - 102 * s, 27 * s), fmt);
            }
            using (Font detailFont = new Font("Microsoft YaHei UI", 9f * s))
            using (SolidBrush db = new SolidBrush(ColorTranslator.FromHtml("#747981")))
            {
                StringFormat fmt = new StringFormat();
                fmt.Trimming = StringTrimming.EllipsisCharacter;
                fmt.FormatFlags = StringFormatFlags.NoWrap;
                g.DrawString(cardDetail, detailFont, db,
                    new RectangleF(bx + 24 * s, by + 43 * s, cardW - 102 * s, 22 * s), fmt);
            }

            // status icon
            Color ibg, ifg; StateColors(cardState, out ibg, out ifg);
            float cx = bx + cardW - 39 * s, cy = by + 42 * s, r = 23 * s;
            using (SolidBrush b = new SolidBrush(ibg))
                g.FillEllipse(b, cx - r, cy - r, r * 2, r * 2);
            using (Pen pen = new Pen(ifg, 3f * s))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                if (cardState == AgentState.Success)
                {
                    g.DrawLines(pen, new PointF[] {
                        new PointF(cx - 9 * s, cy + 1 * s),
                        new PointF(cx - 3 * s, cy + 7 * s),
                        new PointF(cx + 10 * s, cy - 7 * s) });
                }
                else if (cardState == AgentState.Error)
                {
                    g.DrawLine(pen, cx - 7 * s, cy - 7 * s, cx + 7 * s, cy + 7 * s);
                    g.DrawLine(pen, cx + 7 * s, cy - 7 * s, cx - 7 * s, cy + 7 * s);
                }
                else if (cardState == AgentState.Waiting)
                {
                    g.DrawLine(pen, cx, cy - 10 * s, cx, cy + 3 * s);
                    using (SolidBrush dot = new SolidBrush(ifg))
                        g.FillEllipse(dot, cx - 2.2f * s, cy + 7 * s, 4.4f * s, 4.4f * s);
                }
                else if (cardState == AgentState.Thinking || cardState == AgentState.Working)
                {
                    using (SolidBrush dot = new SolidBrush(ifg))
                        for (int i = -1; i <= 1; i++)
                            g.FillEllipse(dot, cx + i * 11 * s - 3.4f * s, cy - 3.4f * s, 6.8f * s, 6.8f * s);
                }
                else
                {
                    using (SolidBrush dot = new SolidBrush(ifg))
                        g.FillEllipse(dot, cx - 3.6f * s, cy - 3.6f * s, 7.2f * s, 7.2f * s);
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

        static void CrashLog(string msg)
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NaiWaPet");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "crash.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + msg + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }

        [STAThread]
        static void Main()
        {
            AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e)
            {
                CrashLog("Unhandled: " + e.ExceptionObject);
                try { MessageBox.Show("奶蛙启动出错，日志在 %AppData%\\NaiWaPet\\crash.log\n" + e.ExceptionObject, "奶蛙"); } catch { }
            };
            Application.ThreadException += delegate(object sender, System.Threading.ThreadExceptionEventArgs e)
            {
                CrashLog("Thread: " + e.Exception);
            };
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            bool createdNew;
            #if DIAG
            using (Mutex mutex = new Mutex(true, "NaiWaPetDiagInstance", out createdNew))
#else
            using (Mutex mutex = new Mutex(true, "NaiWaPetSingleInstance", out createdNew))
#endif
            {
                if (!createdNew)
                {
                    try
                    {
                        using (EventWaitHandle ev = EventWaitHandle.OpenExisting("NaiWaPetShowEvent"))
                            ev.Set();
                    }
                    catch { }
                    return;
                }
                Application.Run(new PetForm());
            }
        }
    }
}
