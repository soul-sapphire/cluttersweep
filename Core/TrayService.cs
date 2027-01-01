using System.Drawing;
using System.IO;
using WinForms = System.Windows.Forms;

namespace ClutterSweep.Core;

public sealed class TrayService : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly WinForms.ToolStripMenuItem _autoCleanMenuItem;
    private readonly Icon _trayIcon;

    public event Action? OpenRequested;
    public event Action? OneClickCleanRequested;
    public event Action? StandbyRamOnlyRequested;
    public event Action<bool>? AutoCleanToggled;
    public event Action? ExitRequested;

    public TrayService(bool initialAutoClean)
    {
        _trayIcon = LoadAppIcon();

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("Open ClutterSweep", null, (_, _) => OpenRequested?.Invoke());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("One-Click Clean Now", null, (_, _) => OneClickCleanRequested?.Invoke());
        menu.Items.Add("Empty Standby RAM (RAMMap)", null, (_, _) => StandbyRamOnlyRequested?.Invoke());
        menu.Items.Add(new WinForms.ToolStripSeparator());

        _autoCleanMenuItem = new WinForms.ToolStripMenuItem("Auto-Clean Standby RAM")
        {
            CheckOnClick = true,
            Checked = initialAutoClean
        };
        _autoCleanMenuItem.CheckedChanged += (_, _) => AutoCleanToggled?.Invoke(_autoCleanMenuItem.Checked);
        menu.Items.Add(_autoCleanMenuItem);

        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitRequested?.Invoke());

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = _trayIcon,
            Text = "ClutterSweep — PC Cleaner & RAM Optimizer",
            ContextMenuStrip = menu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => OpenRequested?.Invoke();
    }

    public void UpdateAutoCleanCheck(bool enabled)
    {
        if (_autoCleanMenuItem.Checked != enabled)
            _autoCleanMenuItem.Checked = enabled;
    }

    public void UpdateTooltip(uint ramLoadPercent, ulong availBytes)
    {
        string tip = $"ClutterSweep • RAM {ramLoadPercent}% ({FormatHelper.FormatBytes((long)availBytes)} free)";
        if (tip.Length > 63) tip = tip[..63];
        _notifyIcon.Text = tip;
    }

    public void ShowBalloon(string title, string message)
    {
        _notifyIcon.ShowBalloonTip(3000, title, message, WinForms.ToolTipIcon.Info);
    }

    private static Icon LoadAppIcon()
    {
        try
        {
            var uri = new Uri("pack://application:,,,/Assets/ClutterSweep.ico", UriKind.Absolute);
            var streamInfo = System.Windows.Application.GetResourceStream(uri);
            if (streamInfo != null)
            {
                using Stream s = streamInfo.Stream;
                return new Icon(s, new Size(32, 32));
            }
        }
        catch { }

        try
        {
            string? exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                var extracted = Icon.ExtractAssociatedIcon(exe);
                if (extracted != null) return extracted;
            }
        }
        catch { }

        return SystemIcons.Application;
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _trayIcon.Dispose();
    }
}
