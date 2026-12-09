using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Lazeyka.UI;

public enum TrayLook { Off, On, Busy, Problem }

/// <summary>Иконка в трее (рядом с часами).</summary>
public sealed class Tray : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _toggle;
    private readonly MainWindow _main;
    private Action? _balloonAction;
    private Icon? _current;

    public Tray(MainWindow main)
    {
        _main = main;
        var menu = new ContextMenuStrip();
        menu.Items.Add("Открыть Лазейку", null, (_, _) => _main.ShowFromTray());
        _toggle = new ToolStripMenuItem("Включить", null, (_, _) => _main.ToggleFromTray());
        menu.Items.Add(_toggle);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Выход", null, (_, _) => _main.ExitApp());

        _icon = new NotifyIcon
        {
            Text = "Лазейка",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => _main.ShowFromTray();
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) _main.ShowFromTray(); };
        _icon.BalloonTipClicked += (_, _) =>
        {
            var a = _balloonAction;
            _balloonAction = null;
            if (a != null) a(); else _main.ShowFromTray();
        };
        SetLook(TrayLook.Off, "Лазейка — выключено");
    }

    public void SetLook(TrayLook look, string tooltip)
    {
        var color = look switch
        {
            TrayLook.On => Color.FromArgb(0x22, 0xC5, 0x5E),
            TrayLook.Busy => Color.FromArgb(0x3B, 0x82, 0xF6),
            TrayLook.Problem => Color.FromArgb(0xEF, 0x44, 0x44),
            _ => Color.FromArgb(0x6B, 0x72, 0x80),
        };
        var old = _current;
        _current = Draw(color);
        _icon.Icon = _current;
        old?.Dispose();
        _icon.Text = tooltip.Length > 63 ? tooltip[..63] : tooltip;
        _toggle.Text = look == TrayLook.On ? "Выключить" : "Включить";
    }

    public void Notify(string title, string text, Action? onClick = null)
    {
        _balloonAction = onClick;
        _icon.ShowBalloonTip(8000, title, text, ToolTipIcon.Info);
    }

    private static Icon Draw(Color c)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var bg = new SolidBrush(c);
            using var path = RoundRect(new Rectangle(1, 1, 30, 30), 8);
            g.FillPath(bg, path);
            using var white = new SolidBrush(Color.White);
            using var pen = new Pen(Color.White, 3.2f);
            // скобки-«стена» и стрелка сквозь неё — как в значке программы
            g.DrawLines(pen, new[] { new PointF(11, 7), new PointF(7, 7), new PointF(7, 25), new PointF(11, 25) });
            g.DrawLines(pen, new[] { new PointF(21, 7), new PointF(25, 7), new PointF(25, 25), new PointF(21, 25) });
            g.FillPolygon(white, new[] { new PointF(12, 10.5f), new PointF(21.5f, 16), new PointF(12, 21.5f) });
        }
        var h = bmp.GetHicon();
        using var tmp = Icon.FromHandle(h);
        var copy = (Icon)tmp.Clone();
        DestroyIcon(h);
        return copy;
    }

    private static GraphicsPath RoundRect(Rectangle r, int radius)
    {
        var p = new GraphicsPath();
        var d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _current?.Dispose();
    }
}
