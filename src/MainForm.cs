// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace SevenZipPasswordHelper;

/// <summary>
/// The settings window: saved passwords, start-up and admin options, updates,
/// and exit. Closing the window keeps the helper running in the tray.
/// </summary>
internal sealed class MainForm : Form
{
    private readonly TrayApp _app;
    private readonly ListView _list = new ListView();
    private readonly CheckBox _autoStart = new CheckBox();
    private readonly CheckBox _runAsAdmin = new CheckBox();
    private readonly CheckBox _autoUpdate = new CheckBox();
    private readonly CheckBox _pressOk = new CheckBox();
    private readonly CheckBox _requireHello = new CheckBox();
    private readonly ComboBox _helloGrace = new ComboBox();
    private readonly Label _helloNote = Ui.Note("");
    private readonly Label _status = new Label();
    private bool _loading;
    private bool _listLoading;

    public MainForm(TrayApp app)
    {
        _app = app;

        SuspendLayout();
        Ui.Style(this);
        Text = AppInfo.DisplayName;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(560, 690);
        MinimumSize = new Size(520, 650);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(12),
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        root.Controls.Add(BuildPasswordsGroup(), 0, 0);
        root.Controls.Add(BuildOptionsGroup(), 0, 1);
        root.Controls.Add(BuildBottomBar(), 0, 2);

        _status.AutoSize = false;
        _status.AutoEllipsis = true;
        _status.Dock = DockStyle.Fill;
        _status.Height = 22;
        _status.ForeColor = SystemColors.GrayText;
        _status.Margin = new Padding(3, 8, 3, 0);
        root.Controls.Add(_status, 0, 3);

        Controls.Add(root);
        ResumeLayout(false);
        PerformLayout();

        _app.Store.Changed += RefreshList;
        Load += (_, _) => { RefreshList(); RefreshOptions(); RefreshHelloAvailability(); };
        FormClosed += (_, _) => _app.Store.Changed -= RefreshList;
    }

    // ---------------- Saved passwords ----------------

    private Control BuildPasswordsGroup()
    {
        var group = new GroupBox { Text = "Saved passwords", Dock = DockStyle.Fill, Padding = new Padding(8) };

        _list.Dock = DockStyle.Fill;
        _list.View = View.Details;
        _list.FullRowSelect = true;
        _list.MultiSelect = false;
        _list.HideSelection = false;
        _list.CheckBoxes = true;
        _list.Columns.Add("Auto try · Label", 220);
        _list.Columns.Add("Times used", 80);
        _list.Columns.Add("Last used", 130);
        _list.DoubleClick += (_, _) => RenameSelected();
        _list.KeyDown += (_, e) => { if (e.KeyCode == Keys.Delete) RemoveSelected(); };
        _list.ItemChecked += (_, e) =>
        {
            if (_listLoading || e.Item.Tag is not PasswordEntry entry) return;
            // RefreshList (from Changed) rebuilds the list, so run after this event.
            bool on = e.Item.Checked;
            BeginInvoke(new Action(() => _app.Store.SetAutoTry(entry, on)));
        };

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            FlowDirection = FlowDirection.TopDown,
            AutoSize = true,
            Padding = new Padding(8, 0, 0, 0),
        };
        buttons.Controls.Add(MakeButton("Add…", AddEntry));
        buttons.Controls.Add(MakeButton("Rename…", RenameSelected));
        buttons.Controls.Add(MakeButton("Show…", RevealSelected));
        buttons.Controls.Add(MakeButton("Remove", RemoveSelected));

