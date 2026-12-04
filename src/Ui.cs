// SPDX-License-Identifier: GPL-3.0-or-later
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;

namespace SevenZipPasswordHelper;

/// <summary>Shared look for the app's windows.</summary>
internal static class Ui
{
    public static readonly Font BaseFont = new Font("Segoe UI", 9f);
    public static readonly Font HeaderFont = new Font("Segoe UI Semibold", 9.5f);

    public static Icon AppIcon(int size)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico")!;
        return new Icon(s, size, size);
    }

    private static Icon? _windowIcon;
    public static Icon WindowIcon => _windowIcon ??= AppIcon(32);

    /// <summary>Common setup for every form; call before adding controls.</summary>
    public static void Style(Form f)
    {
        f.AutoScaleMode = AutoScaleMode.Dpi;
        f.AutoScaleDimensions = new SizeF(96f, 96f);
        f.Font = BaseFont;
        f.Icon = WindowIcon;
    }

    public static Label Note(string text) => new Label
    {
        Text = text,
        AutoSize = true,
        MaximumSize = new Size(440, 0),
        ForeColor = SystemColors.GrayText,
        Margin = new Padding(20, 0, 3, 8),
    };

    public static void Error(IWin32Window? owner, string text) =>
        MessageBox.Show(owner, text, AppInfo.DisplayName, MessageBoxButtons.OK, MessageBoxIcon.Warning);

    public static void Info(IWin32Window? owner, string text) =>
        MessageBox.Show(owner, text, AppInfo.DisplayName, MessageBoxButtons.OK, MessageBoxIcon.Information);

    public static bool Ask(IWin32Window? owner, string text, MessageBoxDefaultButton def = MessageBoxDefaultButton.Button1) =>
        MessageBox.Show(owner, text, AppInfo.DisplayName, MessageBoxButtons.YesNo,
            MessageBoxIcon.Question, def) == DialogResult.Yes;
}
