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
    private readonly ContextMenuStrip trayMenu = new();
    private readonly NotifyIcon tray;
    private bool registered;
    private bool exiting;
    private bool searching;
    private bool pendingSearch;
    private int revision;

    internal SearchWindow()
    {
        Text = "Быстрый поиск файлов";
        Icon = SystemIcons.Application;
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
        searchBox.Margin = new Padding(0, 0, 0, 10);
        results.Margin = Padding.Empty;
        layout.Controls.Add(searchBox, 0, 0);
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

        trayMenu.Items.Add("Открыть поиск", null, (_, _) => ShowSearch());
        trayMenu.Items.Add("Зарегистрировать Alt+Space заново", null, (_, _) =>
        {
            RegisterShortcut();
            ShowSearch();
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
        ShowSearch();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        RegisterShortcut();
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        if (registered)
            WindowsShell.UnregisterHotKey(Handle, WindowsShell.HotkeyId);
        registered = false;
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == WindowsShell.HotkeyMessage && message.WParam == WindowsShell.HotkeyId)
        {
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
                QueueSearch();
                return true;
            default:
                return base.ProcessCmdKey(ref msg, keyData);
        }
    }

    private void RegisterShortcut()
    {
        if (registered)
            WindowsShell.UnregisterHotKey(Handle, WindowsShell.HotkeyId);

        registered = TryRegister(WindowsShell.Alt);
        if (registered)
        {
            shortcuts.Text = "Alt+Space  ·  ↑↓ выбор  ·  Enter открыть  ·  Ctrl+Enter в Проводнике  ·  Esc скрыть";
            return;
        }

        registered = TryRegister(WindowsShell.Alt | WindowsShell.Control);
        shortcuts.Text = registered
            ? "Alt+Space занят. Открытие по Ctrl+Alt+Space  ·  Enter открыть  ·  Ctrl+Enter в Проводнике"
            : "Alt+Space и Ctrl+Alt+Space недоступны. Открывайте поиск через значок в трее.";
    }

    private bool TryRegister(uint modifiers) => WindowsShell.RegisterHotKey(
        Handle, WindowsShell.HotkeyId, modifiers | WindowsShell.NoRepeat, (uint)Keys.Space);

    private void ShowSearch()
    {
        Show();
        Activate();
        searchBox.Focus();
        searchBox.SelectAll();
        QueueSearch();
    }

    private void QueueSearch()
    {
        revision++;
        pendingSearch = false;
        results.Items.Clear();
        status.ForeColor = SystemColors.GrayText;
        status.Text = string.IsNullOrWhiteSpace(searchBox.Text) ? "Подключение к Everything…" : "Поиск…";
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
                var query = SearchQuery.Parse(searchBox.Text, DateTime.Today);
                try
                {
                    var matches = await Task.Run(() => EverythingIndex.Search(query));
                    if (!IsDisposed && current == revision)
                        ShowResults(query, matches);
                }
                catch (InvalidOperationException ex)
                {
                    if (!IsDisposed && current == revision)
                    {
                        status.ForeColor = SystemColors.WindowText;
                        status.Text = ex.Message;
                    }
                }
            }
        }
        finally
        {
            searching = false;
        }
    }

    private void ShowResults(SearchQuery? query, List<SearchResult> matches)
    {
        results.BeginUpdate();
        try
        {
            var rows = matches.Select(match => new ListViewItem(new[]
            {
                match.Name, match.FullPath, match.Modified?.ToString("dd.MM.yyyy HH:mm", Russian) ?? "—"
            }) { Tag = match, ToolTipText = match.FullPath });
            results.Items.AddRange(rows.ToArray());
            if (results.Items.Count > 0)
                results.Items[0].Selected = true;
        }
        finally
        {
            results.EndUpdate();
        }

        status.Text = query is null ? "Введите имя файла или запрос с датой." : matches.Count switch
        {
            0 => "Файлы не найдены.",
            EverythingIndex.Limit => $"Показаны первые {EverythingIndex.Limit} совпадений.",
            _ => $"Найдено: {matches.Count}"
        };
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
