using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MDVPack
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                var pack = Package.Read();
                if (pack == null)
                {
                    if (Has(args, "verify"))
                    {
                        Console.WriteLine("NOT_A_PACKAGE");
                        return 1;
                    }
                    MessageBox.Show("这是打包器模板，不是发布包。\n请运行 pack.bat 生成发布包。",
                        "MDV 打包器", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 1;
                }

                if (Has(args, "verify"))
                {
                    Console.WriteLine("OK mode=" + pack.Mode +
                                      " version=" + pack.Version +
                                      " payload=" + new FileInfo(pack.Zip).Length);
                    return 0;
                }

                if (string.Equals(pack.Mode, "setup", StringComparison.OrdinalIgnoreCase))
                {
                    Application.Run(new SetupWizard(pack));
                    return 0;
                }
                return Sfx.Run(pack);
            }
            catch (Exception ex)
            {
                if (Has(args, "verify")) Console.WriteLine("ERROR " + ex.Message);
                else MessageBox.Show("展开失败：" + ex.Message, "MDV 打包器",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }

        private static bool Has(string[] args, string name)
        {
            if (args == null) return false;
            foreach (string a in args)
                if (string.Equals(a.TrimStart('/', '-'), name, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }
    }

    /// <summary>
    /// 读取附加在 exe 尾部的 payload：
    /// [stub][payload.zip][config.json][magic 8B][payloadLen 8B][configLen 8B]
    /// 往 PE 尾部追加数据不影响 Windows 加载器，因此一个模板能拼出多种形态的发布包。
    /// </summary>
    internal sealed class Package
    {
        public string Mode = "sfx";
        public string Name = "MDV Tool";
        public string Version = "";
        public string Exe = "MDV Tool.exe";
        public string Id = "MDVTool";
        public string Zip = "";

        public static Package Read()
        {
            string own = Application.ExecutablePath;
            using (var fs = new FileStream(own, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (fs.Length < 64) return null;
                fs.Seek(-24, SeekOrigin.End);
                var tail = new byte[24];
                if (fs.Read(tail, 0, 24) != 24) return null;
                if (Encoding.ASCII.GetString(tail, 0, 8) != "MDVPACK1") return null;
                long payloadLen = BitConverter.ToInt64(tail, 8);
                long configLen = BitConverter.ToInt64(tail, 16);
                if (payloadLen <= 0 || configLen < 0 || payloadLen + configLen + 24 > fs.Length) return null;

                long configStart = fs.Length - 24 - configLen;
                long payloadStart = configStart - payloadLen;

                var cfgBytes = new byte[(int)configLen];
                fs.Position = configStart;
                if (fs.Read(cfgBytes, 0, cfgBytes.Length) != cfgBytes.Length) return null;
                string cfg = Encoding.UTF8.GetString(cfgBytes);

                var p = new Package
                {
                    Mode = Pick(cfg, "mode", "sfx"),
                    Name = Pick(cfg, "name", "MDV Tool"),
                    Version = Pick(cfg, "version", ""),
                    Exe = Pick(cfg, "exe", "MDV Tool.exe"),
                    Id = Pick(cfg, "id", "MDVTool"),
                };

                string safeVer = Regex.Replace(p.Version, "[^0-9A-Za-z.-]", "_");
                string zip = Path.Combine(Path.GetTempPath(),
                    "mdvpack-" + p.Id + "-" + safeVer + "-" + (payloadLen % 1000000) + ".zip");
                using (var outFs = new FileStream(zip, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.Position = payloadStart;
                    var buf = new byte[1048576];
                    long left = payloadLen;
                    while (left > 0)
                    {
                        int n = fs.Read(buf, 0, (int)Math.Min(buf.Length, left));
                        if (n <= 0) break;
                        outFs.Write(buf, 0, n);
                        left -= n;
                    }
                }
                p.Zip = zip;
                return p;
            }
        }

        private static string Pick(string json, string key, string fallback)
        {
            var m = Regex.Match(json, "\"" + key + "\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"");
            return m.Success ? m.Groups[1].Value : fallback;
        }

        public void ExtractTo(string dir, Action<int, string> progress)
        {
            Directory.CreateDirectory(dir);
            using (var za = ZipFile.OpenRead(Zip))
            {
                int total = Math.Max(1, za.Entries.Count);
                int i = 0;
                foreach (var e in za.Entries)
                {
                    i++;
                    string rel = e.FullName.Replace('/', Path.DirectorySeparatorChar);
                    string dest = Path.Combine(dir, rel);
                    if (e.FullName.EndsWith("/") || e.FullName.EndsWith("\\"))
                    {
                        Directory.CreateDirectory(dest);
                        continue;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    try { e.ExtractToFile(dest, true); }
                    catch (IOException) { }
                    if (progress != null) progress(i * 100 / total, rel);
                }
            }
        }
    }

    /// <summary>单文件自解压：双击后展开到用户目录并直接运行，接收方只看到一个 exe。</summary>
    internal static class Sfx
    {
        public static int Run(Package pack)
        {
            string root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MDV", pack.Id, string.IsNullOrEmpty(pack.Version) ? "current" : pack.Version);
            string marker = Path.Combine(root, ".mdv-ready");
            string exe = Path.Combine(root, pack.Exe);

            // 是否需要（重新）解压。不能只看 .mdv-ready：同一版本号重建后内容可能已变，
            // 若只认标记就会一直启动旧的已解压副本。这里额外做内容校验——比较包内主程序
            // 与已解压文件的字节数，不一致就重新解压覆盖，保证同版本重建也能真正更新。
            bool needExtract = !File.Exists(marker) || !File.Exists(exe);
            if (!needExtract)
            {
                long expected = -1;
                try
                {
                    using (var za = ZipFile.OpenRead(pack.Zip))
                    {
                        var entry = za.GetEntry(pack.Exe)
                                    ?? za.Entries.FirstOrDefault(en =>
                                        string.Equals(Path.GetFileName(en.FullName), pack.Exe,
                                            StringComparison.OrdinalIgnoreCase));
                        if (entry != null) expected = entry.Length;
                    }
                }
                catch { /* 读包失败则退化为按原逻辑启动 */ }

                if (expected >= 0)
                {
                    var info = new FileInfo(exe);
                    if (info.Length != expected) needExtract = true;
                }
            }

            if (needExtract)
            {
                // 旧实例会锁住主程序，导致覆盖失败（IOException 被吞、仍旧版）——先结束同路径的运行实例
                TryKillRunning(exe);
                pack.ExtractTo(root, null);
                File.WriteAllText(marker, pack.Version);
            }
            if (!File.Exists(exe)) throw new Exception("发布包里缺少主程序：" + pack.Exe);
            Process.Start(new ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                WorkingDirectory = root,
            });
            return 0;
        }

        /// <summary>结束正在运行的同路径主程序实例（否则无法覆盖它）。</summary>
        private static void TryKillRunning(string exe)
        {
            try
            {
                string name = Path.GetFileNameWithoutExtension(exe);
                foreach (var p in Process.GetProcessesByName(name))
                {
                    try
                    {
                        if (string.Equals(p.MainModule.FileName, exe, StringComparison.OrdinalIgnoreCase))
                        {
                            p.Kill();
                            p.WaitForExit(3000);
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }
    }

    // ==================================================================
    // 安装向导 UI 基础件：Fluent 2.0 配色（暖白 / 墨蓝 / 香槟金）+ 自绘圆角控件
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
        public static readonly Color Navy2 = Color.FromArgb(0x2B, 0x3D, 0x5C);
        public static readonly Color Gold = Color.FromArgb(0xB0, 0x8D, 0x57);
        public static readonly Color Green = Color.FromArgb(0x2F, 0x7D, 0x5B);
        public static readonly Color GreenSoft = Color.FromArgb(0xE9, 0xF4, 0xEE);
        public static readonly Color Surface2 = Color.FromArgb(0xF2, 0xEE, 0xE6);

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

        public static void Text(Graphics g, string text, Font font, Color color, RectangleF rect,
            TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.Top)
        {
            TextRenderer.DrawText(g, text, font, Rectangle.Round(rect), color,
                flags | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak);
        }
    }

    internal enum BtnKind { Primary, Secondary, Ghost }

    /// <summary>圆角扁平按钮（自绘，悬停 / 按下 / 禁用三态）</summary>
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
            // 不调用 base：透明背景会让 WinForms 借父容器 DC 重绘，和自绘文字叠加出残影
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
                    fill = !Enabled ? Color.FromArgb(0xC9, 0xD0, 0xDA) : _down ? Color.FromArgb(0x16, 0x22, 0x36) : _hover ? Ui.Navy2 : Ui.Navy;
                    border = fill;
                    text = Color.White;
                    break;
                case BtnKind.Ghost:
                    fill = _down ? Color.FromArgb(0xE8, 0xE2, 0xD6) : _hover ? Color.FromArgb(0xF0, 0xEC, 0xE3) : BackColor;
                    border = fill;
                    text = Enabled ? Ui.Muted : Ui.Faint;
                    break;
                default:
                    fill = _down ? Color.FromArgb(0xF0, 0xEC, 0xE3) : _hover ? Color.FromArgb(0xFB, 0xF9, 0xF5) : Color.White;
                    border = Enabled ? Ui.LineStrong : Ui.Line;
                    text = Enabled ? Ui.Ink : Ui.Faint;
                    break;
            }
            Ui.FillRound(g, fill, r, 7);
            if (border != fill) Ui.StrokeRound(g, border, r, 7, 1f);
            TextRenderer.DrawText(g, Text, Font, Rectangle.Round(r), text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }

    /// <summary>圆角复选框（自绘）</summary>
    internal sealed class FlatCheckBox : CheckBox
    {
        public FlatCheckBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            AutoSize = false;
            BackColor = Color.White;
            ForeColor = Ui.Ink;
            Font = Ui.F(9.5f);
            Cursor = Cursors.Hand;
        }

        protected override void OnCheckedChanged(EventArgs e) { Invalidate(); base.OnCheckedChanged(e); }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
        }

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

    /// <summary>白色圆角卡片（1px 暖灰描边）</summary>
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

    /// <summary>圆角输入框（外层画圆角边框，内部无边框 TextBox）</summary>
    internal sealed class RoundInput : Panel
    {
        public readonly TextBox Box = new TextBox();

        public RoundInput()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Ui.Surface;
            Height = 38;
            Box.BorderStyle = BorderStyle.None;
            Box.BackColor = Ui.Surface;
            Box.ForeColor = Ui.Ink;
            Box.Font = Ui.F(9.5f);
            Box.GotFocus += (s, e) => Invalidate();
            Box.LostFocus += (s, e) => Invalidate();
            Controls.Add(Box);
            Resize += (s, e) => LayoutBox();
            LayoutBox();
        }

        private void LayoutBox()
        {
            Box.SetBounds(13, Math.Max(0, (Height - Box.Height) / 2), Math.Max(10, Width - 26), Box.Height);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var bg = new SolidBrush(Parent != null ? Parent.BackColor : Ui.Bg)) g.FillRectangle(bg, ClientRectangle);
            var r = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            Ui.FillRound(g, Ui.Surface, r, 7);
            Ui.StrokeRound(g, Box.Focused ? Ui.Navy : Ui.LineStrong, r, 7, Box.Focused ? 1.4f : 1f);
        }
    }

    /// <summary>圆角进度条（墨蓝填充 / 暖灰轨道）</summary>
    internal sealed class ProgressBarEx : Control
    {
        private int _value;
        public int Value
        {
            get { return _value; }
            set { _value = Math.Max(0, Math.Min(100, value)); Invalidate(); }
        }

        public ProgressBarEx()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Height = 12;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var bg = new SolidBrush(Parent != null ? Parent.BackColor : Ui.Bg)) g.FillRectangle(bg, ClientRectangle);
            var track = new RectangleF(0, (Height - 10) / 2f, Width, 10);
            Ui.FillRound(g, Color.FromArgb(0xEC, 0xE7, 0xDC), track, 5);
            if (_value > 0)
            {
                float w = Math.Max(10f, Width * _value / 100f);
                Ui.FillRound(g, Ui.Navy, new RectangleF(0, track.Y, Math.Min(w, Width), 10), 5);
            }
        }
    }

    /// <summary>圆形序号徽章（欢迎页 1 / 2 / 3）：墨蓝圆底 + 白色数字，抗锯齿自绘</summary>
    internal sealed class NumBadge : Control
    {
        public string Text = "";

        public NumBadge()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Size = new Size(24, 24);
            Font = Ui.F(8.5f, FontStyle.Bold);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var bg = new SolidBrush(Parent != null ? Parent.BackColor : Ui.Surface)) g.FillRectangle(bg, ClientRectangle);
            using (var soft = new SolidBrush(Color.FromArgb(0xEE, 0xF2, 0xF8))) g.FillEllipse(soft, 0, 0, 23, 23);
            using (var b = new SolidBrush(Ui.Navy)) g.FillEllipse(b, 3, 3, 17, 17);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(3, 3, 17, 17), Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>完成页的绿色对勾徽章</summary>
    internal sealed class DoneBadge : Control
    {
        public DoneBadge()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Size = new Size(56, 56);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var bg = new SolidBrush(Parent != null ? Parent.BackColor : Ui.Bg)) g.FillRectangle(bg, ClientRectangle);
            using (var soft = new SolidBrush(Ui.GreenSoft)) g.FillEllipse(soft, 0, 0, 55, 55);
            using (var b = new SolidBrush(Ui.Green)) g.FillEllipse(b, 10, 10, 35, 35);
            using (var pen = new Pen(Color.White, 2.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                g.DrawLines(pen, new[]
                {
                    new PointF(19f, 28.5f), new PointF(25.5f, 35f), new PointF(36.5f, 22.5f)
                });
        }
    }

    /// <summary>左侧品牌栏：墨蓝渐变 + 自适应单行 MDV 标识 + 版本 + 步骤圆点</summary>
    internal sealed class SidePanel : Panel
    {
        public string Version = "";
        public int Step = 0;
        public int StepCount = 6;

        public SidePanel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Dock = DockStyle.Left;
            Width = 224;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            using (var lg = new LinearGradientBrush(new Rectangle(0, 0, Width, Height), Ui.Navy, Color.FromArgb(0x14, 0x1F, 0x31), 90f))
                g.FillRectangle(lg, ClientRectangle);
            using (var gold = new SolidBrush(Ui.Gold)) g.FillRectangle(gold, 0, 0, Width, 3);

            // 标识方块：白色圆角 56×56，MDV 按可用宽度自动选字号，保证单行不换行
            var tile = new RectangleF(28, 44, 56, 56);
            Ui.FillRound(g, Color.White, tile, 14);
            Font markFont = null;
            for (float size = 16f; size >= 8f; size -= 0.5f)
            {
                var f = new Font("Segoe UI", size, FontStyle.Bold);
                var sz = g.MeasureString("MDV", f, 1000, StringFormat.GenericTypographic);
                if (sz.Width <= 44f) { markFont = f; break; }
                f.Dispose();
            }
            if (markFont == null) markFont = new Font("Segoe UI", 9f, FontStyle.Bold);
            using (markFont)
            using (var b = new SolidBrush(Ui.Navy))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                g.DrawString("MDV", markFont, b, new RectangleF(tile.X, tile.Y + 1, tile.Width, tile.Height), sf);

            using (var nameFont = Ui.F(14f, FontStyle.Bold))
            using (var b = new SolidBrush(Color.White))
                g.DrawString("MDV Tool", nameFont, b, 26, 116);

            if (!string.IsNullOrEmpty(Version))
                using (var vf = Ui.F(9.5f, FontStyle.Bold))
                using (var b = new SolidBrush(Ui.Gold))
                    g.DrawString("v" + Version, vf, b, 27, 148);

            using (var pen = new Pen(Color.FromArgb(46, 255, 255, 255), 1f)) g.DrawLine(pen, 28, 176, Width - 28, 176);

            using (var sf = Ui.F(8.5f))
            using (var b = new SolidBrush(Color.FromArgb(0xA9, 0xB6, 0xC9)))
                g.DrawString("离线完整安装包\r\nOffline full package", sf, b, 27, 188);

            // 步骤圆点
            int y = Height - 78;
            for (int i = 0; i < StepCount; i++)
            {
                Color col = i == Step ? Ui.Gold : (i < Step ? Color.FromArgb(0x9F, 0xB0, 0xC8) : Color.FromArgb(0x46, 0x59, 0x75));
                using (var b = new SolidBrush(col))
                {
                    if (i == Step) g.FillEllipse(b, 28 + i * 17, y, 9, 9);
                    else g.FillEllipse(b, 29 + i * 17, y + 1, 7, 7);
                }
            }

            using (var ff = Ui.F(8f))
            using (var b = new SolidBrush(Color.FromArgb(0x8A, 0x99, 0xAF)))
                g.DrawString("Mandydavi · MIT License", ff, b, 27, Height - 46);
        }
    }

    /// <summary>
    /// Fluent 2.0 风格多步安装向导：左侧墨蓝品牌栏 + 右侧暖白分页 + 底部按钮栏。
    /// 步骤：欢迎 → 自述 → 安装位置 → 附加任务 → 正在安装 → 完成。
    /// </summary>
    internal sealed class SetupWizard : Form
    {
        private readonly Package _pack;
        private readonly SidePanel _side = new SidePanel();
        private readonly Panel _host = new Panel();
        private readonly Panel[] _pages = new Panel[6];
        private readonly FlatButton _back = new FlatButton { Kind = BtnKind.Secondary, Text = "上一步" };
        private readonly FlatButton _next = new FlatButton { Kind = BtnKind.Primary, Text = "下一步" };
        private readonly FlatButton _cancel = new FlatButton { Kind = BtnKind.Secondary, Text = "取消" };
        private readonly RoundInput _dir = new RoundInput();
        private readonly FlatCheckBox _desktop = new FlatCheckBox { Text = "创建桌面快捷方式" };
        private readonly FlatCheckBox _startMenu = new FlatCheckBox { Text = "创建开始菜单快捷方式与卸载入口" };
        private readonly FlatCheckBox _run = new FlatCheckBox { Text = "安装完成后运行 MDV Tool" };
        private readonly ProgressBarEx _bar = new ProgressBarEx();
        private readonly Label _progressText = new Label();
        private readonly Label _progressPct = new Label();
        private readonly Label _doneText = new Label();
        private int _step;
        private bool _installing;

        public SetupWizard(Package pack)
        {
            _pack = pack;
            Text = pack.Name + " 安装";
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(764, 508);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            Font = Ui.F(9.5f);
            BackColor = Ui.Bg;
            DoubleBuffered = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            _side.Version = pack.Version ?? "";

            BuildFooter();
            _host.Dock = DockStyle.Fill;
            _host.BackColor = Ui.Bg;
            Controls.Add(_host);
            Controls.Add(_side);

            BuildPages();
            AcceptButton = _next;
            CancelButton = _cancel;
            ShowStep(0);
        }

        private void BuildFooter()
        {
            var foot = new Panel { Dock = DockStyle.Bottom, Height = 64, BackColor = Ui.Surface };
            foot.Paint += (s, e) =>
            {
                using (var pen = new Pen(Ui.Line, 1f)) e.Graphics.DrawLine(pen, 0, 0, foot.Width, 0);
            };

            _back.SetBounds(214, 15, 92, 34);
            _back.Click += (s, e) => { if (_step > 0 && _step < 5 && !_installing) ShowStep(_step - 1); };
            foot.Controls.Add(_back);

            _next.SetBounds(314, 15, 104, 34);
            _next.Click += Next_Click;
            foot.Controls.Add(_next);

            _cancel.SetBounds(426, 15, 84, 34);
            _cancel.Click += (s, e) => Close();
            foot.Controls.Add(_cancel);

            _host.Controls.Add(foot);
            // Dock 顺序：Fill 的 _host 先加，Bottom 的 foot 后加 → foot 占底部，_host 内容区在 foot 之上
            foot.BringToFront();
        }

        private Panel NewPage()
        {
            var p = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Bg, Visible = false };
            _host.Controls.Add(p);
            p.BringToFront();
            return p;
        }

        private static Label Lbl(Control parent, string text, float pt, Color color, int x, int y,
            int w = 0, int h = 0, FontStyle style = FontStyle.Regular, Color? bg = null)
        {
            var l = new Label
            {
                Text = text,
                Font = Ui.F(pt, style),
                ForeColor = color,
                BackColor = bg ?? Ui.Bg,
                Location = new Point(x, y),
                AutoSize = w == 0,
                UseMnemonic = false
            };
            if (w > 0) { l.AutoSize = false; l.Size = new Size(w, h); }
            parent.Controls.Add(l);
            return l;
        }

        private static void PageHead(Panel page, string title, string sub)
        {
            Lbl(page, title, 17f, Ui.Ink, 30, 26, 0, 0, FontStyle.Bold);
            if (!string.IsNullOrEmpty(sub)) Lbl(page, sub, 9.5f, Ui.Muted, 32, 68);
        }

        private static void FeatureRow(CardPanel card, int y, string num, string head, string desc)
        {
            var badge = new NumBadge { Text = num, Location = new Point(22, y) };
            card.Controls.Add(badge);
            Lbl(card, head, 10.5f, Ui.Ink, 58, y - 2, 0, 0, FontStyle.Bold, Ui.Surface);
            Lbl(card, desc, 9f, Ui.Muted, 58, y + 22, 392, 36, FontStyle.Regular, Ui.Surface);
        }

        private void BuildPages()
        {
            for (int i = 0; i < _pages.Length; i++) _pages[i] = NewPage();

            // ---------------- 0 欢迎 ----------------
            PageHead(_pages[0], "欢迎使用 MDV Tool 安装程序", "下载 · 整理 · 自动化 —— 一条链接，剩下的交给它");
            var welcomeCard = new CardPanel { Location = new Point(30, 108), Size = new Size(474, 212) };
            _pages[0].Controls.Add(welcomeCard);
            FeatureRow(welcomeCard, 24, "1", "完整离线包", "主程序、下载引擎与浏览器扩展都在里面，装完即用、不用联网。");
            FeatureRow(welcomeCard, 92, "2", "干净安装", "装到你的用户目录，不写系统目录；自带卸载入口，删得干净。");
            FeatureRow(welcomeCard, 160, "3", "官方发布版本", "可在软件「设置 → 安全与验证」里核对发布清单与 SHA-256。");
            Lbl(_pages[0], "点击「下一步」继续", 9.5f, Ui.Faint, 32, 344);

            // ---------------- 1 自述信息 ----------------
            PageHead(_pages[1], "自述信息", "MDV Tool " + (string.IsNullOrEmpty(_pack.Version) ? "" : "v" + _pack.Version) + " · 安装前先了解一下");
            var infoCard = new CardPanel { Location = new Point(30, 108), Size = new Size(474, 250) };
            _pages[1].Controls.Add(infoCard);
            InfoRow(infoCard, 20, "版本", string.IsNullOrEmpty(_pack.Version) ? "—" : "v" + _pack.Version);
            InfoRow(infoCard, 54, "包含内容",
                "主程序 MDV Tool.exe（自包含，无需 .NET）\r\n" +
                "卸载程序 MDVUninstall.exe\r\n" +
                "下载引擎 aria2c.exe · 浏览器扩展 BrowserExtension\\\r\n" +
                "运行数据 data\\（下载历史、更新标记）", 92);
            InfoRow(infoCard, 158, "卸载", "开始菜单里的「卸载 MDV Tool」，\r\n或 设置 → 应用 → MDV Tool", 56);
            Lbl(_pages[1], "安装位置默认为当前用户目录，不需要管理员权限", 9f, Ui.Faint, 32, 374);

            // ---------------- 2 安装位置 ----------------
            PageHead(_pages[2], "选择安装位置", "MDV Tool 将安装到下面的目录");
            Lbl(_pages[2], "安装到", 9.5f, Ui.Ink, 32, 112);
            _dir.SetBounds(30, 138, 388, 38);
            _dir.Box.Text = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MDV Tool");
            _pages[2].Controls.Add(_dir);
            var browse = new FlatButton { Kind = BtnKind.Secondary, Text = "浏览…" };
            browse.SetBounds(428, 138, 76, 38);
            browse.Click += (s, e) =>
            {
                using (var d = new FolderBrowserDialog { SelectedPath = _dir.Box.Text })
                    if (d.ShowDialog() == DialogResult.OK) _dir.Box.Text = d.SelectedPath;
            };
            _pages[2].Controls.Add(browse);

            var spaceCard = new CardPanel { Location = new Point(30, 200), Size = new Size(474, 104) };
            _pages[2].Controls.Add(spaceCard);
            Lbl(spaceCard, "所需空间", 9f, Ui.Muted, 20, 16, 0, 0, FontStyle.Regular, Ui.Surface);
            Lbl(spaceCard, "约 80 MB（完整离线包）", 10f, Ui.Ink, 20, 36, 0, 0, FontStyle.Bold, Ui.Surface);
            Lbl(spaceCard, "建议安装在用户目录或非系统盘，方便以后直接覆盖更新。", 9f, Ui.Muted, 20, 66, 420, 22, FontStyle.Regular, Ui.Surface);

            // ---------------- 3 附加任务 ----------------
            PageHead(_pages[3], "选择附加任务", "安装时顺便要做的事，之后都可以手动调整");
            var taskCard = new CardPanel { Location = new Point(30, 108), Size = new Size(474, 132) };
            _pages[3].Controls.Add(taskCard);
            _desktop.Checked = true;
            _desktop.SetBounds(20, 16, 420, 28);
            taskCard.Controls.Add(_desktop);
            _startMenu.Checked = true;
            _startMenu.SetBounds(20, 52, 420, 28);
            taskCard.Controls.Add(_startMenu);
            _run.Checked = true;
            _run.SetBounds(20, 88, 420, 28);
            taskCard.Controls.Add(_run);
            Lbl(_pages[3], "桌面快捷方式与开始菜单入口随时可以删掉，不影响使用。", 9f, Ui.Faint, 32, 258);

            // ---------------- 4 正在安装 ----------------
            PageHead(_pages[4], "正在安装", "正在把文件写入安装目录，请稍候…");
            _bar.SetBounds(32, 122, 472, 12);
            _pages[4].Controls.Add(_bar);
            _progressPct.AutoSize = false;
            _progressPct.SetBounds(404, 142, 100, 22);
            _progressPct.TextAlign = ContentAlignment.MiddleRight;
            _progressPct.Font = Ui.F(9.5f, FontStyle.Bold);
            _progressPct.ForeColor = Ui.Navy;
            _pages[4].Controls.Add(_progressPct);
            _progressText.AutoSize = false;
            _progressText.SetBounds(32, 142, 366, 22);
            _progressText.Font = Ui.F(9f);
            _progressText.ForeColor = Ui.Muted;
            _progressText.AutoEllipsis = true;
            _pages[4].Controls.Add(_progressText);
            var tipCard = new CardPanel { Location = new Point(30, 190), Size = new Size(474, 74) };
            _pages[4].Controls.Add(tipCard);
            Lbl(tipCard, "安装过程不会联网下载组件；下载引擎与浏览器扩展随包分发。", 9f, Ui.Muted, 20, 16, 430, 22, FontStyle.Regular, Ui.Surface);
            Lbl(tipCard, "安装完成后可立即运行，或稍后从开始菜单打开。", 9f, Ui.Muted, 20, 40, 430, 22, FontStyle.Regular, Ui.Surface);

            // ---------------- 5 完成 ----------------
            var badge = new DoneBadge { Location = new Point(32, 28) };
            _pages[5].Controls.Add(badge);
            Lbl(_pages[5], "MDV Tool 安装完成", 17f, Ui.Ink, 102, 28, 0, 0, FontStyle.Bold);
            Lbl(_pages[5], "已安装到下面的目录", 9.5f, Ui.Muted, 104, 66);
            var doneCard = new CardPanel { Location = new Point(30, 112), Size = new Size(474, 128) };
            _pages[5].Controls.Add(doneCard);
            _doneText.AutoSize = false;
            _doneText.SetBounds(20, 18, 434, 92);
            _doneText.BackColor = Ui.Surface;
            _doneText.ForeColor = Ui.Ink;
            _doneText.Font = Ui.F(9.5f);
            doneCard.Controls.Add(_doneText);
            Lbl(_pages[5], "点击「完成」退出安装程序。", 9.5f, Ui.Muted, 32, 266);

        }

        private static void InfoRow(CardPanel card, int y, string label, string value, int valueHeight = 24)
        {
            Lbl(card, label, 9f, Ui.Muted, 20, y, 72, 22, FontStyle.Regular, Ui.Surface);
            Lbl(card, value, 9.5f, Ui.Ink, 100, y, 356, valueHeight, FontStyle.Regular, Ui.Surface);
        }

        private void ShowStep(int n)
        {
            _step = n;
            for (int i = 0; i < _pages.Length; i++) _pages[i].Visible = i == n;
            _side.Step = n;
            _side.Invalidate();
            _back.Enabled = n > 0 && n < 5 && !_installing;
            _cancel.Enabled = !_installing && n < 5;
            _next.Enabled = !_installing;
            _next.Text = n == 3 ? "安装" : (n == 5 ? "完成" : "下一步");
        }

        private async void Next_Click(object sender, EventArgs e)
        {
            if (_step == 5) { FinishAndClose(); return; }
            if (_step < 3) { ShowStep(_step + 1); return; }
            if (_step != 3 || _installing) return;

            string dir = _dir.Box.Text.Trim();
            if (string.IsNullOrEmpty(dir)) { MessageBox.Show(this, "请选择安装目录。", "MDV Tool 安装", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }

            _installing = true;
            _bar.Value = 0;
            _progressPct.Text = "0%";
            _progressText.Text = "准备安装…";
            ShowStep(4);
            _next.Enabled = false;
            _back.Enabled = false;
            _cancel.Enabled = false;

            try
            {
                await Task.Run(() => _pack.ExtractTo(dir, (p, f) =>
                {
                    if (IsDisposed) return;
                    try
                    {
                        BeginInvoke(new Action(() =>
                        {
                            _bar.Value = Math.Min(100, p);
                            _progressPct.Text = Math.Min(100, p) + "%";
                            _progressText.Text = f.Length > 44 ? f.Substring(0, 44) : f;
                        }));
                    }
                    catch { }
                }));

                string exe = Path.Combine(dir, _pack.Exe);
                if (!File.Exists(exe)) throw new Exception("发布包里缺少主程序：" + _pack.Exe);

                _progressText.Text = "正在创建快捷方式与卸载入口 …";
                Shortcuts.Create(dir, exe, _pack.Name, _pack.Version,
                    _desktop.Checked, _startMenu.Checked);
                _bar.Value = 100;
                _progressPct.Text = "100%";

                _doneText.Text = dir + "\r\n\r\n" +
                                 "下载组件已随包分发，首次运行不需要联网。\r\n" +
                                 (_run.Checked ? "点击「完成」后将自动启动 MDV Tool。" : "点击「完成」退出安装程序。");
                _installing = false;
                ShowStep(5);
            }
            catch (Exception ex)
            {
                _installing = false;
                _progressText.Text = "失败：" + ex.Message;
                MessageBox.Show(this, ex.Message, "安装失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                ShowStep(3);
            }
        }

        private void FinishAndClose()
        {
            if (_run.Checked && !string.IsNullOrWhiteSpace(_dir.Box.Text))
            {
                string exe = Path.Combine(_dir.Box.Text.Trim(), _pack.Exe);
                if (File.Exists(exe))
                    Process.Start(new ProcessStartInfo(exe)
                    {
                        UseShellExecute = true,
                        WorkingDirectory = _dir.Box.Text.Trim(),
                    });
            }
            Close();
        }
    }

    internal static class Shortcuts
    {
        private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\MDVTool";

        public static void Create(string dir, string exe, string name, string version,
            bool desktop, bool startMenu)
        {
            string uninstaller = Path.Combine(dir, "MDVUninstall.exe");
            bool hasUninstaller = File.Exists(uninstaller);

            // 升级安装时清掉旧版留下的 uninstall.bat
            try { string oldBat = Path.Combine(dir, "uninstall.bat"); if (File.Exists(oldBat)) File.Delete(oldBat); } catch { }

            try
            {
                if (startMenu)
                {
                    string group = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.Programs), name);
                    Directory.CreateDirectory(group);
                    Make(Path.Combine(group, name + ".lnk"), exe);
                    if (hasUninstaller) Make(Path.Combine(group, "卸载 " + name + ".lnk"), uninstaller);
                }
                if (desktop)
                    Make(Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                        name + ".lnk"), exe);
            }
            catch { }

            // 卸载入口：即使不勾选开始菜单也注册，这样「设置 → 应用」里始终能卸载
            if (!hasUninstaller) return;
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(Key))
                {
                    k.SetValue("DisplayName", name);
                    k.SetValue("DisplayVersion", version);
                    k.SetValue("Publisher", "Mandydavi");
                    k.SetValue("InstallLocation", dir);
                    k.SetValue("DisplayIcon", exe);
                    k.SetValue("UninstallString", "\"" + uninstaller + "\"");
                    k.SetValue("QuietUninstallString", "\"" + uninstaller + "\" /quiet");
                    k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
                    k.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, DirSizeKb(dir)), RegistryValueKind.DWord);
                    k.SetValue("URLInfoAbout", "https://github.com/Mandydavi/MDVTool");
                    k.SetValue("NoModify", 1);
                    k.SetValue("NoRepair", 1);
                }
            }
            catch { }
        }

        private static long DirSizeKb(string dir)
        {
            try
            {
                long total = 0;
                foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    try { total += new FileInfo(f).Length; } catch { }
                }
                return total / 1024;
            }
            catch { return 0; }
        }

        private static void Make(string lnk, string target)
        {
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(t);
            object sc = t.InvokeMember("CreateShortcut",
                System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
            Type st = sc.GetType();
            st.InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty,
                null, sc, new object[] { target });
            st.InvokeMember("WorkingDirectory", System.Reflection.BindingFlags.SetProperty,
                null, sc, new object[] { Path.GetDirectoryName(target) });
            st.InvokeMember("IconLocation", System.Reflection.BindingFlags.SetProperty,
                null, sc, new object[] { target + ",0" });
            st.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, sc, null);
        }
    }
}
