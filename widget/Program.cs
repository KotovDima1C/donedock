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
            using var icon = IconBitmap();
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

        using var tray = new NotifyIcon { Icon = MakeIcon(), Text = "donedock — завершённые сессии", Visible = true };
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
    /// Значок трея — как на сайте: тёмно-коричневый кружок, приглушённая
    /// терракотовая галочка (те же цвета, что у строк виджета).
    /// </summary>
    static Icon MakeIcon()
    {
        using var bmp = IconBitmap();
        return Icon.FromHandle(bmp.GetHicon());
    }

    static Bitmap IconBitmap()
    {
        var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var b = new SolidBrush(Color.FromArgb(0x42, 0x32, 0x2D));
            g.FillEllipse(b, 0.5f, 0.5f, 31, 31);
            using var p = new Pen(Color.FromArgb(0xC4, 0x8C, 0x76), 2.9f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            // Галочка из значка сайта (viewBox 22), увеличенная до 32.
            const float k = 32f / 22f;
            g.DrawLines(p, [new PointF(6.2f * k, 11.4f * k), new PointF(9.7f * k, 14.9f * k), new PointF(16.1f * k, 7.9f * k)]);
        }
        return bmp;
    }
}
