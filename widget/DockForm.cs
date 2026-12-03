using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace DoneDock;

/// <summary>
/// Окно поверх всех в правом нижнем углу: одна тёмная панель «Сессии»,
/// внутри — строки сессий с отметкой (работает, ждёт ответа, ошибка, готово), новые сверху. Видно до 4 строк;
/// если их больше — список крутится колесом, а край, за которым ещё есть
/// строки, плавно растворяется. Рисуется целиком в ARGB-картинку и
/// отдаётся Windows через UpdateLayeredWindow — так углы и тень мягкие.
/// </summary>
public sealed class DockForm : Form
{
    const int MaxRows = 4;

    // Палитра: тёмная панель, строки чуть светлее, акцент — терракота Claude.
    static readonly Color PanelBg = Color.FromArgb(252, 26, 27, 30);
    static readonly Color PanelBorder = Color.FromArgb(255, 54, 55, 60);
    static readonly Color RowBg = Color.FromArgb(255, 36, 37, 41);
    static readonly Color RowHover = Color.FromArgb(255, 47, 48, 53);
    static readonly Color TitleColor = Color.FromArgb(255, 238, 238, 238);
    static readonly Color SubColor = Color.FromArgb(255, 145, 149, 156);
    // Значок «готово» — приглушённая терракота: фокус на названии сессии, не на галочке.
    static readonly Color DotBg = Color.FromArgb(255, 66, 50, 45);
    static readonly Color DotCheck = Color.FromArgb(255, 196, 140, 118);
    static readonly Color CloseHover = Color.FromArgb(255, 225, 225, 225);
    // Точки отметок — приглушённые, под тёмную панель.
    static readonly Color MarkWorking = Color.FromArgb(255, 158, 162, 170);
    static readonly Color MarkWaiting = Color.FromArgb(255, 214, 180, 96);
    static readonly Color MarkFailed = Color.FromArgb(255, 206, 108, 98);

    // Пульс серой точки: один вдох-выдох за 2,8 с, от 25 % яркости до полной.
    const int PulseMs = 2800;
    const float PulseMin = 0.25f;
    /// <summary>Кадры пульса — работает, только пока видна хоть одна работающая сессия.</summary>
    readonly System.Windows.Forms.Timer _pulse = new() { Interval = 80 };
    /// <summary>Последний нарисованный кадр — без серых точек.</summary>
    Bitmap? _frame;
    /// <summary>Где на кадре серые точки и насколько растворены (край прокрутки).</summary>
    readonly List<(RectangleF Dot, float Fade)> _pulseDots = new();
    List<RectangleF>? _collectDots; // пока рисуется кадр: точки в координатах списка

    readonly Store _store = new();
    readonly System.Windows.Forms.Timer _poll = new() { Interval = 1500 };
    readonly System.Windows.Forms.Timer _tick = new() { Interval = 30_000 };
    List<LiveEntry> _entries = new(); // новые первыми
    bool _isHiddenByUser;
    HashSet<string> _seenWhenHidden = new(); // что было в списке, когда нажали «скрыть»
    int _scroll; // сдвиг списка в пикселях

    /// <summary>Что где нарисовано — для кликов и наведения.</summary>
    readonly List<(Rectangle Row, Rectangle Close, LiveEntry Entry)> _hits = new();
    Rectangle _clearBtn, _hideBtn, _opacityBtn, _viewport;
    string? _hover; // id строки, "close:id", "clear", "hide", "opacity" или "slider"

    // Прозрачность всего виджета: кнопка ◐ в шапке открывает над панелью
    // вертикальный ползунок, как у громкости. Значение хранится между запусками.
    const int MinOpacity = 20;
    int _opacity = Settings.LoadOpacity(); // 20..100 %
    bool _sliderOpen, _dragging;
    Rectangle _sliderBox, _sliderTrack;
    readonly System.Windows.Forms.Timer _sliderClose = new() { Interval = 1200 };

    // Подсказка над кнопкой ◐ — появляется, если задержать на ней мышь.
    const string OpacityTip = "Прозрачность виджета";
    bool _tipShown;
    readonly System.Windows.Forms.Timer _tipDelay = new() { Interval = 450 };

