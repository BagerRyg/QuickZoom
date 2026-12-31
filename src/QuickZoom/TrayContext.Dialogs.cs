using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace QuickZoom;

internal sealed partial class TrayContext
{
    private static void OpenFileLocation(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            LocalStorage.RequireLocalPath(path);
            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            if (File.Exists(path))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = explorer,
                    Arguments = "/select,\"" + path + "\"",
                    UseShellExecute = true
                });
                return;
            }

            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                LocalStorage.RunAsUser(() => Directory.CreateDirectory(directory));
                Process.Start(new ProcessStartInfo
                {
                    FileName = explorer,
                    Arguments = "\"" + directory + "\"",
                    UseShellExecute = true
                });
            }
        }
        catch
        {
            // Ignore shell-launch failures.
        }
    }

    private void ApplyDialogTheme(Form form)
    {
        var palette = CurrentTheme;
        var bg = palette.MenuBackground;
        var fg = palette.Text;
        form.BackColor = bg;
        form.ForeColor = fg;

        WindowChrome.TrySetDarkTitleBar(form, _useDarkTheme);

        void ApplyTo(Control control)
        {
            if (control is Panel or TableLayoutPanel or FlowLayoutPanel or GroupBox)
            {
                control.BackColor = bg;
                control.ForeColor = fg;
            }

            if (control is Label label)
            {
                label.BackColor = bg;
                label.ForeColor = fg;
            }

            foreach (Control child in control.Controls)
            {
                ApplyTo(child);
            }
        }

        ApplyTo(form);
    }

    private void ApplyDialogDirection(Form form)
    {
        bool rightToLeft = UiText.IsRightToLeft(_language);
        form.RightToLeft = rightToLeft ? RightToLeft.Yes : RightToLeft.No;
        form.RightToLeftLayout = rightToLeft;
    }

    private Keys? PromptForKey(ShortcutKeyRole role, string? title = null, string? description = null)
    {
        bool ignoreEnter = GetAsyncKeyState((int)Keys.Enter) < 0;
        bool ignoreSpace = GetAsyncKeyState((int)Keys.Space) < 0;
        title ??= L("Dialog.PromptKeyDefaultTitle");
        using var form = new Form
        {
            Text = title,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterScreen,
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false,
            KeyPreview = true,
            AutoScaleMode = AutoScaleMode.Dpi,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(12)
        };
        ApplyDialogDirection(form);

        var lbl = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(560, 0),
            Text = (description ?? L("Dialog.PromptKeyDefaultDescription")) +
                Environment.NewLine + L("Dialog.PromptKeyCancelHint")
        };

        var status = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(560, 0),
            Text = L("Dialog.CurrentValue", KeyLabel(GetShortcutKey(role))),
            AccessibleRole = AccessibleRole.StaticText
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 2
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        layout.Controls.Add(lbl, 0, 0);
        layout.Controls.Add(status, 0, 1);

        form.Controls.Add(layout);
        form.MinimumSize = new Size(460, 0);
        ApplyDialogTheme(form);

        Keys? chosen = null;
        bool pendingControlKey = false;
        void FinishCapture(Keys key)
        {
            pendingControlKey = false;
            ShortcutValidation validation = GetShortcutValidation(role, key);
            if (validation.Level == ShortcutValidationLevel.Error)
            {
                status.Text = validation.Text;
                status.ForeColor = ShortcutErrorColor();
                return;
            }

            chosen = key;
            form.DialogResult = DialogResult.OK;
        }

        form.PreviewKeyDown += (_, e) =>
        {
            e.IsInputKey = true;
        };
        form.KeyDown += (_, e) =>
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            if (e.KeyCode == Keys.Escape)
            {
                pendingControlKey = false;
                form.DialogResult = DialogResult.Cancel;
                return;
            }
            if (e.KeyCode == Keys.Enter && ignoreEnter || e.KeyCode == Keys.Space && ignoreSpace)
                return;
            if (e.KeyCode == Keys.ControlKey && !e.Alt)
            {
                pendingControlKey = true;
                return;
            }

            Keys selected = e.KeyValue == FnVirtualKey
                ? (Keys)FnVirtualKey
                : e.KeyCode == Keys.Menu && (e.Control || pendingControlKey) ? Keys.RMenu : e.KeyCode;
            FinishCapture(selected);
        };
        form.KeyUp += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) ignoreEnter = false;
            if (e.KeyCode == Keys.Space) ignoreSpace = false;
            if (pendingControlKey && e.KeyCode == Keys.ControlKey)
            {
                FinishCapture(Keys.ControlKey);
                e.Handled = true;
            }
        };
        form.Shown += (_, _) =>
        {
            form.ActiveControl = null;
            form.Focus();
        };

        // The pointer can still be over the settings page when the dialog opens.
        // Receive side buttons through the existing hook, then finish on the UI loop.
        _captureSideButton = key =>
        {
            if (!form.ContainsFocus) return false;
            form.BeginInvoke((MethodInvoker)(() =>
            {
                if (form.Visible && chosen == null) FinishCapture(key);
            }));
            return true;
        };
        try { return form.ShowDialog(_settingsWindow) == DialogResult.OK ? chosen : null; }
        finally { _captureSideButton = null; }
    }
}
