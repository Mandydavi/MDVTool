using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MDVUninstall
{
    internal static class Program
    {
        public const string RegKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\MDVTool";

        [STAThread]
        private static int Main(string[] args)
        {
            bool quiet = args != null && args.Any(a => a.TrimStart('/', '-').Equals("quiet", StringComparison.OrdinalIgnoreCase));
            // 静默卸载默认保留个人设置；只有显式传 /removedata 才一起删
            bool removeData = args != null && args.Any(a => a.TrimStart('/', '-').Equals("removedata", StringComparison.OrdinalIgnoreCase));

            string dir = ResolveInstallDir();
            if (quiet)
            {
                Uninstaller.Run(dir, removeData);
                return 0;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new UninstallForm(dir));
            return 0;
        }

        /// <summary>优先用卸载程序所在目录；如果那里没有主程序，退回注册表里的 InstallLocation</summary>
        private static string ResolveInstallDir()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            if (File.Exists(Path.Combine(baseDir, "MDV Tool.exe"))) return baseDir;
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RegKey))
                {
                    string loc = k?.GetValue("InstallLocation") as string;
                    if (!string.IsNullOrWhiteSpace(loc) && Directory.Exists(loc)) return loc.TrimEnd('\\');
                }
            }
            catch { }
            return baseDir;
        }
    }

    internal static class Uninstaller
    {
        public static string AppDataDir
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MDVTool");
            }
        }

        public static long DirSize(string dir)
        {
            try
            {
                return Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                    .Sum(f => { try { return new FileInfo(f).Length; } catch { return 0L; } });
            }
            catch { return 0; }
        }

        /// <summary>执行卸载：结束占用进程 → 删快捷方式 → 删注册表 → 可选删设置 → 清空目录 → 退出后自删</summary>
        public static void Run(string dir, bool removeData)
        {
            dir = (dir ?? "").TrimEnd('\\');
            if (dir.Length == 0) return;

            KillInDir(dir);

            // 1) 快捷方式
            try
            {
                string desktop = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "MDV Tool.lnk");
                TryDeleteFile(desktop);

                string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                TryDeleteFile(Path.Combine(programs, "MDV Tool.lnk"));      // 旧版把快捷方式直接放 Programs 根目录
                string group = Path.Combine(programs, "MDV Tool");
                if (Directory.Exists(group)) { try { Directory.Delete(group, true); } catch { } }
            }
            catch { }

            // 2) 卸载入口
            try { Registry.CurrentUser.DeleteSubKeyTree(Program.RegKey, false); } catch { }

            // 3) 个人设置（默认保留，勾选后才删）
            if (removeData)
            {
                try { if (Directory.Exists(AppDataDir)) Directory.Delete(AppDataDir, true); } catch { }
            }

            // 4) 程序目录：保留正在运行的自己，其余全删
            string self = Application.ExecutablePath;
            try
            {
                foreach (var f in Directory.GetFiles(dir))
                {
                    if (string.Equals(Path.GetFullPath(f), Path.GetFullPath(self), StringComparison.OrdinalIgnoreCase)) continue;
                    TryDeleteFile(f);
                }
                foreach (var d in Directory.GetDirectories(dir))
                {
                    try { Directory.Delete(d, true); } catch { }
                }
            }
            catch { }

            // 5) 等本进程退出后删掉自己和目录
            try
            {
                string cmd = "/c ping -n 3 127.0.0.1 >nul & del /f /q \"" + self + "\" & rmdir /s /q \"" + dir + "\"";
                Process.Start(new ProcessStartInfo("cmd.exe", cmd)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    WorkingDirectory = Path.GetTempPath()
                });
            }
            catch { }
        }

        private static void KillInDir(string dir)
        {
            string prefix = dir + "\\";
            int selfPid = Process.GetCurrentProcess().Id;
            foreach (var name in new[] { "MDV Tool", "aria2c", "MDVUninstall" })
            {
                foreach (var p in Process.GetProcessesByName(name))
                {
                    try
                    {
                        if (p.Id == selfPid) continue;
                        string path = null;
                        try { path = p.MainModule?.FileName; } catch { }
                        if (path == null) continue;
                        if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        {
                            p.Kill();
                            p.WaitForExit(1500);
                        }
                    }
                    catch { }
                }
            }
        }

        private static void TryDeleteFile(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    // ==================================================================
    // 界面：与安装向导同一套 Fluent 2.0 配色
    // ==================================================================
    internal static class Ui
    {
        public static readonly Color Bg = Color.FromArgb(0xF7, 0xF5, 0xF0);
        public static readonly Color Surface = Color.White;
        public static readonly Color Ink = Color.FromArgb(0x16, 0x20, 0x2E);
        public static readonly Color Muted = Color.FromArgb(0x5C, 0x68, 0x78);
        public static readonly Color Faint = Color.FromArgb(0x8F, 0x9A, 0xAB);
        public static readonly Color Line = Color.FromArgb(0xE9, 0xE4, 0xDA);
        public static readonly Color LineStrong = Color.FromArgb(0xD8, 0xD2, 0xC6);
        public static readonly Color Navy = Color.FromArgb(0x1F, 0x2D, 0x45);
        public static readonly Color Danger = Color.FromArgb(0xC0, 0x39, 0x2B);
        public static readonly Color DangerSoft = Color.FromArgb(0xFB, 0xEA, 0xE8);
        public static readonly Color Green = Color.FromArgb(0x2F, 0x7D, 0x5B);

        public static Font F(float pt, FontStyle style = FontStyle.Regular)
        {
            try { return new Font("Microsoft YaHei UI", pt, style, GraphicsUnit.Point); }
            catch { return new Font("Microsoft YaHei", pt, style, GraphicsUnit.Point); }
        }

        public static GraphicsPath Round(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            if (rad <= 0) { p.AddRectangle(r); return p; }
            float d = rad * 2f;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void FillRound(Graphics g, Color c, RectangleF r, float rad)
        {
            using (var p = Round(r, rad)) using (var b = new SolidBrush(c)) g.FillPath(b, p);
        }

        public static void StrokeRound(Graphics g, Color c, RectangleF r, float rad, float w = 1f)
        {
            using (var p = Round(r, rad)) using (var pen = new Pen(c, w)) g.DrawPath(pen, p);
        }
    }

    internal enum BtnKind { Primary, Secondary, Ghost, Danger }

    internal sealed class FlatButton : Button
    {
        public BtnKind Kind = BtnKind.Secondary;
        private bool _hover, _down;

        public FlatButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            BackColor = Ui.Surface;
            Cursor = Cursors.Hand;
            Font = Ui.F(9.5f);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            // 先整块铺底色：圆角外的四个角必须显式画成背景色，否则残留黑角
            g.Clear(BackColor);
            var r = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            Color fill, border, text;
            switch (Kind)
            {
                case BtnKind.Primary:
                    fill = !Enabled ? Color.FromArgb(0xC9, 0xD0, 0xDA) : _down ? Color.FromArgb(0x16, 0x22, 0x36) : _hover ? Ui.Navy : Ui.Navy;
                    border = fill; text = Color.White; break;
                case BtnKind.Danger:
                    fill = !Enabled ? Color.FromArgb(0xE2, 0xC3, 0xBF) : _down ? Color.FromArgb(0xA5, 0x30, 0x24) : _hover ? Color.FromArgb(0xD0, 0x4A, 0x3C) : Ui.Danger;
                    border = fill; text = Color.White; break;
                case BtnKind.Ghost:
                    fill = _down ? Color.FromArgb(0xE8, 0xE2, 0xD6) : _hover ? Color.FromArgb(0xF0, 0xEC, 0xE3) : BackColor;
                    border = fill; text = Enabled ? Ui.Muted : Ui.Faint; break;
                default:
                    fill = _down ? Color.FromArgb(0xF0, 0xEC, 0xE3) : _hover ? Color.FromArgb(0xFB, 0xF9, 0xF5) : Color.White;
                    border = Enabled ? Ui.LineStrong : Ui.Line;
                    text = Enabled ? Ui.Ink : Ui.Faint; break;
            }
            Ui.FillRound(g, fill, r, 7);
            if (border != fill) Ui.StrokeRound(g, border, r, 7, 1f);
            TextRenderer.DrawText(g, Text, Font, Rectangle.Round(r), text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }

    internal sealed class FlatCheckBox : CheckBox
    {
        public FlatCheckBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            AutoSize = false;
            BackColor = Ui.Surface;
            ForeColor = Ui.Ink;
            Font = Ui.F(9.5f);
            Cursor = Cursors.Hand;
        }

        protected override void OnPaintBackground(PaintEventArgs e) { e.Graphics.Clear(BackColor); }
        protected override void OnCheckedChanged(EventArgs e) { Invalidate(); base.OnCheckedChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            var box = new RectangleF(1, (Height - 18) / 2f, 18, 18);
            Ui.FillRound(g, Checked ? Ui.Navy : Color.White, box, 5);
            Ui.StrokeRound(g, Checked ? Ui.Navy : Color.FromArgb(0xC9, 0xC2, 0xB4), box, 5, 1.2f);
            if (Checked)
            {
                using (var pen = new Pen(Color.White, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    g.DrawLines(pen, new[]
                    {
                        new PointF(box.X + 4f, box.Y + 9.2f),
                        new PointF(box.X + 7.6f, box.Y + 12.6f),
                        new PointF(box.X + 13.8f, box.Y + 5.6f)
                    });
            }
            TextRenderer.DrawText(g, Text, Font,
                new Rectangle((int)box.Right + 9, 0, Width - (int)box.Right - 9, Height), ForeColor,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
        }
    }

    internal sealed class CardPanel : Panel
    {
        public CardPanel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Ui.Surface;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var bg = new SolidBrush(Parent != null ? Parent.BackColor : Ui.Bg)) g.FillRectangle(bg, ClientRectangle);
            var r = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            Ui.FillRound(g, Ui.Surface, r, 10);
            Ui.StrokeRound(g, Ui.Line, r, 10, 1f);
        }
    }

    /// <summary>顶部危险徽章：淡红圆 + 白色叉号</summary>
    internal sealed class WarnBadge : Control
    {
        public WarnBadge()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Size = new Size(44, 44);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var bg = new SolidBrush(Ui.Bg)) g.FillRectangle(bg, ClientRectangle);
            using (var soft = new SolidBrush(Ui.DangerSoft)) g.FillEllipse(soft, 0, 0, 43, 43);
            using (var b = new SolidBrush(Ui.Danger)) g.FillEllipse(b, 8, 8, 27, 27);
            using (var pen = new Pen(Color.White, 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawLine(pen, 15.5f, 15.5f, 27.5f, 27.5f);
                g.DrawLine(pen, 27.5f, 15.5f, 15.5f, 27.5f);
            }
        }
    }

    internal sealed class UninstallForm : Form
    {
        private readonly string _dir;
        private readonly FlatButton _cancel = new FlatButton { Kind = BtnKind.Secondary, Text = "取消" };
        private readonly FlatButton _ok = new FlatButton { Kind = BtnKind.Danger, Text = "卸载" };
        private readonly FlatCheckBox _removeData = new FlatCheckBox
        {
            Text = "同时删除个人设置与规则（%APPDATA%\\MDVTool）",
            Checked = false
        };
        private readonly Label _status = new Label();
        private bool _running;

        public UninstallForm(string dir)
        {
            _dir = dir;
            Text = "卸载 MDV Tool";
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(540, 388);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            Font = Ui.F(9.5f);
            BackColor = Ui.Bg;
            DoubleBuffered = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var badge = new WarnBadge { Location = new Point(30, 26) };
            Controls.Add(badge);
            AddLabel("卸载 MDV Tool", 15.5f, Ui.Ink, 88, 24, FontStyle.Bold);
            AddLabel("将从这台电脑移除 MDV Tool", 9.5f, Ui.Muted, 90, 52);

            var card = new CardPanel { Location = new Point(30, 92), Size = new Size(480, 150) };
            Controls.Add(card);
            AddLabel("将移除", 9f, Ui.Muted, 20, 14, FontStyle.Regular, card);
            AddLabel("程序文件、下载组件与运行数据 data\\（约 " + Fmt(Uninstaller.DirSize(dir)) + "）\r\n桌面与开始菜单快捷方式、设置 → 应用里的卸载入口",
                9.5f, Ui.Ink, 20, 36, FontStyle.Regular, card, 440, 42);
            AddLabel("不会动", 9f, Ui.Muted, 20, 88, FontStyle.Regular, card);
            AddLabel("已下载的文件与模型、浏览器扩展（扩展需在浏览器扩展管理页手动移除）",
                9.5f, Ui.Ink, 20, 108, FontStyle.Regular, card, 440, 22);

            _removeData.BackColor = Ui.Bg;
            _removeData.SetBounds(32, 258, 470, 26);
            Controls.Add(_removeData);

            _status.AutoSize = false;
            _status.SetBounds(32, 292, 470, 22);
            _status.Font = Ui.F(9f);
            _status.ForeColor = Ui.Muted;
            _status.Text = "卸载位置：" + dir;
            _status.AutoEllipsis = true;
            Controls.Add(_status);

            var foot = new Panel { Dock = DockStyle.Bottom, Height = 64, BackColor = Ui.Surface };
            foot.Paint += (s, e) => { using (var pen = new Pen(Ui.Line, 1f)) e.Graphics.DrawLine(pen, 0, 0, foot.Width, 0); };
            Controls.Add(foot);
            _cancel.SetBounds(316, 15, 88, 34);
            _cancel.Click += (s, e) => { if (!_running) Close(); };
            foot.Controls.Add(_cancel);
            _ok.SetBounds(412, 15, 100, 34);
            _ok.Click += (s, e) => DoUninstall();
            foot.Controls.Add(_ok);
            AcceptButton = _ok;
            CancelButton = _cancel;
        }

        private void AddLabel(string text, float pt, Color color, int x, int y, FontStyle style = FontStyle.Regular,
            Control parent = null, int w = 0, int h = 0)
        {
            var l = new Label
            {
                Text = text,
                Font = Ui.F(pt, style),
                ForeColor = color,
                BackColor = parent is CardPanel ? Ui.Surface : Ui.Bg,
                Location = new Point(x, y),
                AutoSize = w == 0,
                UseMnemonic = false
            };
            if (w > 0) { l.AutoSize = false; l.Size = new Size(w, h); }
            (parent ?? this).Controls.Add(l);
        }

        private static string Fmt(long bytes)
        {
            double v = bytes;
            string[] units = { "B", "KB", "MB", "GB" };
            int i = 0;
            while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
            return i == 0 ? (long)v + " B" : v.ToString("0.#") + " " + units[i];
        }

        private void DoUninstall()
        {
            if (_running) return;
            _running = true;
            _ok.Enabled = false;
            _cancel.Enabled = false;
            _removeData.Enabled = false;
            _status.Text = "正在卸载，请稍候…";
            Refresh();

            try
            {
                Uninstaller.Run(_dir, _removeData.Checked);
                _status.Text = "已卸载。程序目录将在窗口关闭后自动清理。";
            }
            catch (Exception ex)
            {
                _status.Text = "卸载过程中出现问题：" + ex.Message;
            }

            var timer = new Timer { Interval = 700 };
            timer.Tick += (s, e) => { timer.Stop(); Close(); };
            timer.Start();
        }
    }
}