    /// <summary>Пользователь скрыл или виджет сам показался снова.</summary>
    public event EventHandler? HiddenChanged;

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
        // Раз в 30 с — перечитать целиком: обновить «N мин назад» и убрать «работает»,
        // если мод перестал писать (Claude закрыт).
        _tick.Tick += (_, _) => Refresh(true);
        _pulse.Tick += (_, _) => Present();
        _poll.Start();
        _tick.Start();
        // Мышь ушла с виджета — ползунок через секунду сворачивается.
        _tipDelay.Tick += (_, _) => { _tipDelay.Stop(); if (_hover == "opacity" && !_sliderOpen) { _tipShown = true; Redraw(); } };
        _sliderClose.Tick += (_, _) => { _sliderClose.Stop(); if (_sliderOpen && !_dragging) { _sliderOpen = false; Redraw(); } };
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

    /// <summary>
    /// Скрыт кнопкой «скрыть» или из трея. Сам снимается, как только
    /// закончит работу ещё одна сессия.
    /// </summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool IsHiddenByUser
    {
        get => _isHiddenByUser;
        set
        {
            if (_isHiddenByUser == value) return;
            _isHiddenByUser = value;
            if (value) _seenWhenHidden = _entries.Select(Key).ToHashSet();
            _hover = null;
            Redraw();
            HiddenChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    static string Key(LiveEntry e) => e.Id + "@" + e.State + "@" + e.SinceRaw;

    /// <summary>Отметки, которые ещё «живые»: клик по строке их не гасит.</summary>
    static bool IsOngoing(LiveEntry e) => e.State is LiveState.Working or LiveState.NeedsInput;

    /// <summary>--snapshot файл.png: нарисовать один раз в файл и выйти (для проверки вида).</summary>
    public static string? SnapshotPath;
    /// <summary>Для снимка: какую строку показать «под мышью» и насколько прокрутить.</summary>
    public static int SnapshotHoverRow = -1, SnapshotScroll;
    /// <summary>Для снимка: открыть ползунок прозрачности.</summary>
    public static bool SnapshotSlider, SnapshotTip;

    public void Refresh(bool force)
    {
        if (!force && !_store.HasChanged()) return;
        _entries = _store.Load().OrderByDescending(x => x.Since).ToList();
        if (SnapshotPath != null)
        {
            _scroll = Px(SnapshotScroll);
            if (SnapshotHoverRow >= 0 && SnapshotHoverRow < _entries.Count) _hover = _entries[SnapshotHoverRow].Id;
            _sliderOpen = SnapshotSlider;
            if (SnapshotTip) { _hover = "opacity"; _tipShown = true; }
        }
        // Пока скрыт — показаться снова, если сессия закончила, упала или ждёт ответа.
        // Начала работать — не повод: иначе виджет выскакивал бы на каждый твой ответ.
        if (_isHiddenByUser && _entries.Any(e => e.State != LiveState.Working && !_seenWhenHidden.Contains(Key(e))))
        {
            _isHiddenByUser = false;
            _scroll = 0; // новая — сверху, её и показать
            HiddenChanged?.Invoke(this, EventArgs.Empty);
        }
        Redraw();
    }

    /// <summary>«Очистить»: убрать закончившие и упавшие. Работающие и ждущие ответа остаются.</summary>
    public void DismissAll()
    {
        _store.Dismiss(_entries.Where(e => !IsOngoing(e)));
        Refresh(true);
    }

    // ---------- Отрисовка ----------

    void Redraw()
    {
        if (!IsHandleCreated) return;
        if (_entries.Count == 0 || _isHiddenByUser)
        {
            _pulse.Stop();
            if (Visible) Hide();
            return;
        }
        if (SnapshotPath == null) _pulse.Enabled = _entries.Any(e => e.State == LiveState.Working);

        int shadow = Px(16);               // поле под тень вокруг панели
        int width = Px(340);               // ширина панели
        int inset = Px(8);                 // отступ строк от края панели
        int headerH = Px(42);
        int rowH = Px(56), gap = Px(6);
        int n = _entries.Count;
        int visible = Math.Min(n, MaxRows);
        int viewH = visible * rowH + (visible - 1) * gap;
        int contentH = n * rowH + (n - 1) * gap;
        int maxScroll = Math.Max(0, contentH - viewH);
        _scroll = Math.Clamp(_scroll, 0, maxScroll);
        int panelH = headerH + viewH + inset;
        int sliderH = Px(150), sliderW = Px(44);
        int tipH = Px(28);
        bool tip = _tipShown && !_sliderOpen;
        int above = _sliderOpen ? sliderH + Px(6) : tip ? tipH + Px(6) : 0; // место над панелью под ползунок или подсказку

        var bmp = new Bitmap(width + shadow * 2, above + panelH + shadow * 2, PixelFormat.Format32bppArgb);
        _pulseDots.Clear();
        _collectDots = new();
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);
            _hits.Clear();

            var panel = new Rectangle(shadow, shadow + above, width, panelH);
            DrawShadow(g, panel, Px(14), shadow);
            using (var path = Round(panel, Px(14)))
            {
                using var b = new SolidBrush(PanelBg);
                g.FillPath(b, path);
                using var p = new Pen(PanelBorder, 1);
                g.DrawPath(p, path);
            }

            DrawHeader(g, panel, headerH, n);

            // Список: рисуем в отдельную картинку, чтобы растворить края.
            _viewport = new Rectangle(panel.X + inset, panel.Y + headerH, width - inset * 2, viewH);
            bool hasScroll = maxScroll > 0;
            int rowW = _viewport.Width - (hasScroll ? Px(8) : 0); // справа место под полоску прокрутки
            using (var list = new Bitmap(_viewport.Width, _viewport.Height, PixelFormat.Format32bppArgb))
            {
                using (var lg = Graphics.FromImage(list))
                {
                    lg.SmoothingMode = SmoothingMode.AntiAlias;
                    lg.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    lg.Clear(Color.Transparent);
                    var now = DateTimeOffset.Now;
                    for (int i = 0; i < n; i++)
                    {
                        int y = i * (rowH + gap) - _scroll;
                        if (y + rowH <= 0 || y >= viewH) continue;
                        var row = new Rectangle(0, y, rowW, rowH);
                        var close = DrawRow(lg, row, _entries[i], now);
                        // В координатах окна и только видимая часть.
                        var rowOnScreen = Rectangle.Intersect(Offset(row), _viewport);
                        _hits.Add((rowOnScreen, Offset(close), _entries[i]));
                    }
                }
                int fadeTop = 0, fadeBottom = 0;
                if (hasScroll)
                {
                    int fade = (int)(rowH * 0.85);
                    fadeTop = _scroll > 0 ? Math.Min(fade, _scroll + Px(12)) : 0;
                    fadeBottom = _scroll < maxScroll ? Math.Min(fade, maxScroll - _scroll + Px(12)) : 0;
                    FadeEdges(list, fadeTop, fadeBottom);
                }
                g.DrawImageUnscaled(list, _viewport.X, _viewport.Y);

                // Серые точки рисуются поверх готового кадра (Present) — так на каждый
                // кадр пульса не надо заново рисовать всё окно.
                foreach (var d in _collectDots)
                {
                    float cy = d.Y + d.Height / 2;
                    if (cy < 0 || cy >= viewH) continue;
                    var at = d;
                    at.Offset(_viewport.Location);
                    _pulseDots.Add((at, FadeAt((int)cy, viewH, fadeTop, fadeBottom)));
                }
                _collectDots = null;
            }

            if (hasScroll) DrawScrollbar(g, viewH, contentH, maxScroll);

            if (_sliderOpen)
            {
                int cx = _opacityBtn.X + _opacityBtn.Width / 2;
                _sliderBox = new Rectangle(cx - sliderW / 2, shadow, sliderW, sliderH);
                DrawSlider(g, _sliderBox);
            }
            else _sliderBox = _sliderTrack = Rectangle.Empty;

            if (tip) DrawTip(g, OpacityTip, _opacityBtn.X + _opacityBtn.Width / 2, shadow, tipH, panel.Right);
        }

        _frame?.Dispose();
        _frame = bmp;
        Present();
    }

