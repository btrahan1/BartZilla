using System.Drawing;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace BartZilla;

public class MainForm : Form
{
    private WebView2 _web = null!;
    private NotifyIcon _tray = null!;
    private readonly int _port;
    private bool _exiting;

    // Dark titlebar via DWM
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    public MainForm(int port)
    {
        _port = port;
        Text = "BartZilla";
        Size = new Size(1280, 800);
        MinimumSize = new Size(720, 480);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(18, 20, 26);
        Icon = KaijuIcon.Create();

        _web = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = System.Drawing.Color.FromArgb(18, 20, 26)
        };
        Controls.Add(_web);

        InitTray();

        Load += async (_, _) =>
        {
            ApplyDarkTitlebar();
            var env = await CoreWebView2Environment.CreateAsync();
            await _web.EnsureCoreWebView2Async(env);
            _web.CoreWebView2.Navigate($"http://localhost:{_port}/");
            _web.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            _web.CoreWebView2.Settings.IsStatusBarEnabled = false;
        };

        FormClosing += MainForm_FormClosing;
        Resize += (_, _) => ApplyDarkTitlebar();
    }

    private void ApplyDarkTitlebar()
    {
        if (IsHandleCreated)
        {
            int useDark = 1;
            DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));
        }
    }

    private void InitTray()
    {
        var menu = new ContextMenuStrip();
        var openItem = new ToolStripMenuItem("Open BartZilla");
        openItem.Click += (_, _) => RestoreFromTray();
        var copyItem = new ToolStripMenuItem("Copy LAN Address");
        copyItem.Click += (_, _) => CopyLanAddress();
        var settingsItem = new ToolStripMenuItem("Settings");
        settingsItem.Click += (_, _) => { RestoreFromTray(); OpenSettings(); };
        var exitItem = new ToolStripMenuItem("Exit");
        exitItem.Click += (_, _) => ExitApp();

        menu.Items.Add(openItem);
        menu.Items.Add(copyItem);
        menu.Items.Add(settingsItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exitItem);

        _tray = new NotifyIcon
        {
            Icon = KaijuIcon.Create(),
            Text = "BartZilla",
            Visible = true,
            ContextMenuStrip = menu
        };
        _tray.DoubleClick += (_, _) => RestoreFromTray();
    }

    private void MainForm_FormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_exiting || !SettingsService.Current.MinimizeToTray) return;
        e.Cancel = true;
        Hide();
        _tray.ShowBalloonTip(1500, "BartZilla", "Still running in the system tray.", ToolTipIcon.Info);
    }

    private void RestoreFromTray()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void CopyLanAddress()
    {
        var ips = FileApiEndpoints.GetLocalIPv4Addresses();
        var url = ips.Count > 0 ? $"http://{ips[0]}:{_port}/" : $"http://localhost:{_port}/";
        try { Clipboard.SetText(url); } catch { }
        _tray.ShowBalloonTip(1500, "BartZilla", $"Copied: {url}", ToolTipIcon.Info);
    }

    private void OpenSettings()
    {
        try { _web.ExecuteScriptAsync("window.BartZillaOpenSettings && window.BartZillaOpenSettings();"); }
        catch { }
    }

    private void ExitApp()
    {
        _exiting = true;
        _tray.Visible = false;
        _tray.Dispose();
        Application.Exit();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tray?.Dispose();
        }
        base.Dispose(disposing);
    }
}