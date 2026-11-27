using System.Drawing.Drawing2D;
using Microsoft.Win32;

namespace DoneDock;

static class Program
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunName = "donedock";

    [STAThread]
    static void Main(string[] args)
    {
        // --snapshot файл.png [строка-под-мышью] [прокрутка-px]
        // --icon файл.png: сохранить значок трея (для проверки вида).
        if (args.Length == 2 && args[0] == "--icon")
        {
            using var icon = IconBitmap(IsTaskbarDark() ? IconDark : IconLight);
            icon.Save(args[1]);
            return;
        }

        if (args.Length >= 2 && args[0] == "--snapshot")
        {
            ApplicationConfiguration.Initialize();
            DockForm.SnapshotPath = args[1];
            if (args.Length >= 3) DockForm.SnapshotHoverRow = int.Parse(args[2]);
            if (args.Length >= 4) DockForm.SnapshotScroll = int.Parse(args[3]);
            if (args.Length >= 5) { DockForm.SnapshotSlider = args[4] == "slider"; DockForm.SnapshotTip = args[4] == "tip"; }
            _ = new DockForm().Handle;
            Application.Run();
            return;
        }

        using var mutex = new Mutex(true, @"Local\donedock-widget", out var isFirst);
        if (!isFirst) return; // уже запущен

        ApplicationConfiguration.Initialize();

        var form = new DockForm();
        _ = form.Handle; // создать окно: дальше оно само покажется, когда будет что показать

        bool dark = IsTaskbarDark();
        using var tray = new NotifyIcon { Icon = MakeIcon(dark), Text = "donedock — завершённые сессии", Visible = true };
        // Сменили тему Windows — сменить и значок.
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category != UserPreferenceCategory.General || IsTaskbarDark() == dark) return;
            dark = !dark;
            var old = tray.Icon;
            tray.Icon = MakeIcon(dark);
            old?.Dispose();
        };
        var menu = new ContextMenuStrip();
        var hideItem = new ToolStripMenuItem("Скрыть виджет") { CheckOnClick = true };
        hideItem.CheckedChanged += (_, _) => form.IsHiddenByUser = hideItem.Checked;
        // «скрыть» на самом виджете и автопоказ при новой сессии — отразить в меню.
        form.HiddenChanged += (_, _) => hideItem.Checked = form.IsHiddenByUser;
        var clearItem = new ToolStripMenuItem("Отметить все просмотренными", null, (_, _) => form.DismissAll());
        var autoItem = new ToolStripMenuItem("Запускать вместе с Windows") { Checked = IsAutostart(), CheckOnClick = true };
        autoItem.CheckedChanged += (_, _) => SetAutostart(autoItem.Checked);
        menu.Items.AddRange([hideItem, clearItem, new ToolStripSeparator(), autoItem, new ToolStripSeparator(),
            new ToolStripMenuItem("Выход", null, (_, _) => Application.Exit())]);
        tray.ContextMenuStrip = menu;
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) hideItem.Checked = !hideItem.Checked; };

        Application.Run();
        tray.Visible = false;
    }

    static bool IsAutostart()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunName) is string;
    }

    static void SetAutostart(bool on)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true) ?? Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) key.SetValue(RunName, $"\"{Environment.ProcessPath}\"");
        else key.DeleteValue(RunName, throwOnMissingValue: false);
    }

    /// <summary>
    /// Значок трея — как на сайте. Светлая панель задач: тёмно-коричневый
    /// кружок и приглушённая терракотовая галочка. Тёмная: наоборот —
    /// терракотовый кружок и тёмная галочка, чтобы не терялся на чёрном.
    /// </summary>
    static Icon MakeIcon(bool dark)
    {
        using var bmp = IconBitmap(dark ? IconDark : IconLight);
        return Icon.FromHandle(bmp.GetHicon());
    }

    static readonly (Color Circle, Color Check) IconLight = (Color.FromArgb(0x42, 0x32, 0x2D), Color.FromArgb(0xC4, 0x8C, 0x76));
    static readonly (Color Circle, Color Check) IconDark = (Color.FromArgb(0xC9, 0x93, 0x7D), Color.FromArgb(0x2A, 0x1F, 0x1B));

    static Bitmap IconBitmap((Color Circle, Color Check) c)
    {
        var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var b = new SolidBrush(c.Circle);
            g.FillEllipse(b, 0.5f, 0.5f, 31, 31);
            using var p = new Pen(c.Check, 2.9f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            // Галочка из значка сайта (viewBox 22), увеличенная до 32.
            const float k = 32f / 22f;
            g.DrawLines(p, [new PointF(6.2f * k, 11.4f * k), new PointF(9.7f * k, 14.9f * k), new PointF(16.1f * k, 7.9f * k)]);
        }
        return bmp;
    }

    /// <summary>Панель задач тёмная? (Параметры → Персонализация → Цвета → режим Windows.)</summary>
    static bool IsTaskbarDark()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("SystemUsesLightTheme") is int light && light == 0;
    }
}