        var hint = new Label
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            MaximumSize = new Size(480, 0),
            ForeColor = SystemColors.GrayText,
            Padding = new Padding(0, 6, 0, 0),
            Text = "When 7-Zip asks for a password, these are offered beside the prompt, most recently " +
                   "used first. Tick a password to try it automatically: the helper checks the ticked " +
                   "passwords against the archive in the background and fills in the one that fits. " +
                   "Passwords are encrypted with your Windows account and stay on this PC.",
        };

        group.Controls.Add(_list);
        group.Controls.Add(buttons);
        group.Controls.Add(hint);
        return group;
    }

    private static Button MakeButton(string text, Action onClick)
    {
        var b = new Button { Text = text, Width = 96, Height = 28, Margin = new Padding(0, 0, 0, 6) };
        b.Click += (_, _) => onClick();
        return b;
    }

    private void RefreshList()
    {
        if (InvokeRequired) { BeginInvoke(new Action(RefreshList)); return; }
        var selected = Selected;
        _listLoading = true;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var e in _app.Store.Ranked())
        {
            var item = new ListViewItem(e.Label) { Tag = e, Checked = e.AutoTry, Selected = e == selected };
            item.SubItems.Add(e.UseCount.ToString());
            item.SubItems.Add(e.LastUsedUtc is DateTime t ? t.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "never");
            _list.Items.Add(item);
        }
        _list.EndUpdate();
        _listLoading = false;
    }

    private PasswordEntry? Selected =>
        _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as PasswordEntry : null;

    private void AddEntry()
    {
        using var dlg = new AddPasswordForm(forPrompt: false);
        if (dlg.ShowDialog(this) == DialogResult.OK)
            _app.Store.Add(dlg.LabelText, dlg.Secret);
    }

    private void RenameSelected()
    {
        var e = Selected;
        if (e == null) return;
        string? label = Prompt("Rename", "New label:", e.Label);
        if (label != null) _app.Store.Rename(e, label);
    }

    private void RemoveSelected()
    {
        var e = Selected;
        if (e == null) return;
        if (Ui.Ask(this, $"Remove the saved password \"{e.Label}\"?", MessageBoxDefaultButton.Button2))
            _app.Store.Remove(e);
    }

    private async void RevealSelected()
    {
        var e = Selected;
        if (e == null) return;
        if (!await _app.Hello.EnsureAsync(this, $"Show the saved 7-Zip password \"{e.Label}\"")) return;
        if (IsDisposed) return;
        using var f = new Form();
        Ui.Style(f);
        f.Text = e.Label;
        f.FormBorderStyle = FormBorderStyle.FixedDialog;
        f.StartPosition = FormStartPosition.CenterParent;
        f.MaximizeBox = false;
        f.MinimizeBox = false;
        f.ClientSize = new Size(340, 84);
        var tb = new TextBox { Text = e.Secret, ReadOnly = true, Location = new Point(12, 12), Width = 316 };
        var copy = new Button { Text = "Copy", Location = new Point(172, 46), Width = 75 };
        copy.Click += (_, _) => Clipboard.SetText(e.Secret);
        var close = new Button { Text = "Close", Location = new Point(253, 46), Width = 75, DialogResult = DialogResult.Cancel };
        f.Controls.AddRange(new Control[] { tb, copy, close });
        f.CancelButton = close;
        f.ShowDialog(this);
    }

    private string? Prompt(string title, string label, string value)
    {
        using var f = new Form();
        Ui.Style(f);
        f.Text = title;
        f.FormBorderStyle = FormBorderStyle.FixedDialog;
        f.StartPosition = FormStartPosition.CenterParent;
        f.MaximizeBox = false;
        f.MinimizeBox = false;
        f.ClientSize = new Size(340, 100);
        var l = new Label { Text = label, Location = new Point(12, 10), AutoSize = true };
        var tb = new TextBox { Text = value, Location = new Point(12, 30), Width = 316 };
        var ok = new Button { Text = "OK", Location = new Point(172, 64), Width = 75, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", Location = new Point(253, 64), Width = 75, DialogResult = DialogResult.Cancel };
        f.Controls.AddRange(new Control[] { l, tb, ok, cancel });
        f.AcceptButton = ok;
        f.CancelButton = cancel;
        return f.ShowDialog(this) == DialogResult.OK ? tb.Text : null;
    }

    // ---------------- Options ----------------

    private Control BuildOptionsGroup()
    {
        var group = new GroupBox
        {
            Text = "Options",
            Dock = DockStyle.Fill,
            AutoSize = true,
            Padding = new Padding(8),
            Margin = new Padding(3, 10, 3, 3),
        };
        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
        };

        _autoStart.Text = "Start automatically when I sign in to Windows";
        _autoStart.AutoSize = true;
        _autoStart.CheckedChanged += (_, _) =>
        {
            if (_loading) return;
            if (!_app.SetAutoStart(_autoStart.Checked)) RefreshOptions();
        };

        _runAsAdmin.Text = "Run as administrator";
        _runAsAdmin.AutoSize = true;
        _runAsAdmin.CheckedChanged += (_, _) =>
        {
            if (_loading) return;
            if (!_app.SetRunAsAdmin(_runAsAdmin.Checked)) RefreshOptions();
        };
        var adminNote = Ui.Note(
            "Turn this on only if you run 7-Zip as administrator. Windows does not let a " +
            "normal program type into a program that runs as administrator, so the helper " +
            "must run as administrator too. Windows asks for permission when you change this; " +
            "after that the helper starts as administrator at sign-in without asking.");

        _autoUpdate.Text = "Check for updates automatically";
        _autoUpdate.AutoSize = true;
        _autoUpdate.CheckedChanged += (_, _) =>
        {
            if (_loading) return;
            _app.Settings.AutoCheckUpdates = _autoUpdate.Checked;
            _app.Settings.Save();
        };

        _pressOk.Text = "Press 7-Zip's OK button after filling a password";
        _pressOk.AutoSize = true;
        _pressOk.CheckedChanged += (_, _) =>
        {
            if (_loading) return;
            _app.Settings.SubmitAfterFill = _pressOk.Checked;
            _app.Settings.Save();
        };

        flow.Controls.Add(_autoStart);
        flow.Controls.Add(_runAsAdmin);
        flow.Controls.Add(adminNote);
        flow.Controls.Add(_autoUpdate);
        flow.Controls.Add(_pressOk);
        BuildHelloOptions(flow);
        group.Controls.Add(flow);
        return group;
    }

    private void BuildHelloOptions(FlowLayoutPanel flow)
    {
        _requireHello.Text = "Ask for Windows Hello before using or showing a saved password";
        _requireHello.AutoSize = true;
        _requireHello.CheckedChanged += (_, _) => ChangeHelloSetting();

        var row = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = false,
            Margin = new Padding(17, 0, 3, 0),
        };
        var label = new Label
        {
            Text = "Don't ask again for:",
            AutoSize = true,
            Margin = new Padding(3, 6, 3, 3),
        };
        _helloGrace.DropDownStyle = ComboBoxStyle.DropDownList;
        _helloGrace.Width = 240;
        foreach (var c in HelloGate.GraceChoices) _helloGrace.Items.Add(c.Text);
        _helloGrace.SelectedIndexChanged += (_, _) => ChangeHelloSetting();
        row.Controls.Add(label);
        row.Controls.Add(_helloGrace);

        _helloNote.Text = "After Windows Hello confirms it is you, it is not asked again for this long. " +
                          "Locking or signing out of Windows always ends this period.";

        flow.Controls.Add(_requireHello);
        flow.Controls.Add(row);
        flow.Controls.Add(_helloNote);
    }

    private static int GraceIndex(int minutes)
    {
        int i = Array.FindIndex(HelloGate.GraceChoices, c => c.Minutes == minutes);
        return i >= 0 ? i : Array.FindIndex(HelloGate.GraceChoices, c => c.Minutes == 5);
    }

    private async void ChangeHelloSetting()
    {
        if (_loading) return;
        var s = _app.Settings;
        bool require = _requireHello.Checked;
        int minutes = _helloGrace.SelectedIndex >= 0 ? HelloGate.GraceChoices[_helloGrace.SelectedIndex].Minutes : s.HelloGraceMinutes;
        if (require == s.RequireWindowsHello && minutes == s.HelloGraceMinutes) return;
        _helloGrace.Enabled = require;

        // Weakening the protection needs Windows Hello itself, so someone else at
        // the PC cannot simply switch it off. Making it stricter does not.
        bool weaker = (!require && s.RequireWindowsHello) ||
                      (require && Weight(minutes) > Weight(s.HelloGraceMinutes));
        if (weaker && s.RequireWindowsHello &&
            !await _app.Hello.EnsureAsync(this, "Change the Windows Hello setting of 7-Zip Password Helper", always: true))
        {
            RefreshOptions();
            return;
        }

        s.RequireWindowsHello = require;
        s.HelloGraceMinutes = minutes;
        s.Save();
        if (!weaker) _app.Hello.Reset();
        RefreshOptions();
    }

    // Longer grace = weaker; "until lock" (-1) is the longest.
    private static int Weight(int minutes) => minutes < 0 ? int.MaxValue : minutes;

    private async void RefreshHelloAvailability()
    {
        string text = await HelloGate.DescribeAvailabilityAsync();
        if (IsDisposed || text.Length == 0) return;
        _helloNote.Text = text;
    }

    public void RefreshOptions()
    {
        if (InvokeRequired) { BeginInvoke(new Action(RefreshOptions)); return; }
        _loading = true;
        var s = _app.Settings;
        _autoStart.Checked = s.AutoStart;
        _runAsAdmin.Checked = s.RunAsAdmin;
        _autoUpdate.Checked = s.AutoCheckUpdates;
        _pressOk.Checked = s.SubmitAfterFill;
        _requireHello.Checked = s.RequireWindowsHello;
        _helloGrace.SelectedIndex = GraceIndex(s.HelloGraceMinutes);
        _helloGrace.Enabled = s.RequireWindowsHello;
        _loading = false;

        _status.Text = $"Version {AppInfo.VersionText} · " +
                       (AppInfo.IsElevated ? "running as administrator" : "running without administrator rights") +
                       (AppInfo.IsInstalledCopy ? "" : " · not installed (running from " + AppInfo.ExePath + ")");
    }

    // ---------------- Bottom bar ----------------

    private Control BuildBottomBar()
    {
        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            Margin = new Padding(0, 10, 0, 0),
        };

        var update = new Button { Text = "Check for updates", AutoSize = true, Height = 30 };
        update.Click += (_, _) => _app.CheckForUpdates(interactive: true);

        var github = new Button { Text = "GitHub page", AutoSize = true, Height = 30 };
        github.Click += (_, _) => Process.Start(new ProcessStartInfo(AppInfo.RepoUrl) { UseShellExecute = true });

        var uninstall = new Button { Text = "Uninstall…", AutoSize = true, Height = 30, Enabled = AppInfo.IsInstalledCopy };
        uninstall.Click += (_, _) => _app.StartUninstall();

        var exit = new Button { Text = "Exit helper", AutoSize = true, Height = 30 };
        exit.Click += (_, _) =>
        {
            if (Ui.Ask(this, "Exit 7-Zip Password Helper? Passwords will not be offered until it is started again.",
                    MessageBoxDefaultButton.Button2))
                _app.ExitApp();
        };

        bar.Controls.Add(update);
        bar.Controls.Add(github);
        bar.Controls.Add(uninstall);
        bar.Controls.Add(exit);
        return bar;
    }
}
