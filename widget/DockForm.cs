using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace DoneDock;

/// <summary>
/// Прозрачное окно поверх всех: стопка карточек в правом нижнем углу,
/// новые снизу, список растёт вверх. Рисуется целиком в ARGB-картинку и
/// отдаётся Windows через UpdateLayeredWindow — так углы и тень мягкие.
/// </summary>
public sealed class DockForm : Form
{
    const int MaxCards = 6;

    // Палитра: тёмные карточки, акцент — терракота Claude.
    static readonly Color CardBg = Color.FromArgb(246, 32, 33, 36);
    static readonly Color CardHover = Color.FromArgb(250, 44, 45, 49);
    static readonly Color CardBorder = Color.FromArgb(255, 58, 59, 63);
    static readonly Color TitleColor = Color.FromArgb(255, 238, 238, 238);
    static readonly Color SubColor = Color.FromArgb(255, 150, 154, 160);
    static readonly Color Accent = Color.FromArgb(255, 217, 119, 87);
    static readonly Color CloseHover = Color.FromArgb(255, 220, 220, 220);

    readonly Store _store = new();
    readonly System.Windows.Forms.Timer _poll = new() { Interval = 1500 };
    readonly System.Windows.Forms.Timer _tick = new() { Interval = 30_000 };
    List<DoneEntry> _entries = new();
    bool _isHiddenByUser;

    /// <summary>Что где нарисовано — для кликов и наведения.</summary>
    readonly List<(Rectangle Card, Rectangle Close, DoneEntry Entry)> _hits = new();
    Rectangle _clearAll;
    string? _hover; // id карточки, "close:id" или "clear"

    float S => DeviceDpi / 96f;
    int Px(float v) => (int)Math.Round(v * S);

    public DockForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        Text = "donedock";

        _poll.Tick += (_, _) => Refresh(false);
        _tick.Tick += (_, _) => Redraw();
        _poll.Start();
        _tick.Start();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            const int WS_EX_LAYERED = 0x80000, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x8000000, WS_EX_TOPMOST = 0x8;
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Refresh(true);
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool IsHiddenByUser
    {
        get => _isHiddenByUser;
        set { _isHiddenByUser = value; Redraw(); }
    }

    public int Count => _entries.Count;

    /// <summary>--snapshot файл.png: нарисовать один раз в файл и выйти (для проверки вида).</summary>
    public static string? SnapshotPath;

    public void Refresh(bool force)
    {
        if (!force && !_store.HasChanged()) return;
        _entries = _store.Load();
        Redraw();
    }

    public void DismissAll()
    {
        _store.Dismiss(_entries);
        Refresh(true);
    }

    // ---------- Отрисовка ----------

