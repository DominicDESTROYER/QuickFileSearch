namespace QuickFileSearch;

internal sealed class SettingsWindow : Form
{
    internal SettingsWindow(Icon icon, Hotkey hotkey, bool startupEnabled, Action<Hotkey, bool> save)
    {
        Text = "Настройки QuickFileSearch";
        Icon = icon;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(415, 205);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        Font = SystemFonts.MessageBoxFont;

        var layout = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(14)
        };
        var keyRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 0, 10) };
        var modifiers = new[] { ("Ctrl", WindowsShell.Control), ("Alt", WindowsShell.Alt),
            ("Shift", WindowsShell.Shift), ("Win", WindowsShell.Win) };
        var boxes = modifiers.Select(mod => new CheckBox
        {
            Text = mod.Item1, AutoSize = true, Checked = (hotkey.Modifiers & mod.Item2) != 0
        }).ToArray();
        keyRow.Controls.AddRange(boxes);

        var keys = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 104, AccessibleName = "Основная клавиша" };
        keys.Items.AddRange(Hotkey.AvailableKeys.Select(Hotkey.KeyName).ToArray());
        keys.SelectedIndex = Array.IndexOf(Hotkey.AvailableKeys, hotkey.Key);
        keyRow.Controls.Add(keys);

        var startup = new CheckBox { Text = "Запускать при входе в Windows", Checked = startupEnabled, AutoSize = true };
        var message = new Label { AutoSize = false, Size = new Size(382, 46), ForeColor = SystemColors.WindowText };
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var apply = new Button { Text = "Сохранить", AutoSize = true };
        var reset = new Button { Text = "Alt+Space", AutoSize = true, AccessibleName = "Вернуть сочетание по умолчанию" };
        var cancel = new Button { Text = "Отмена", AutoSize = true, DialogResult = DialogResult.Cancel };

        reset.Click += (_, _) =>
        {
            for (var i = 0; i < boxes.Length; i++)
                boxes[i].Checked = modifiers[i].Item2 == WindowsShell.Alt;
            keys.SelectedIndex = Array.IndexOf(Hotkey.AvailableKeys, Keys.Space);
            message.Text = "";
        };
        apply.Click += (_, _) =>
        {
            uint mask = 0;
            for (var i = 0; i < boxes.Length; i++)
                if (boxes[i].Checked)
                    mask |= modifiers[i].Item2;
            var selected = new Hotkey(mask, Hotkey.AvailableKeys[keys.SelectedIndex]);
            if (!selected.IsValid)
            {
                message.Text = "Выберите хотя бы один модификатор.";
                return;
            }

            try
            {
                save(selected, startup.Checked);
                DialogResult = DialogResult.OK;
            }
            catch (InvalidOperationException ex)
            {
                message.Text = ex.Message;
            }
        };

        buttons.Controls.AddRange([apply, reset, cancel]);
        layout.Controls.AddRange([new Label { Text = "Глобальная горячая клавиша", AutoSize = true }, keyRow, startup, message, buttons]);
        Controls.Add(layout);
        AcceptButton = apply;
        CancelButton = cancel;
    }
}
