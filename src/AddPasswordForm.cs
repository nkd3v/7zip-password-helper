// SPDX-License-Identifier: GPL-3.0-or-later
using System.Drawing;
using System.Windows.Forms;

namespace SevenZipPasswordHelper;

/// <summary>Asks for a password and an optional label.</summary>
internal sealed class AddPasswordForm : Form
{
    private readonly TextBox _label = new TextBox();
    private readonly TextBox _secret = new TextBox();
    private readonly CheckBox _show = new CheckBox();
    private readonly CheckBox _save = new CheckBox();

    public string LabelText => _label.Text.Trim();
    public string Secret => _secret.Text;
    public bool SaveForLater => _save.Checked;

    /// <param name="forPrompt">
    /// True when opened from a 7-Zip prompt: the password is filled in, and
    /// saving it for next time is optional.
    /// </param>
    public AddPasswordForm(bool forPrompt)
    {
        SuspendLayout();
        Ui.Style(this);
        Text = forPrompt ? "Enter a new password" : "Add a password";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = forPrompt ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = forPrompt;
        TopMost = forPrompt;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var layout = new TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            Padding = new Padding(12),
            Dock = DockStyle.Fill,
        };

        _secret.Width = 320;
        _secret.UseSystemPasswordChar = true;
        _label.Width = 320;

        _show.Text = "Show password";
        _show.AutoSize = true;
        _show.CheckedChanged += (_, _) => _secret.UseSystemPasswordChar = !_show.Checked;

        _save.Text = "Save this password for next time";
        _save.AutoSize = true;
        _save.Checked = true;
        _save.Visible = forPrompt;

        layout.Controls.Add(new Label { Text = "Password:", AutoSize = true });
        layout.Controls.Add(_secret);
        layout.Controls.Add(_show);
        layout.Controls.Add(new Label
        {
            Text = "Label, so you can recognise it later (optional):",
            AutoSize = true,
            Margin = new Padding(3, 10, 3, 3),
        });
        layout.Controls.Add(_label);
        if (forPrompt) layout.Controls.Add(_save);

        var ok = new Button { Text = forPrompt ? "Fill" : "Save", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        ok.Click += (_, _) =>
        {
            if (_secret.Text.Length == 0)
            {
                Ui.Error(this, "Type a password first.");
                DialogResult = DialogResult.None;
            }
        };
        var buttons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 10, 0, 0),
        };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        layout.Controls.Add(buttons);

        Controls.Add(layout);
        AcceptButton = ok;
        CancelButton = cancel;
        ResumeLayout(false);
        PerformLayout();

        Shown += (_, _) => { Activate(); _secret.Focus(); };
    }
}
