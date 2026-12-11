using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace QuickFileSearch;

internal sealed class SearchWindow : Form
{
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
    private readonly TextBox searchBox = new() { Dock = DockStyle.Fill, PlaceholderText = "Например, вчерашний pdf или jnxtn" };
    private readonly ListView results = new()
    {
        Dock = DockStyle.Fill,
        View = View.Details,
        FullRowSelect = true,
        HideSelection = false,
        MultiSelect = false,
        HeaderStyle = ColumnHeaderStyle.Nonclickable,
        ShowItemToolTips = true
    };
    private readonly Label status = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label shortcuts = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly System.Windows.Forms.Timer debounce = new() { Interval = 120 };
    private readonly System.Windows.Forms.Timer indexRefresh = new() { Interval = 800 };
    private readonly ContextMenuStrip trayMenu = new();
    private readonly NotifyIcon tray;
    private readonly LocalFileIndex index;
    private Hotkey configuredHotkey = SearchSettings.LoadHotkey();
    private Hotkey? activeHotkey;
    private int hotkeyId = WindowsShell.HotkeyId;
    private IndexStatus observedIndex;
    private bool settingsOpen;
    private bool exiting;
    private bool searching;
    private bool pendingSearch;
    private int revision;

    internal SearchWindow(Icon icon, LocalFileIndex index)
    {
        this.index = index;
        Text = "Быстрый поиск файлов";
        Icon = icon;
        Font = new Font("Segoe UI", 10);
        searchBox.Font = new Font("Segoe UI", 15);
        shortcuts.Font = new Font("Segoe UI", 9);
        shortcuts.ForeColor = SystemColors.GrayText;
        ClientSize = new Size(730, 384);
        MinimumSize = new Size(580, 260);
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = false;
        MinimizeBox = false;
        MaximizeBox = false;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 4, ColumnCount = 1, Padding = new Padding(12) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        var toolbar = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 0, 0, 10) };
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        searchBox.Margin = Padding.Empty;
        var settings = new Button { Text = "Настройки", AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(8, 0, 0, 0) };
        settings.Click += (_, _) => OpenSettings();
        toolbar.Controls.Add(searchBox, 0, 0);
        toolbar.Controls.Add(settings, 1, 0);
        results.Margin = Padding.Empty;
        layout.Controls.Add(toolbar, 0, 0);
        layout.Controls.Add(results, 0, 1);
        layout.Controls.Add(status, 0, 2);
        layout.Controls.Add(shortcuts, 0, 3);
        Controls.Add(layout);

        results.Columns.Add("Имя");
        results.Columns.Add("Полный путь");
        results.Columns.Add("Изменён");
        results.SizeChanged += (_, _) => ResizeColumns();
        results.DoubleClick += (_, _) => ActivateSelection(false);
        searchBox.TextChanged += (_, _) => QueueSearch();
        debounce.Tick += async (_, _) =>
        {
            debounce.Stop();
            pendingSearch = true;
            await RunSearches();
        };

        indexRefresh.Tick += (_, _) =>
        {
            if (!Visible || settingsOpen || searching || debounce.Enabled)
                return;
            var current = index.Status;
            if (current == observedIndex)
                return;
            QueueSearch(clear: false);
        };
        indexRefresh.Start();

        trayMenu.Items.Add("Открыть поиск", null, (_, _) => ShowSearch());
        trayMenu.Items.Add("Настройки", null, (_, _) => OpenSettings());
        trayMenu.Items.Add("Обновить индекс", null, (_, _) =>
        {
            index.RequestRebuild();
            status.Text = "Запрошено обновление индекса…";
        });
        trayMenu.Items.Add("Выход", null, (_, _) =>
        {
            exiting = true;
            Close();
        });
        tray = new NotifyIcon { Icon = Icon, Text = Text, ContextMenuStrip = trayMenu, Visible = true };
        tray.DoubleClick += (_, _) => ShowSearch();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        ResizeColumns();
        searchBox.Focus();
        QueueSearch();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        RegisterInitialShortcut();
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        if (activeHotkey is not null)
            WindowsShell.UnregisterHotKey(Handle, hotkeyId);
        activeHotkey = null;
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == WindowsShell.HotkeyMessage && message.WParam == hotkeyId && activeHotkey is not null)
        {
            if (!settingsOpen)
                ShowSearch();
            return;
        }

        base.WndProc(ref message);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!exiting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            debounce.Dispose();
            indexRefresh.Dispose();
            tray.Dispose();
            trayMenu.Dispose();
            searchBox.Font.Dispose();
            shortcuts.Font.Dispose();
            Font.Dispose();
        }
        base.Dispose(disposing);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Down:
            case Keys.Up:
                MoveSelection(keyData == Keys.Down ? 1 : -1);
                return true;
            case Keys.Enter:
            case Keys.Control | Keys.Enter:
                ActivateSelection(keyData == (Keys.Control | Keys.Enter));
                return true;
            case Keys.Escape:
                Hide();
                return true;
            case Keys.F5:
                index.RequestRebuild();
                QueueSearch();
                return true;
            default:
                return base.ProcessCmdKey(ref msg, keyData);
        }
    }

    private void RegisterInitialShortcut()
    {
        var fallback = new Hotkey(WindowsShell.Alt | WindowsShell.Control, Keys.Space);
        if (TryRegister(configuredHotkey, hotkeyId))
            activeHotkey = configuredHotkey;
        else if (configuredHotkey == Hotkey.Default && TryRegister(fallback, hotkeyId))
            activeHotkey = fallback;
        UpdateShortcutHint();
    }

    private bool TryRegister(Hotkey shortcut, int id) => WindowsShell.RegisterHotKey(
        Handle, id, shortcut.Modifiers | WindowsShell.NoRepeat, (uint)shortcut.Key);

    private void UpdateShortcutHint()
    {
        shortcuts.Text = activeHotkey switch
        {
            null => $"{configuredHotkey} недоступно. Выберите другое сочетание в настройках.",
            { } hotkey when hotkey != configuredHotkey => $"{configuredHotkey} занято. Открытие по {hotkey}",
            { } hotkey => $"{hotkey}  ·  ↑↓ выбор  ·  Enter открыть  ·  Ctrl+Enter в Проводнике  ·  Esc скрыть"
        };
    }

    private void OpenSettings()
    {
        if (settingsOpen)
            return;
        settingsOpen = true;
        try
        {
            using var dialog = new SettingsWindow(Icon ?? SystemIcons.Application, configuredHotkey, SearchSettings.IsStartupEnabled(), SaveSettings);
            if (Visible)
                dialog.ShowDialog(this);
            else
                dialog.ShowDialog();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            MessageBox.Show("Не удалось прочитать настройки запуска Windows.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            settingsOpen = false;
        }
    }

    private void SaveSettings(Hotkey selected, bool startup)
    {
        var newId = hotkeyId == WindowsShell.HotkeyId ? hotkeyId + 1 : WindowsShell.HotkeyId;
        var newRegistration = selected != activeHotkey && TryRegister(selected, newId);
        if (!newRegistration && selected != activeHotkey && (selected != configuredHotkey || activeHotkey is null))
            throw new InvalidOperationException($"Windows не смогла назначить {selected}. Выберите другое сочетание.");

        try
        {
            SearchSettings.Save(selected, startup);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
        {
            if (newRegistration)
                WindowsShell.UnregisterHotKey(Handle, newId);
            throw new InvalidOperationException(ex is InvalidOperationException ? ex.Message : "Не удалось сохранить настройки.", ex);
        }

        if (newRegistration)
        {
            if (activeHotkey is not null)
                WindowsShell.UnregisterHotKey(Handle, hotkeyId);
            activeHotkey = selected;
            hotkeyId = newId;
        }
        configuredHotkey = selected;
        UpdateShortcutHint();
    }

    private void ShowSearch()
    {
        Show();
        Activate();
        searchBox.Focus();
        searchBox.SelectAll();
        QueueSearch();
    }

    private void QueueSearch(bool clear = true)
    {
        revision++;
        pendingSearch = false;
        if (clear)
        {
            results.Items.Clear();
            status.Text = index.Status.Ready ? "Поиск…" : "Первичная индексация дисков…";
        }
        debounce.Stop();
        debounce.Start();
    }

    private async Task RunSearches()
    {
        if (searching)
            return;

        searching = true;
        try
        {
            while (pendingSearch && !IsDisposed)
            {
                pendingSearch = false;
                var current = revision;
                var indexStatus = index.Status;
                var query = SearchQuery.Parse(searchBox.Text, DateTime.Today);
                var matches = await Task.Run(() => index.Search(query));
                if (!IsDisposed && current == revision)
                {
                    observedIndex = indexStatus;
                    ShowResults(query, matches, indexStatus);
                }
            }
        }
        finally
        {
            searching = false;
        }
    }

    private void ShowResults(SearchQuery? query, List<SearchResult> matches, IndexStatus indexStatus)
    {
        if (!results.Items.Cast<ListViewItem>().Select(item => (SearchResult)item.Tag!).SequenceEqual(matches))
            ReplaceRows(matches);

        if (!indexStatus.Ready)
        {
            status.Text = "Первичная индексация дисков. Результаты появятся после её окончания.";
            return;
        }

        var summary = query is null ? $"Файлов в индексе: {indexStatus.Count:N0}" : matches.Count switch
        {
            0 => "Файлы не найдены.",
            LocalFileIndex.Limit => $"Показаны первые {LocalFileIndex.Limit} совпадений.",
            _ => $"Найдено: {matches.Count}"
        };
        status.Text = indexStatus.Scanning ? $"{summary} · Индекс обновляется…" : summary;
    }

    private void ReplaceRows(List<SearchResult> matches)
    {
        var selected = results.SelectedItems.Count == 0 ? null : (results.SelectedItems[0].Tag as SearchResult)?.FullPath;
        results.BeginUpdate();
        try
        {
            results.Items.Clear();
            var rows = matches.Select(match => new ListViewItem(new[]
            {
                match.Name, match.FullPath, match.Modified.ToString("dd.MM.yyyy HH:mm", Russian)
            }) { Tag = match, ToolTipText = match.FullPath });
            results.Items.AddRange(rows.ToArray());
            if (results.Items.Count > 0)
            {
                var selectedIndex = matches.FindIndex(match => string.Equals(match.FullPath, selected, StringComparison.OrdinalIgnoreCase));
                var item = results.Items[Math.Max(0, selectedIndex)];
                item.Selected = true;
                item.EnsureVisible();
            }
        }
        finally
        {
            results.EndUpdate();
        }
    }

    private void ResizeColumns()
    {
        if (results.Columns.Count != 3)
            return;
        var width = results.ClientSize.Width - LogicalToDeviceUnits(20);
        var dateWidth = LogicalToDeviceUnits(146);
        if (width <= dateWidth)
            return;

        var nameWidth = (width - dateWidth) * 39 / 100;
        results.Columns[0].Width = nameWidth;
        results.Columns[1].Width = width - dateWidth - nameWidth;
        results.Columns[2].Width = dateWidth;
    }

    private void MoveSelection(int step)
    {
        if (results.Items.Count == 0)
            return;

        var selection = results.SelectedIndices;
        var next = selection.Count == 0 ? 0 : Math.Clamp(selection[0] + step, 0, results.Items.Count - 1);
        if (selection.Count > 0 && selection[0] != next)
            results.Items[selection[0]].Selected = false;
        var item = results.Items[next];
        item.Selected = true;
        item.Focused = true;
        item.EnsureVisible();
    }

    private void ActivateSelection(bool reveal)
    {
        if (results.SelectedItems.Count == 0 || results.SelectedItems[0].Tag is not SearchResult result)
            return;

        try
        {
            if (!File.Exists(result.FullPath))
            {
                status.Text = "Файл больше недоступен по этому пути. Нажмите F5, чтобы обновить результаты.";
                return;
            }

            if (reveal)
                WindowsShell.Reveal(result.FullPath);
            else
                Process.Start(new ProcessStartInfo(result.FullPath) { UseShellExecute = true })?.Dispose();
            Hide();
        }
        catch (Exception ex) when (ex is Win32Exception or COMException or InvalidOperationException or IOException)
        {
            status.Text = reveal ? "Не удалось показать файл в Проводнике." : "Не удалось открыть файл. Проверьте, назначено ли для него приложение.";
        }
    }
}