    /// <summary>Показать готовый кадр, дорисовав на нём серые точки в текущей фазе пульса.</summary>
    void Present()
    {
        if (_frame == null) return;
        using var bmp = new Bitmap(_frame);
        if (_pulseDots.Count > 0)
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float level = PulseMin + (1 - PulseMin) * PulseLevel();
                foreach (var (dot, k) in _pulseDots)
                {
                    using var b = new SolidBrush(Color.FromArgb((int)(255 * level * k), MarkWorking));
                    g.FillEllipse(b, dot);
                }
            }

        if (SnapshotPath != null) { bmp.Save(SnapshotPath); Application.Exit(); return; }

        var area = Screen.PrimaryScreen?.WorkingArea ?? Screen.FromPoint(Cursor.Position).WorkingArea;
        var pos = new Point(area.Right - bmp.Width, area.Bottom - bmp.Height);
        if (!Visible) Show();
        Native.Apply(this, bmp, pos, (byte)Math.Round(_opacity * 2.55));
    }

    /// <summary>Подсказка-плашка, по центру над x (но не дальше правого края панели).</summary>
    void DrawTip(Graphics g, string text, int x, int top, int h, int maxRight)
    {
        using var font = F("Segoe UI", 8.5f);
        var size = g.MeasureString(text, font);
        int w = (int)size.Width + Px(18);
        int left = Math.Min(x - w / 2, maxRight - w);
        var box = new Rectangle(left, top, w, h);
        DrawShadow(g, box, Px(8), Px(10));
        using (var path = Round(box, Px(8)))
        {
            using var b = new SolidBrush(Color.FromArgb(255, 44, 45, 50));
            g.FillPath(b, path);
            using var p = new Pen(PanelBorder, 1);
            g.DrawPath(p, path);
        }
        using (var b = new SolidBrush(TitleColor))
            g.DrawString(text, font, b, box.X + (w - size.Width) / 2, box.Y + (h - size.Height) / 2);
    }

    /// <summary>Всплывающий вертикальный ползунок прозрачности.</summary>
    void DrawSlider(Graphics g, Rectangle box)
    {
        DrawShadow(g, box, Px(12), Px(12));
        using (var path = Round(box, Px(12)))
        {
            using var b = new SolidBrush(PanelBg);
            g.FillPath(b, path);
            using var p = new Pen(PanelBorder, 1);
            g.DrawPath(p, path);
        }

        using var font = F("Segoe UI Semibold", 8f);
        var label = _opacity + "%";
        var ls = g.MeasureString(label, font);
        using (var b = new SolidBrush(TitleColor))
            g.DrawString(label, font, b, box.X + (box.Width - ls.Width) / 2, box.Y + Px(8));

        int cx = box.X + box.Width / 2;
        int top = box.Y + Px(34), bottom = box.Bottom - Px(16);
        _sliderTrack = new Rectangle(cx - Px(4), top, Px(8), bottom - top);
        float t = (_opacity - MinOpacity) / (float)(100 - MinOpacity);
        float knobY = bottom - t * (bottom - top);

        using (var p = new Pen(Color.FromArgb(255, 58, 60, 66), Px(4)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawLine(p, cx, top, cx, bottom);
        using (var p = new Pen(Color.FromArgb(255, 200, 202, 208), Px(4)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawLine(p, cx, knobY, cx, bottom);
        float kr = Px(_dragging || _hover == "slider" ? 8 : 7);
        using (var b = new SolidBrush(Color.FromArgb(255, 238, 238, 238)))
            g.FillEllipse(b, cx - kr, knobY - kr, kr * 2, kr * 2);
    }

    void SetOpacityFromY(int y)
    {
        float t = (_sliderTrack.Bottom - y) / (float)Math.Max(1, _sliderTrack.Height);
        SetOpacity((int)Math.Round(MinOpacity + Math.Clamp(t, 0, 1) * (100 - MinOpacity)));
    }

    void SetOpacity(int value)
    {
        value = Math.Clamp(value, MinOpacity, 100);
        if (value == _opacity) return;
        _opacity = value;
        Redraw();
    }

    Rectangle Offset(Rectangle r) { r.Offset(_viewport.Location); return r; }

    void DrawHeader(Graphics g, Rectangle panel, int headerH, int n)
    {
        using var headFont = F("Segoe UI Semibold", 10.5f);
        using var linkFont = F("Segoe UI", 9f);

        int x = panel.X + Px(16);
        int cy = panel.Y + headerH / 2;
        const string head = "Сессии";
        var headSize = g.MeasureString(head, headFont);
        using (var b = new SolidBrush(TitleColor))
            g.DrawString(head, headFont, b, x, cy - headSize.Height / 2);

        // Число — просто текстом, приглушённо.
        using (var b = new SolidBrush(SubColor))
            g.DrawString(n.ToString(), headFont, b, x + headSize.Width, cy - headSize.Height / 2);

        // Справа: прозрачность, «очистить» и «скрыть».
        float right = panel.Right - Px(12);
        _hideBtn = LinkButton(g, "скрыть", linkFont, ref right, cy, _hover == "hide", filled: true);
        right -= Px(4);
        _clearBtn = LinkButton(g, "очистить", linkFont, ref right, cy, _hover == "clear");
        right -= Px(2);
        _opacityBtn = OpacityButton(g, ref right, cy);

        // Тонкая линия под шапкой.
        using var line = new Pen(Color.FromArgb(255, 42, 43, 47), 1);
        g.DrawLine(line, panel.X + Px(12), panel.Y + headerH - Px(6), panel.Right - Px(12), panel.Y + headerH - Px(6));
    }

    /// <summary>Текстовая кнопка, прижатая правым краем к right; right сдвигается влево.</summary>
    /// filled — кнопка с фоном и рамкой (главное действие), иначе — тихая ссылка.
    Rectangle LinkButton(Graphics g, string text, Font font, ref float right, int cy, bool hover, bool filled = false)
    {
        var size = g.MeasureString(text, font);
        float padX = filled ? Px(22) : Px(12);
        var r = new RectangleF(right - size.Width - padX, cy - Px(13), size.Width + padX, Px(26));
        if (filled || hover)
        {
            using var path = Round(r, Px(7));
            var bg = filled ? (hover ? Color.FromArgb(255, 70, 72, 78) : Color.FromArgb(255, 54, 56, 61))
                            : Color.FromArgb(255, 44, 45, 50);
            using var b = new SolidBrush(bg);
            g.FillPath(b, path);
            if (filled)
            {
                using var p = new Pen(Color.FromArgb(255, 78, 80, 86), 1);
                g.DrawPath(p, path);
            }
        }
        using (var b = new SolidBrush(filled || hover ? TitleColor : SubColor))
            g.DrawString(text, font, b, r.X + (r.Width - size.Width) / 2, cy - size.Height / 2);
        right = r.X;
        return Rectangle.Round(r);
    }

    /// <summary>Кнопка ◐ — открыть ползунок прозрачности.</summary>
    Rectangle OpacityButton(Graphics g, ref float right, int cy)
    {
        int sz = Px(26);
        var r = new Rectangle((int)right - sz, cy - sz / 2, sz, sz);
        bool active = _sliderOpen || _hover == "opacity";
        if (active)
        {
            using var path = Round(r, Px(7));
            using var b = new SolidBrush(Color.FromArgb(255, 44, 45, 50));
            g.FillPath(b, path);
        }
        var color = active ? TitleColor : SubColor;
        int d = Px(13);
        var c = new RectangleF(r.X + (sz - d) / 2f, r.Y + (sz - d) / 2f, d, d);
        using (var b = new SolidBrush(color)) g.FillPie(b, c.X, c.Y, c.Width, c.Height, 90, 180);
        using (var p = new Pen(color, Px(1.4f))) g.DrawEllipse(p, c);
        right = r.X;
        return r;
    }

    /// <summary>Строка списка; возвращает место крестика.</summary>
    Rectangle DrawRow(Graphics g, Rectangle row, LiveEntry entry, DateTimeOffset now)
    {
        bool hover = _hover == entry.Id || _hover == "close:" + entry.Id;
        using (var path = Round(row, Px(10)))
        using (var b = new SolidBrush(hover ? RowHover : RowBg))
            g.FillPath(b, path);

        // Значок отметки слева; место под него одно на все отметки — названия стоят ровно.
        int r = Px(22);
        var dot = new Rectangle(row.X + Px(12), row.Y + (row.Height - r) / 2, r, r);
        DrawMark(g, dot, entry.State);

        using var titleFont = F("Segoe UI Semibold", 10f);
        using var subFont = F("Segoe UI", 8.5f);
        int tx = dot.Right + Px(12);
        var close = new Rectangle(row.Right - Px(32), row.Y + (row.Height - Px(24)) / 2, Px(24), Px(24));
        var textW = (hover ? close.X : row.Right - Px(8)) - tx - Px(4);
        using var fmt = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter };
        using (var b = new SolidBrush(TitleColor))
            g.DrawString(entry.Title, titleFont, b, new RectangleF(tx, row.Y + Px(9), textW, Px(20)), fmt);
        using (var b = new SolidBrush(SubColor))
            g.DrawString(Status(entry, now), subFont, b, new RectangleF(tx, row.Y + Px(30), textW, Px(18)), fmt);

        // Крестик — только при наведении на строку.
        if (hover)
        {
            bool onClose = _hover == "close:" + entry.Id;
            if (onClose)
                using (var b = new SolidBrush(Color.FromArgb(50, 255, 255, 255))) g.FillEllipse(b, close);
            using var p = new Pen(onClose ? CloseHover : SubColor, Px(1.5f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            float c = Px(7), cx = close.X + close.Width / 2f, cy = close.Y + close.Height / 2f;
            g.DrawLine(p, cx - c / 2, cy - c / 2, cx + c / 2, cy + c / 2);
            g.DrawLine(p, cx + c / 2, cy - c / 2, cx - c / 2, cy + c / 2);
        }
        return close;
    }

    /// <summary>
    /// «Готово» — значок donedock (кружок с галочкой). Остальное — маленькая точка:
    /// серая медленно «дышит», пока сессия работает; жёлтая — ждёт ответа; красная — ошибка.
    /// </summary>
    void DrawMark(Graphics g, Rectangle slot, LiveState state)
    {
        if (state == LiveState.Unread)
        {
            int r = slot.Width;
            using (var b = new SolidBrush(DotBg)) g.FillEllipse(b, slot);
            using var p = new Pen(DotCheck, Px(1.8f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawLines(p, new[]
            {
                new PointF(slot.X + r * 0.28f, slot.Y + r * 0.52f),
                new PointF(slot.X + r * 0.44f, slot.Y + r * 0.68f),
                new PointF(slot.X + r * 0.73f, slot.Y + r * 0.36f),
            });
            return;
        }

        var color = state switch
        {
            LiveState.NeedsInput => MarkWaiting,
            LiveState.Failed => MarkFailed,
            _ => MarkWorking,
        };
        float cx = slot.X + slot.Width / 2f, cy = slot.Y + slot.Height / 2f;
        float d = Px(8);
        var rect = new RectangleF(cx - d / 2, cy - d / 2, d, d);
        if (state == LiveState.Working)
        {
            // Серую точку рисует Present поверх кадра — в фазе пульса.
            _collectDots?.Add(rect);
            return;
        }
        // Мягкий ореол, чтобы маленькая цветная точка не терялась.
        float h = Px(16);
        using (var halo = new SolidBrush(Color.FromArgb(38, color)))
            g.FillEllipse(halo, cx - h / 2, cy - h / 2, h, h);
        using var b2 = new SolidBrush(color);
        g.FillEllipse(b2, rect);
    }

    /// <summary>0..1 — косинус: плавно разгорается и плавно гаснет, без рывков на краях.</summary>
    static float PulseLevel()
    {
        double t = Environment.TickCount64 % PulseMs / (double)PulseMs;
        return (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * t));
    }

    static string Status(LiveEntry e, DateTimeOffset now) => e.State switch
    {
        LiveState.Working => (now - e.Since).TotalMinutes < 1 ? "работает" : "работает " + Span(e.Since, now),
        LiveState.NeedsInput => "ждёт ответа " + Span(e.Since, now),
        LiveState.Failed => "ошибка " + Ago(e.Since, now),
        _ => "закончила " + Ago(e.Since, now),
    };

    /// <summary>Сколько длится: «3 мин», «1 ч 20 мин».</summary>
    static string Span(DateTimeOffset from, DateTimeOffset now)
    {
        var min = (int)Math.Max(0, (now - from).TotalMinutes);
        if (min < 1) return "меньше минуты";
        if (min < 60) return $"{min} мин";
        var h = min / 60;
        if (h < 24) return min % 60 == 0 ? $"{h} ч" : $"{h} ч {min % 60} мин";
        return $"{h / 24} дн";
    }

    void DrawScrollbar(Graphics g, int viewH, int contentH, int maxScroll)
    {
        float trackX = _viewport.Right - Px(3);
        float thumbH = Math.Max(Px(24), viewH * (float)viewH / contentH);
        float thumbY = _viewport.Y + (viewH - thumbH) * _scroll / maxScroll;
        using var p = new Pen(Color.FromArgb(_hover != null ? 110 : 70, 255, 255, 255), Px(3)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(p, trackX, thumbY + Px(2), trackX, thumbY + thumbH - Px(2));
    }

    /// <summary>
    /// Растворить край списка: сверху/снизу прозрачность плавно растёт до нуля —
    /// видно, что за краем есть ещё строки.
    /// </summary>
    static void FadeEdges(Bitmap bmp, int top, int bottom)
    {
        if (top <= 0 && bottom <= 0) return;
        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        var data = bmp.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            var buf = new byte[data.Stride * data.Height];
            Marshal.Copy(data.Scan0, buf, 0, buf.Length);
            for (int y = 0; y < bmp.Height; y++)
            {
                float k = FadeAt(y, bmp.Height, top, bottom);
                if (k >= 1f) continue;
                int line = y * data.Stride;
                for (int x = 0; x < bmp.Width; x++)
                {
                    int a = line + x * 4 + 3;
                    buf[a] = (byte)(buf[a] * k);
                }
            }
            Marshal.Copy(buf, 0, data.Scan0, buf.Length);
        }
        finally { bmp.UnlockBits(data); }
    }

    /// <summary>Во сколько раз растворена строка y списка высотой height (1 — не растворена).</summary>
    static float FadeAt(int y, int height, int top, int bottom)
    {
        float k = 1f;
        if (top > 0 && y < top) k = Math.Min(k, Ease((y + 0.5f) / top));
        int fromBottom = height - 1 - y;
        if (bottom > 0 && fromBottom < bottom) k = Math.Min(k, Ease((fromBottom + 0.5f) / bottom));
        return k;
    }

    /// <summary>Мягкая кривая: верх строки читается, к краю — в ноль.</summary>
    static float Ease(float t) => t * t * (3 - 2 * t);

    void DrawShadow(Graphics g, Rectangle r, int radius, int size)
    {
        int steps = Math.Max(6, size - Px(4));
        for (int i = steps; i >= 1; i--)
        {
            var s = Rectangle.Inflate(r, i, i);
            s.Offset(0, Px(3));
            using var path = Round(s, radius + i);
            using var b = new SolidBrush(Color.FromArgb((int)(5 * (1 - i / (float)(steps + 1)) + 1), 0, 0, 0));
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

    string? HitTest(Point pt)
    {
        if (_sliderOpen && _sliderBox.Contains(pt)) return "slider";
        if (_opacityBtn.Contains(pt)) return "opacity";
        if (_hideBtn.Contains(pt)) return "hide";
        if (_clearBtn.Contains(pt)) return "clear";
        foreach (var (row, close, entry) in _hits)
            if (row.Contains(pt)) return close.Contains(pt) && _viewport.Contains(pt) ? "close:" + entry.Id : entry.Id;
        return null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _sliderClose.Stop();
        if (_dragging) { SetOpacityFromY(e.Y); return; }
        var hover = HitTest(e.Location);
        Cursor = hover == null ? Cursors.Default : Cursors.Hand;
        if (hover != _hover)
        {
            _hover = hover;
            _tipDelay.Stop();
            _tipShown = false;
            if (hover == "opacity" && !_sliderOpen) _tipDelay.Start();
            Redraw();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_sliderOpen) _sliderClose.Start();
        _tipDelay.Stop();
        _tipShown = false;
        if (_hover != null) { _hover = null; Redraw(); }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        // Колесо над ползунком или кнопкой ◐ — прозрачность по 5 %.
        var at = HitTest(e.Location);
        if (at == "slider" || at == "opacity")
        {
            SetOpacity(_opacity + 5 * Math.Sign(e.Delta));
            Settings.SaveOpacity(_opacity);
            return;
        }
        int step = Px(56 + 6) * e.Delta / 120 / 2; // полстроки за щелчок колеса
        int before = _scroll;
        _scroll -= step;
        Redraw(); // Redraw сам ограничит сдвиг
        if (_scroll != before) { _hover = HitTest(PointToClient(Cursor.Position)); Redraw(); }
    }

    // Колесо приходит окну под мышью, даже неактивному (Windows 10+).
    protected override void WndProc(ref Message m)
    {
        const int WM_MOUSEWHEEL = 0x020A;
        if (m.Msg == WM_MOUSEWHEEL)
        {
            int delta = (short)((long)m.WParam >> 16);
            var pt = PointToClient(Cursor.Position);
            OnMouseWheel(new MouseEventArgs(MouseButtons.None, 0, pt.X, pt.Y, delta));
            m.Result = IntPtr.Zero;
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || !_sliderOpen || !_sliderBox.Contains(e.Location)) return;
        _dragging = true;
        Capture = true;
        SetOpacityFromY(e.Y);
        Redraw();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        if (_dragging)
        {
            _dragging = false;
            Capture = false;
            Settings.SaveOpacity(_opacity);
            Redraw();
            return;
        }
        var hit = HitTest(e.Location);
        if (hit == "opacity") { _sliderOpen = !_sliderOpen; _tipShown = false; _tipDelay.Stop(); Redraw(); return; }
        if (hit == "slider") return;
        if (_sliderOpen) { _sliderOpen = false; Redraw(); } // клик мимо — свернуть ползунок
        if (hit == null) return;
        if (hit == "hide") { IsHiddenByUser = true; return; }
        if (hit == "clear") { DismissAll(); return; }

        var id = hit.StartsWith("close:") ? hit[6..] : hit;
        var entry = _entries.FirstOrDefault(x => x.Id == id);
        if (entry == null) return;
        // Крестик убирает любую строку (до смены отметки). Клик гасит только «готово» и «ошибку»:
        // работающая и ждущая ответа сессия остаётся, пока Claude не сменит отметку.
        if (hit.StartsWith("close:") || !IsOngoing(entry)) _store.Dismiss([entry]);
        if (!hit.StartsWith("close:") && entry.Link.Length > 0)
        {
            try { Process.Start(new ProcessStartInfo(entry.Link) { UseShellExecute = true }); }
            catch { /* ссылка не открылась — строку всё равно убрали */ }
        }
        _hover = null;
        Refresh(true);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _poll.Dispose(); _tick.Dispose(); _pulse.Dispose(); _frame?.Dispose(); _sliderClose.Dispose(); _tipDelay.Dispose(); }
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

    public static void Apply(Form form, Bitmap bmp, Point pos, byte alpha = 255)
    {
        IntPtr screenDc = GetDC(IntPtr.Zero), memDc = CreateCompatibleDC(screenDc);
        IntPtr hBmp = bmp.GetHbitmap(Color.FromArgb(0)), old = SelectObject(memDc, hBmp);
        try
        {
            var size = new SIZE { cx = bmp.Width, cy = bmp.Height };
            var src = new POINT();
            var dst = new POINT { x = pos.X, y = pos.Y };
            var blend = new BLENDFUNCTION { BlendOp = 0, SourceConstantAlpha = alpha, AlphaFormat = 1 };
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

/// <summary>Настройки виджета: %LOCALAPPDATA%\donedock\settings.json.</summary>
static class Settings
{
    static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "donedock", "settings.json");

    public static int LoadOpacity()
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(FilePath));
            return Math.Clamp(doc.RootElement.GetProperty("opacity").GetInt32(), 20, 100);
        }
        catch { return 100; }
    }

    public static void SaveOpacity(int value)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, System.Text.Json.JsonSerializer.Serialize(new { opacity = value }));
        }
        catch { /* не записалось — просто не запомним */ }
    }
}
