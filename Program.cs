namespace QuickFileSearch;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var background = args.Contains(SearchSettings.StartupArgument, StringComparer.OrdinalIgnoreCase);
        using var instance = new Mutex(true, @"Local\QuickFileSearch", out var isFirst);
        if (!isFirst)
        {
            if (!background)
                MessageBox.Show("Поиск уже запущен. Откройте его сочетанием клавиш или через значок в трее.",
                    "Быстрый поиск файлов", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        ApplicationConfiguration.Initialize();
        using var icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? (Icon)SystemIcons.Application.Clone();
        using var index = new LocalFileIndex(LocalFileIndex.FixedDrives(), SearchSettings.DataFolder,
        [
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        ]);
        using var window = new SearchWindow(icon, index);
        window.FormClosed += (_, _) => Application.ExitThread();
        if (background)
            _ = window.Handle;
        else
            window.Show();
        Application.Run();
    }
}
