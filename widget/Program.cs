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

    /// <summary>Значок трея: терракотовый кружок с галочкой.</summary>
    static Icon MakeIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var b = new SolidBrush(Color.FromArgb(217, 119, 87));
            g.FillEllipse(b, 1, 1, 30, 30);
            using var p = new Pen(Color.White, 3.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawLines(p, [new PointF(9, 16.5f), new PointF(14, 21.5f), new PointF(23, 11)]);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }
}