    void Redraw()
    {
        if (!IsHandleCreated) return;
        if (_entries.Count == 0 || _isHiddenByUser)
        {
            if (Visible) Hide();
            return;
        }

        var shown = _entries.TakeLast(MaxCards).ToList();
        int width = Px(340), cardH = Px(58), gap = Px(8), pad = Px(14); // pad — место под тень
        int headerH = Px(28);
        int height = pad * 2 + headerH + shown.Count * cardH + (shown.Count - 1) * gap;

        using var bmp = new Bitmap(width + pad * 2, height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);
            _hits.Clear();

            using var titleFont = F("Segoe UI Semibold", 10f);
            using var subFont = F("Segoe UI", 8.5f);
            using var headFont = F("Segoe UI Semibold", 8.5f);

            // Заголовок-«таблетка»: Готово · N и «скрыть всё».
            var more = _entries.Count - shown.Count;
            var head = more > 0 ? $"Готово · {_entries.Count}  (ещё {more} выше)" : $"Готово · {_entries.Count}";
            var headSize = g.MeasureString(head, headFont);
            var clearText = "очистить";
            var clearSize = g.MeasureString(clearText, headFont);
            int hy = pad;
            var pill = new RectangleF(pad + width - headSize.Width - clearSize.Width - Px(30), hy, headSize.Width + clearSize.Width + Px(30), headerH - Px(6));
            using (var path = Round(pill, pill.Height / 2))
            {
                using var b = new SolidBrush(Color.FromArgb(235, 32, 33, 36));
                g.FillPath(b, path);
                using var p = new Pen(CardBorder, 1);
                g.DrawPath(p, path);
            }
            using (var b = new SolidBrush(TitleColor))
                g.DrawString(head, headFont, b, pill.X + Px(10), pill.Y + (pill.Height - headSize.Height) / 2);
            _clearAll = Rectangle.Round(new RectangleF(pill.Right - clearSize.Width - Px(10), pill.Y, clearSize.Width + Px(10), pill.Height));
            using (var b = new SolidBrush(_hover == "clear" ? Accent : SubColor))
                g.DrawString(clearText, headFont, b, _clearAll.X, pill.Y + (pill.Height - clearSize.Height) / 2);

            // Карточки: новые снизу.
            var now = DateTimeOffset.Now;
            int y = pad + headerH;
            foreach (var entry in shown)
            {
                var card = new Rectangle(pad, y, width, cardH);
                DrawShadow(g, card, Px(10));
                bool hover = _hover == entry.Id || _hover == "close:" + entry.Id;
                using (var path = Round(card, Px(10)))
                {
                    using var b = new SolidBrush(hover ? CardHover : CardBg);
                    g.FillPath(b, path);
                    using var p = new Pen(CardBorder, 1);
                    g.DrawPath(p, path);
                }

                // Значок «готово»: кружок с галочкой.
                int r = Px(22);
                var dot = new Rectangle(card.X + Px(14), card.Y + (cardH - r) / 2, r, r);
                using (var b = new SolidBrush(Accent)) g.FillEllipse(b, dot);
                using (var p = new Pen(Color.White, Px(2)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    g.DrawLines(p, new[]
                    {
                        new PointF(dot.X + r * 0.28f, dot.Y + r * 0.52f),
                        new PointF(dot.X + r * 0.44f, dot.Y + r * 0.68f),
                        new PointF(dot.X + r * 0.73f, dot.Y + r * 0.36f),
                    });

                // Текст.
                int tx = dot.Right + Px(12);
                var close = new Rectangle(card.Right - Px(30), card.Y + (cardH - Px(22)) / 2, Px(22), Px(22));
                var textW = close.X - tx - Px(6);
                using var fmt = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter };
                using (var b = new SolidBrush(TitleColor))
                    g.DrawString(entry.Title, titleFont, b, new RectangleF(tx, card.Y + Px(10), textW, Px(20)), fmt);
                using (var b = new SolidBrush(SubColor))
                    g.DrawString("закончила " + Ago(entry.FinishedAt, now), subFont, b, new RectangleF(tx, card.Y + Px(31), textW, Px(18)), fmt);

                // Крестик — только при наведении на карточку.
                if (hover)
                {
                    if (_hover == "close:" + entry.Id)
                        using (var b = new SolidBrush(Color.FromArgb(60, 255, 255, 255))) g.FillEllipse(b, close);
                    using var p = new Pen(_hover == "close:" + entry.Id ? CloseHover : SubColor, Px(1.5f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                    int c = Px(7);
                    var cx = close.X + close.Width / 2f; var cy = close.Y + close.Height / 2f;
                    g.DrawLine(p, cx - c / 2f, cy - c / 2f, cx + c / 2f, cy + c / 2f);
                    g.DrawLine(p, cx + c / 2f, cy - c / 2f, cx - c / 2f, cy + c / 2f);
                }

                _hits.Add((card, close, entry));
                y += cardH + gap;
            }
        }

        if (SnapshotPath != null) { bmp.Save(SnapshotPath); Application.Exit(); return; }

        var area = Screen.PrimaryScreen?.WorkingArea ?? Screen.FromPoint(Cursor.Position).WorkingArea;
        var pos = new Point(area.Right - bmp.Width - Px(6), area.Bottom - bmp.Height - Px(6));
        if (!Visible) { Show(); }
        Native.Apply(this, bmp, pos);
    }

    void DrawShadow(Graphics g, Rectangle card, int radius)
    {
        for (int i = 1; i <= 6; i++)
        {
            var r = Rectangle.Inflate(card, i, i);
            r.Offset(0, Px(2));
            using var path = Round(r, radius + i);
            using var b = new SolidBrush(Color.FromArgb(14 - i * 2, 0, 0, 0));
            g.FillPath(b, path);
        }
    }

    /// <summary>Шрифт в пикселях с учётом масштаба экрана.</summary>
    Font F(string name, float pt) => new(name, pt * 96f / 72f * S, FontStyle.Regular, GraphicsUnit.Pixel);

    static GraphicsPath Round(RectangleF r, float radius)
    {
        var d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    static string Ago(DateTimeOffset at, DateTimeOffset now)
    {
        var min = (int)Math.Max(0, (now - at).TotalMinutes);
        if (min < 1) return "только что";
        if (min < 60) return $"{min} мин назад";
        var h = min / 60;
        if (h < 24) return $"{h} ч назад";
        return $"{h / 24} дн назад";
    }

    // ---------- Мышь ----------

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        string? hover = null;
        if (_clearAll.Contains(e.Location)) hover = "clear";
        foreach (var (card, close, entry) in _hits)
            if (card.Contains(e.Location)) hover = close.Contains(e.Location) ? "close:" + entry.Id : entry.Id;
        Cursor = hover == null ? Cursors.Default : Cursors.Hand;
        if (hover != _hover) { _hover = hover; Redraw(); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover != null) { _hover = null; Redraw(); }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        if (_clearAll.Contains(e.Location)) { DismissAll(); return; }
        foreach (var (card, close, entry) in _hits)
        {
            if (!card.Contains(e.Location)) continue;
            _store.Dismiss([entry]);
            if (!close.Contains(e.Location) && entry.Link.Length > 0)
            {
                try { Process.Start(new ProcessStartInfo(entry.Link) { UseShellExecute = true }); }
                catch { /* ссылка не открылась — строку всё равно убрали */ }
            }
            _hover = null;
            Refresh(true);
            return;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _poll.Dispose(); _tick.Dispose(); }
        base.Dispose(disposing);
    }
}

static class Native
{
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int x, y; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
        IntPtr hdcSrc, ref POINT pprSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hDC);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr hObject);

    public static void Apply(Form form, Bitmap bmp, Point pos)
    {
        IntPtr screenDc = GetDC(IntPtr.Zero), memDc = CreateCompatibleDC(screenDc);
        IntPtr hBmp = bmp.GetHbitmap(Color.FromArgb(0)), old = SelectObject(memDc, hBmp);
        try
        {
            var size = new SIZE { cx = bmp.Width, cy = bmp.Height };
            var src = new POINT();
            var dst = new POINT { x = pos.X, y = pos.Y };
            var blend = new BLENDFUNCTION { BlendOp = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
            UpdateLayeredWindow(form.Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, 2);
        }
        finally
        {
            SelectObject(memDc, old);
            DeleteObject(hBmp);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }
}
