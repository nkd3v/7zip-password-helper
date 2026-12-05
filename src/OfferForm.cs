// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SevenZipPasswordHelper;

/// <summary>
/// Small window that appears beside 7-Zip's password prompt. It lists saved
/// passwords by label (never the password itself); clicking one fills it in.
/// It does not take keyboard focus, so typing still goes to 7-Zip.
/// </summary>
internal sealed class OfferForm : Form
{
    private readonly PasswordStore _store;
    private readonly Settings _settings;
    private readonly HelloGate _hello;
    private readonly IntPtr _dialog;
    private readonly Action _enableAdmin;
    private readonly ListBox _list = new ListBox();
    private readonly CheckBox _pressOk = new CheckBox();
    private readonly Timer _watch = new Timer { Interval = 400 };
    private readonly Label _header = new Label();
    private const string DefaultHeader = "Click a saved password to fill it in:";
    private List<PasswordEntry> _ranked = new List<PasswordEntry>();

    public IntPtr Dialog => _dialog;

    public OfferForm(PasswordStore store, Settings settings, HelloGate hello, IntPtr dialog, Action enableAdmin)
    {
        _store = store;
        _settings = settings;
        _hello = hello;
        _dialog = dialog;
        _enableAdmin = enableAdmin;

        SuspendLayout();
        Ui.Style(this);
        Text = AppInfo.DisplayName;
        FormBorderStyle = FormBorderStyle.FixedToolWindow;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        ClientSize = new Size(280, 250);

        _header.Text = DefaultHeader;
        _header.Dock = DockStyle.Top;
        _header.AutoSize = false;
        _header.Height = 40;
        _header.Padding = new Padding(6, 6, 6, 0);

        _list.Dock = DockStyle.Fill;
        _list.IntegralHeight = false;
        _list.ItemHeight = 22;
        _list.DrawMode = DrawMode.OwnerDrawFixed;
        _list.DrawItem += DrawItem;
        _list.MouseClick += (_, e) =>
        {
            int i = _list.IndexFromPoint(e.Location);
            if (i >= 0) Fill(i);
        };
        _list.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter && _list.SelectedIndex >= 0) Fill(_list.SelectedIndex); };

        _pressOk.Text = "Press OK after filling";
        _pressOk.Checked = settings.SubmitAfterFill;
        _pressOk.Dock = DockStyle.Bottom;
        _pressOk.Height = 26;
        _pressOk.Padding = new Padding(6, 0, 0, 0);
        _pressOk.CheckedChanged += (_, _) => { _settings.SubmitAfterFill = _pressOk.Checked; _settings.Save(); };

        var newButton = new Button { Text = "New password…", AutoSize = true };
        newButton.Click += (_, _) => NewPassword();
        var close = new Button { Text = "Close", AutoSize = true };
        close.Click += (_, _) => Close();
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.RightToLeft,
            Height = 36,
            Padding = new Padding(3),
        };
        buttons.Controls.Add(close);
        buttons.Controls.Add(newButton);

        Controls.Add(_list);
        Controls.Add(_header);
        Controls.Add(_pressOk);
        Controls.Add(buttons);
        ResumeLayout(false);

        _store.Changed += Populate;
        // Close automatically once 7-Zip's prompt is gone (filled, typed or cancelled).
        _watch.Tick += (_, _) => { if (!Native.IsWindow(_dialog) || !Native.IsWindowVisible(_dialog)) Close(); };
        Load += (_, _) => { Populate(); PlaceBesideDialog(); _watch.Start(); AutoTry(); };
        FormClosed += (_, _) => { _watch.Dispose(); _store.Changed -= Populate; };
    }

    protected override bool ShowWithoutActivation => true;

    private void Populate()
    {
        _ranked = _store.Ranked();
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var e in _ranked) _list.Items.Add(e.Label);
        if (_ranked.Count == 0) _list.Items.Add("");
        _list.EndUpdate();
    }

    private void DrawItem(object? sender, DrawItemEventArgs e)
    {
        e.DrawBackground();
        if (e.Index < 0) return;
        if (_ranked.Count == 0)
        {
            TextRenderer.DrawText(e.Graphics, "No saved passwords yet.\nUse \"New password…\".",
                Font, new Rectangle(e.Bounds.X + 6, e.Bounds.Y + 2, e.Bounds.Width, 40),
                SystemColors.GrayText, TextFormatFlags.Left);
            return;
        }
        bool selected = (e.State & DrawItemState.Selected) != 0;
        string text = _ranked[e.Index].Label;
        int tagWidth = 0;
        if (_ranked[e.Index].AutoTry)
        {
            const string tag = "auto";
            tagWidth = TextRenderer.MeasureText(tag, Font).Width + 6;
            TextRenderer.DrawText(e.Graphics, tag, Font,
                new Rectangle(e.Bounds.Right - tagWidth, e.Bounds.Y, tagWidth, e.Bounds.Height),
                selected ? SystemColors.HighlightText : SystemColors.GrayText,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        }
        TextRenderer.DrawText(e.Graphics, text, Font,
            new Rectangle(e.Bounds.X + 4, e.Bounds.Y, e.Bounds.Width - 4 - tagWidth, e.Bounds.Height),
            selected ? SystemColors.HighlightText : SystemColors.ControlText,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
    }

    private void PlaceBesideDialog()
    {
        if (!Native.GetWindowRect(_dialog, out var r)) return;
        var dlg = new Rectangle(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        var area = Screen.FromRectangle(dlg).WorkingArea;
        int x = dlg.Right + 6;
        if (x + Width > area.Right) x = dlg.Left - Width - 6;
        if (x < area.Left) x = Math.Max(area.Left, area.Right - Width);
        int y = Math.Min(Math.Max(area.Top, dlg.Top), area.Bottom - Height);
        Location = new Point(x, y);
    }

    private async void Fill(int index)
    {
        if (index < 0 || index >= _ranked.Count) return;
        var entry = _ranked[index];
        if (!await _hello.EnsureAsync(this, $"Use the saved 7-Zip password \"{entry.Label}\"")) return;
        if (IsDisposed) return;
        if (FillSecret(entry.Secret)) _store.MarkUsed(entry);
    }

    /// <summary>
    /// Checks the passwords ticked for "auto try" against the archive with
    /// 7z.exe in the background, and fills in the one that fits.
    /// </summary>
    private async void AutoTry()
    {
        var candidates = _store.AutoTryCandidates();
        if (candidates.Count == 0) return;

        _header.Text = "Checking your auto-try passwords…";
        if (!await _hello.EnsureAsync(this, "Try your saved 7-Zip passwords automatically"))
        {
            if (!IsDisposed) _header.Text = DefaultHeader;
            return;
        }
        if (IsDisposed || !Native.IsWindow(_dialog)) return;

        Native.GetWindowThreadProcessId(_dialog, out uint pid);
        string? guiPath = Native.GetProcessPath(pid);
        string? exe = PasswordTester.ConsoleExeFor(guiPath);
        var archives = exe == null
            ? new List<string>()
            : await Task.Run(() => ArchiveFinder.FindOpenArchives(pid, Path.GetDirectoryName(guiPath) ?? ""));

        foreach (string archive in archives)
        {
            bool archiveWrong = true;
            foreach (var entry in candidates)
            {
                if (IsDisposed || !Native.IsWindow(_dialog)) return;
                _header.Text = $"Trying \"{entry.Label}\" on {Path.GetFileName(archive)}…";
                var result = await PasswordTester.TestAsync(exe!, archive, entry.Secret);
                if (IsDisposed || !Native.IsWindow(_dialog)) return;
                if (result == TestResult.Correct)
                {
                    Log.Write("Auto try: a saved password fits " + Path.GetFileName(archive));
                    if (FillSecret(entry.Secret)) _store.MarkUsed(entry);
                    return;
                }
                if (result != TestResult.Wrong) archiveWrong = false;
            }
            if (archiveWrong)
            {
                // The archive was readable and none of the ticked passwords fit.
                _header.Text = "None of your auto-try passwords fit this archive. Click another or use New password…";
                return;
            }
        }
        if (IsDisposed) return;

        // The archive could not be checked (for example 7-Zip runs as administrator).
        // With one ticked password, just try it; with several, let the user choose.
        if (candidates.Count == 1)
        {
            if (FillSecret(candidates[0].Secret)) _store.MarkUsed(candidates[0]);
            return;
        }
        _header.Text = "Could not check the archive in the background. Click a password to fill it in:";
    }

    private void NewPassword()
    {
        using var dlg = new AddPasswordForm(forPrompt: true);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        if (FillSecret(dlg.Secret) && dlg.SaveForLater)
            _store.MarkUsed(_store.Add(dlg.LabelText, dlg.Secret));
    }

    private bool FillSecret(string secret)
    {
        if (!Native.IsWindow(_dialog))
        {
            Close();
            return false;
        }

        switch (Native.FillPassword(_dialog, secret))
        {
            case FillResult.Ok:
                if (_pressOk.Checked) Native.PressOk(_dialog);
                else Native.SetForegroundWindow(_dialog);
                Close();
                return true;

            case FillResult.BlockedByElevation:
                if (AppInfo.IsElevated)
                {
                    Ui.Error(this, "Windows blocked filling in the password.");
                }
                else if (Ui.Ask(this,
                    "7-Zip is running as administrator, so Windows does not let this helper " +
                    "type into it.\n\nTurn on \"Run as administrator\" for the helper now? " +
                    "Windows will ask for permission. Then open the archive again."))
                {
                    Close();
                    _enableAdmin();
                }
                return false;

            default:
                Ui.Error(this, "Could not fill in the password. The 7-Zip prompt may have closed.");
                return false;
        }
    }
}
