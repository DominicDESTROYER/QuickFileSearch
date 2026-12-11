namespace QuickFileSearch;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var instance = new Mutex(true, @"Local\QuickFileSearch", out var isFirst);
        if (!isFirst)
        {
            MessageBox.Show("Поиск уже запущен. Откройте его сочетанием клавиш или через значок в трее.",
                "Быстрый поиск файлов", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        ApplicationConfiguration.Initialize();
        using var window = new SearchWindow();
        Application.Run(window);
    }
}
