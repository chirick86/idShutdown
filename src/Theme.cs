// idShutdown — тема (светлая/тёмная + акцент Windows) и стилизованные контролы
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Media;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace IdShutdown
{
    public sealed class Palette
    {
        public bool Dark;
        public Color Warning;
        public Color Bg, Surface, SurfaceHover, SurfacePressed, Text, SubText, Border, Accent, AccentHover, OnAccent, AccentSoft, Header;
    }

    public static class Theme
    {
        public static Palette P = Read();
        public static event Action Changed;

        // ---------- масштаб (окна без AutoScale, размеры считаем сами) ----------
        static float _scale = -1;
        public static float Scale
        {
            get
            {
                if (_scale < 0)
                    using (var g = Graphics.FromHwnd(IntPtr.Zero)) _scale = g.DpiX / 96f;
                return _scale;
            }
        }
        public static int S(int px) => (int)Math.Round(px * Scale);

        // ---------- чтение системных настроек ----------
        public static Palette Read()
        {
            bool dark = false;
            try
            {
                object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
                dark = v is int && (int)v == 0;
            }
            catch { }
            string ov = Environment.GetEnvironmentVariable("IDSHUTDOWN_THEME"); // для тестов: dark / light
            if (ov == "dark") dark = true; else if (ov == "light") dark = false;
            Color accent = ReadAccent(dark);
            var p = new Palette { Dark = dark, Accent = accent };
            if (dark)
            {
                p.Bg = Color.FromArgb(32, 32, 32);
                p.Surface = Color.FromArgb(45, 45, 45);
                p.SurfaceHover = Color.FromArgb(55, 55, 55);
                p.SurfacePressed = Color.FromArgb(40, 40, 40);
                p.Text = Color.FromArgb(255, 255, 255);
                p.SubText = Color.FromArgb(160, 160, 160);
                p.Border = Color.FromArgb(70, 70, 70);
                p.Header = Color.FromArgb(38, 38, 38);
            }
            else
            {
                p.Bg = Color.FromArgb(243, 243, 243);
                p.Surface = Color.FromArgb(255, 255, 255);
                p.SurfaceHover = Color.FromArgb(246, 246, 246);
                p.SurfacePressed = Color.FromArgb(236, 236, 236);
                p.Text = Color.FromArgb(27, 27, 27);
                p.SubText = Color.FromArgb(96, 96, 96);
                p.Border = Color.FromArgb(205, 205, 205);
                p.Header = Color.FromArgb(249, 249, 249);
            }
            p.Warning = dark ? Color.FromArgb(252, 225, 0) : Color.FromArgb(157, 93, 0);
            p.AccentHover = Blend(accent, dark ? Color.Black : Color.White, 0.15f);
            p.AccentSoft = Blend(accent, p.Surface, dark ? 0.55f : 0.78f);
            p.OnAccent = Luma(accent) > 0.55 ? Color.Black : Color.White;
            return p;
        }

        /// Акцент Windows: палитра AccentPalette (как у системных контролов), иначе DWM AccentColor.
        static Color ReadAccent(bool dark)
        {
            try
            {
                var pal = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", "AccentPalette", null) as byte[];
                if (pal != null && pal.Length >= 32)
                {
                    int i = (dark ? 1 : 4) * 4; // тёмная тема — Light2, светлая — Dark1
                    return Color.FromArgb(pal[i], pal[i + 1], pal[i + 2]);
                }
                object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\DWM", "AccentColor", null);
                if (v is int)
                {
                    int abgr = (int)v;
                    return Color.FromArgb(abgr & 0xFF, (abgr >> 8) & 0xFF, (abgr >> 16) & 0xFF);
                }
            }
            catch { }
            return Color.FromArgb(0, 120, 212);
        }

        /// Проверка смены темы/акцента (вызывать из таймера). true — тема сменилась.
        public static bool Poll()
        {
            var n = Read();
            if (n.Dark == P.Dark && n.Accent == P.Accent) return false;
            P = n;
            Changed?.Invoke();
            return true;
        }

        public static Color Blend(Color a, Color b, float t) =>
            Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        static double Luma(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;

        public static GraphicsPath Round(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = rad * 2;
            if (d <= 0) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // ---------- WinAPI ----------
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr h, string app, string idList);
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

        public static void TitleBar(Form f)
        {
            if (!f.IsHandleCreated) return;
            int v = P.Dark ? 1 : 0;
            try { DwmSetWindowAttribute(f.Handle, 20, ref v, 4); } catch { }
        }

        public static void RoundCorners(Form f)
        {
            int v = 2; // DWMWCP_ROUND (Windows 11)
            try { DwmSetWindowAttribute(f.Handle, 33, ref v, 4); } catch { }
        }

        public static void RoundCornersSmall(IntPtr h)
        {
            int v = 3; // DWMWCP_ROUNDSMALL — как у системных меню Windows 11
            try { DwmSetWindowAttribute(h, 33, ref v, 4); } catch { }
        }

        public static void Native(Control c)
        {
            if (!c.IsHandleCreated) return;
            try
            {
                SetWindowTheme(c.Handle, P.Dark ? "DarkMode_Explorer" : "Explorer", null);
                if (c is ListView)
                {
                    IntPtr hdr = SendMessage(c.Handle, 0x101F /*LVM_GETHEADER*/, IntPtr.Zero, IntPtr.Zero);
                    if (hdr != IntPtr.Zero) SetWindowTheme(hdr, P.Dark ? "DarkMode_ItemsView" : "ItemsView", null);
                }
            }
            catch { }
        }

        /// Рекурсивно применяет палитру к дереву контролов.
        public static void Apply(Control c)
        {
            if (c is Form) { c.BackColor = P.Bg; c.ForeColor = P.Text; TitleBar((Form)c); }
            if (c is IThemed) ((IThemed)c).ApplyTheme();
            else if (c is HintLabel) c.ForeColor = P.SubText;
            else if (c is LinkLabel)
            {
                var l = (LinkLabel)c;
                l.LinkColor = l.ActiveLinkColor = l.VisitedLinkColor = P.Accent;
            }
            else if (c is ListView)
            {
                c.BackColor = P.Surface; c.ForeColor = P.Text; Native(c);
            }
            else if (c is ScrollableControl && ((ScrollableControl)c).AutoScroll) Native(c);
            foreach (Control ch in c.Controls) Apply(ch);
            c.Invalidate();
        }
    }

    public interface IThemed { void ApplyTheme(); }
    public class HintLabel : Label { }

    // ---------------- Кнопка ----------------
    public class TButton : Button, IThemed
    {
        public bool Accent;
        public Color? Fill;  // собственный цвет заливки (кнопка службы)
        bool _hover, _down;

        public TButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            Cursor = Cursors.Hand;
        }
        public void ApplyTheme() => Invalidate();

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }

        public override Size GetPreferredSize(Size proposed)
        {
            var t = TextRenderer.MeasureText(Text, Font);
            return new Size(t.Width + Theme.S(28), t.Height + Theme.S(12));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.P;
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : p.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color fill, border, text;
            if (Fill.HasValue)
            {
                fill = _down ? ControlPaint.Dark(Fill.Value, 0.05f) : _hover ? ControlPaint.Light(Fill.Value, 0.2f) : Fill.Value;
                border = fill; text = Color.White;
            }
            else if (Accent)
            {
                fill = _down ? p.Accent : _hover ? p.AccentHover : p.Accent;
                border = fill; text = p.OnAccent;
            }
            else
            {
                fill = _down ? p.SurfacePressed : _hover ? p.SurfaceHover : p.Surface;
                border = Focused && ShowFocusCues ? p.Accent : p.Border; text = p.Text;
            }
            if (!Enabled) { text = p.SubText; }
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = Theme.Round(r, Theme.S(Fill.HasValue ? 6 : 4)))
            using (var b = new SolidBrush(fill))
            using (var pen = new Pen(border))
            {
                g.FillPath(b, path);
                g.DrawPath(pen, path);
            }
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }
    }

    /// Кнопка-ссылка: только текст (цвет Warning), подчёркивание при наведении, работает с клавиатуры.
    public class WarnLink : Button, IThemed
    {
        bool _hover;
        public WarnLink()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            Cursor = Cursors.Hand;
        }
        public void ApplyTheme() => Invalidate();
        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent != null ? Parent.BackColor : Theme.P.Bg);
            using (var f = new Font(Font, (_hover || Focused && ShowFocusCues) ? FontStyle.Underline : FontStyle.Regular))
                TextRenderer.DrawText(e.Graphics, Text, f, ClientRectangle, Theme.P.Warning,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }
    }

    // ---------------- Чекбокс ----------------
    public class TCheckBox : CheckBox, IThemed
    {
        bool _hover;
        public TCheckBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
        }
        public void ApplyTheme() => Invalidate();
        int Box => (int)(Font.Height * 0.95);
        int Gap => Theme.S(7);

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnCheckedChanged(EventArgs e) { Invalidate(); base.OnCheckedChanged(e); }

        public override Size GetPreferredSize(Size proposed)
        {
            var t = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            return new Size(Box + Gap + t.Width + 2, Math.Max(t.Height, Box) + Theme.S(4));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.P;
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : p.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int box = Box;
            var r = new RectangleF(1, (Height - box) / 2f, box - 2, box - 2);
            using (var path = Theme.Round(r, box / 5f))
            {
                if (Checked)
                {
                    using (var b = new SolidBrush(_hover ? p.AccentHover : p.Accent)) g.FillPath(b, path);
                    using (var pen = new Pen(p.OnAccent, Math.Max(1.5f, box / 8f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                        g.DrawLines(pen, new[] {
                            new PointF(r.X + r.Width * 0.24f, r.Y + r.Height * 0.52f),
                            new PointF(r.X + r.Width * 0.43f, r.Y + r.Height * 0.71f),
                            new PointF(r.X + r.Width * 0.77f, r.Y + r.Height * 0.32f) });
                }
                else
                {
                    using (var b = new SolidBrush(_hover ? p.SurfaceHover : p.Surface)) g.FillPath(b, path);
                    using (var pen = new Pen(_hover ? p.Text : p.SubText)) g.DrawPath(pen, path);
                }
            }
            var tr = new Rectangle(box + Gap, 0, Width - box - Gap, Height);
            TextRenderer.DrawText(g, Text, Font, tr, Enabled ? p.Text : p.SubText,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }

    // ---------------- Скруглённая рамка вокруг поля ----------------
    public class RoundBox : Panel, IThemed
    {
        public readonly Control Inner;
        bool _focused;

        public RoundBox(Control inner, int padX, int padY)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Inner = inner;
            Padding = new Padding(padX, padY, padX, padY);
            inner.Dock = DockStyle.Fill;
            Controls.Add(inner);
            inner.GotFocus += (s, e) => { _focused = true; Invalidate(); };
            inner.LostFocus += (s, e) => { _focused = false; Invalidate(); };
            Click += (s, e) => inner.Focus();
        }

        public virtual void ApplyTheme()
        {
            BackColor = Theme.P.Surface;
            Inner.BackColor = Theme.P.Surface;
            Inner.ForeColor = Theme.P.Text;
            Theme.Native(Inner);
            Invalidate();
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.P;
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : p.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = Theme.Round(r, Theme.S(5)))
            using (var b = new SolidBrush(p.Surface))
            using (var pen = new Pen(_focused ? p.Accent : p.Border, _focused ? 1.5f : 1f))
            {
                g.FillPath(b, path);
                g.DrawPath(pen, path);
            }
        }
    }

    /// Однострочное текстовое поле в скруглённой рамке.
    public class TextField : RoundBox
    {
        public TextBox Box => (TextBox)Inner;
        public TextField() : base(new TextBox { BorderStyle = BorderStyle.None }, Theme.S(8), 0) { Recalc(); }

        protected virtual void Recalc()
        {
            int ih = Inner.PreferredSize.Height;
            Height = ih + Theme.S(12);
            Padding = new Padding(Theme.S(8), (Height - ih) / 2, Theme.S(8), 0);
        }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Recalc(); }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);
        public void SetCue(string text)
        {
            if (Inner.IsHandleCreated) SendMessage(Inner.Handle, 0x1501, (IntPtr)1, text);
            else Inner.HandleCreated += (s, e) => SendMessage(Inner.Handle, 0x1501, (IntPtr)1, text);
        }
    }

    /// Числовое поле без стрелок: цифры, колесо мыши и ↑/↓ меняют значение. Ширина — 5 символов.
    public class NumberBox : TextField
    {
        int _value, _min, _max;
        bool _setting;
        public event EventHandler ValueChanged;

        public NumberBox(int min, int max)
        {
            _min = min; _max = max; _value = min;
            Box.TextAlign = HorizontalAlignment.Center;
            Box.MaxLength = Math.Max(min.ToString().Length, max.ToString().Length);
            Box.Text = _value.ToString();
            Box.KeyPress += (s, e) => { if (!char.IsControl(e.KeyChar) && !char.IsDigit(e.KeyChar)) e.Handled = true; };
            Box.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Up) { Value = _value + 1; e.Handled = true; }
                else if (e.KeyCode == Keys.Down) { Value = _value - 1; e.Handled = true; }
            };
            Box.MouseWheel += (s, e) => Value = _value + (e.Delta > 0 ? 1 : -1);
            Box.TextChanged += (s, e) =>
            {
                if (_setting) return;
                int v;
                if (int.TryParse(Box.Text, out v) && v >= _min && v <= _max && v != _value)
                { _value = v; ValueChanged?.Invoke(this, EventArgs.Empty); }
            };
            Box.Leave += (s, e) => Value = ParseOr(_value);
        }

        int ParseOr(int def) { int v; return int.TryParse(Box.Text, out v) ? v : def; }

        public int Value
        {
            get { return _value; }
            set
            {
                int v = Math.Max(_min, Math.Min(_max, value));
                bool changed = v != _value;
                _value = v;
                _setting = true;
                if (Box.Text != v.ToString()) { Box.Text = v.ToString(); Box.SelectionStart = Box.Text.Length; }
                _setting = false;
                if (changed) ValueChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        protected override void Recalc()
        {
            base.Recalc();
            Width = TextRenderer.MeasureText("00000", Font).Width + Theme.S(16);
        }
    }

    /// Список с выделением цветом акцента.
    public class TListBox : ListBox
    {
        public TListBox()
        {
            DrawMode = DrawMode.OwnerDrawFixed;
            BorderStyle = BorderStyle.None;
            IntegralHeight = false;
        }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); ItemHeight = Font.Height + Theme.S(6); }
        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            var p = Theme.P;
            bool sel = (e.State & DrawItemState.Selected) != 0;
            using (var b = new SolidBrush(p.Surface)) e.Graphics.FillRectangle(b, e.Bounds);
            if (sel)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                var r = new RectangleF(e.Bounds.X + 2, e.Bounds.Y + 1, e.Bounds.Width - 4, e.Bounds.Height - 2);
                using (var path = Theme.Round(r, Theme.S(4)))
                using (var b = new SolidBrush(p.AccentSoft)) e.Graphics.FillPath(b, path);
            }
            var tr = new Rectangle(e.Bounds.X + Theme.S(8), e.Bounds.Y, e.Bounds.Width - Theme.S(10), e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font, tr, p.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }
    }

    /// ListView в Details с заголовками в цветах темы.
    public static class ListViewTheme
    {
        public static void Setup(ListView lv)
        {
            lv.OwnerDraw = true;
            lv.BorderStyle = BorderStyle.None;
            lv.DrawColumnHeader += (s, e) =>
            {
                var p = Theme.P;
                using (var b = new SolidBrush(p.Header)) e.Graphics.FillRectangle(b, e.Bounds);
                using (var pen = new Pen(p.Border))
                {
                    e.Graphics.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                    e.Graphics.DrawLine(pen, e.Bounds.Right - 1, e.Bounds.Top + 4, e.Bounds.Right - 1, e.Bounds.Bottom - 5);
                }
                var r = new Rectangle(e.Bounds.X + Theme.S(6), e.Bounds.Y, e.Bounds.Width - Theme.S(8), e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, e.Header.Text, lv.Font, r, p.SubText,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            };
            lv.DrawItem += (s, e) => e.DrawDefault = true;
            lv.DrawSubItem += (s, e) => e.DrawDefault = true;
            lv.HandleCreated += (s, e) => Theme.Native(lv);
        }
    }

    // ---------------- Меню (трей, контекстные) ----------------
    public class MenuColors : ProfessionalColorTable
    {
        Palette P => Theme.P;
        public override Color ToolStripDropDownBackground => P.Surface;
        public override Color ImageMarginGradientBegin => P.Surface;
        public override Color ImageMarginGradientMiddle => P.Surface;
        public override Color ImageMarginGradientEnd => P.Surface;
        public override Color MenuBorder => P.Border;
        public override Color MenuItemBorder => P.AccentSoft;
        public override Color MenuItemSelected => P.AccentSoft;
        public override Color MenuItemSelectedGradientBegin => P.AccentSoft;
        public override Color MenuItemSelectedGradientEnd => P.AccentSoft;
        public override Color MenuItemPressedGradientBegin => P.AccentSoft;
        public override Color MenuItemPressedGradientEnd => P.AccentSoft;
        public override Color SeparatorDark => P.Border;
        public override Color SeparatorLight => P.Surface;
        public override Color CheckBackground => P.Accent;
        public override Color CheckSelectedBackground => P.AccentHover;
        public override Color CheckPressedBackground => P.Accent;
    }

    /// Меню трея в стиле Windows 11: не залезает на панель задач (держится над ней с отступом),
    /// скруглённые углы. NotifyIcon показывает меню у курсора без ограничения рабочей областью —
    /// координаты поправляются до появления окна, поэтому без мерцания.
    public class TrayMenu : ContextMenuStrip
    {
        protected override void SetBoundsCore(int x, int y, int width, int height, BoundsSpecified specified)
        {
            if ((specified & BoundsSpecified.Location) != 0)
            {
                var wa = Screen.FromPoint(new Point(x + width / 2, y + height / 2)).WorkingArea;
                int gap = Theme.S(8);
                if (y + height > wa.Bottom - gap) y = wa.Bottom - height - gap;   // панель снизу
                if (y < wa.Top + gap) y = wa.Top + gap;                           // панель сверху
                if (x + width > wa.Right - gap) x = wa.Right - width - gap;       // панель справа
                if (x < wa.Left + gap) x = wa.Left + gap;                         // панель слева
            }
            base.SetBoundsCore(x, y, width, height, specified);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.RoundCornersSmall(Handle);
        }
    }

    public class MenuRenderer : ToolStripProfessionalRenderer
    {
        public MenuRenderer() : base(new MenuColors()) { RoundedEdges = false; }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            var p = Theme.P;
            e.TextColor = e.Item.Tag as string == "header" ? p.Text : e.Item.Enabled ? p.Text : p.SubText;
            if (e.Item.Tag as string == "muted") e.TextColor = p.SubText;
            if (e.Item.Tag as string == "warn") e.TextColor = p.Warning;
            base.OnRenderItemText(e);
        }
        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Theme.P.Text;
            base.OnRenderArrow(e);
        }
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var p = Theme.P;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(e.ImageRectangle.X, e.ImageRectangle.Y, e.ImageRectangle.Width, e.ImageRectangle.Height);
            using (var path = Theme.Round(r, r.Width / 5f))
            using (var b = new SolidBrush(p.Accent)) g.FillPath(b, path);
            using (var pen = new Pen(p.OnAccent, Math.Max(1.5f, r.Width / 8f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawLines(pen, new[] {
                    new PointF(r.X + r.Width * 0.24f, r.Y + r.Height * 0.52f),
                    new PointF(r.X + r.Width * 0.43f, r.Y + r.Height * 0.71f),
                    new PointF(r.X + r.Width * 0.77f, r.Y + r.Height * 0.32f) });
        }
    }

    // ---------------- Уведомление (всплывающее окно с отсчётом) ----------------
    public class NotifyForm : Form
    {
        readonly Label _text;
        readonly Timer _timer;
        readonly DateTime _deadline;
        readonly string _template;
        bool _expired;
        public event Action Expired;

        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 /*WS_EX_NOACTIVATE*/ | 0x00000080 /*WS_EX_TOOLWINDOW*/ | 0x00000008 /*WS_EX_TOPMOST*/;
                return cp;
            }
        }

        /// textTemplate: "{0}" заменяется оставшимися секундами.
        public NotifyForm(string title, string textTemplate, int seconds)
        {
            var p = Theme.P;
            _template = textTemplate;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = p.Surface;
            ForeColor = p.Text;
            Font = new Font("Segoe UI", 10f);
            int S(int v) => Theme.S(v);
            ClientSize = new Size(S(380), S(98));

            var pic = new PictureBox { Image = Icons.Draw(S(40), Icons.Alert), Size = new Size(S(40), S(40)), Location = new Point(S(18), S(18)), SizeMode = PictureBoxSizeMode.Zoom };
            var lt = new Label { Text = title, Font = new Font("Segoe UI Semibold", 11.5f), AutoSize = false, Location = new Point(S(72), S(14)), Size = new Size(S(296), S(26)), ForeColor = p.Text };
            _text = new Label { AutoSize = false, Location = new Point(S(72), S(42)), Size = new Size(S(296), S(46)), ForeColor = p.SubText };
            Controls.AddRange(new Control[] { pic, lt, _text });
            // Кнопок нет: любое движение мыши/клавиатуры само отменяет отсчёт и закрывает окно.
            // Клик по окну просто закрывает его (нужно для тестового уведомления).
            foreach (Control c in new Control[] { this, pic, lt, _text }) c.Click += (s, e) => Close();

            _deadline = DateTime.Now.AddSeconds(seconds);
            _timer = new Timer { Interval = 250 };
            _timer.Tick += (s, e) => UpdateText();
            UpdateText();
            _timer.Start();
            try { SystemSounds.Exclamation.Play(); } catch { }
        }

        public int SecondsLeft => Math.Max(0, (int)Math.Ceiling((_deadline - DateTime.Now).TotalSeconds));

        void UpdateText()
        {
            int left = SecondsLeft;
            _text.Text = string.Format(_template, left);
            if (left == 0 && !_expired) { _expired = true; Expired?.Invoke(); }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.RoundCorners(this);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            var wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - Theme.S(12), wa.Bottom - Height - Theme.S(12));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var b = new SolidBrush(Theme.P.Accent))
                e.Graphics.FillRectangle(b, 0, 0, Theme.S(4), Height);
            using (var pen = new Pen(Theme.P.Border))
                e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _timer.Stop();
            _timer.Dispose();
            base.OnFormClosed(e);
        }
    }
}
