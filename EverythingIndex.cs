using System.Runtime.InteropServices;

namespace QuickFileSearch;

internal sealed record SearchResult(string Name, string FullPath, DateTime? Modified);

internal static class EverythingIndex
{
    internal const int Limit = 100;
    private const string Sdk = "Everything64.dll";
    private const uint RequestName = 0x01, RequestPath = 0x02, RequestModified = 0x40;
    private const uint SortModifiedDescending = 14, ErrorIpc = 2;

    // The SDK stores query state in the DLL. The window calls this from one worker at a time.
    internal static List<SearchResult> Search(SearchQuery? query)
    {
        try
        {
            if (Everything_GetMajorVersion() == 0)
                throw new InvalidOperationException("Everything недоступен. Запустите обычную версию Everything (без пометки Lite) и нажмите F5.");
            if (!Everything_IsDBLoaded())
                throw new InvalidOperationException("Everything ещё загружает индекс. Дождитесь завершения и нажмите F5.");

            var results = new List<SearchResult>();
            if (query is null)
                return results;

            Everything_Reset();
            try
            {
                Everything_SetSearchW(query.Expression);
                Everything_SetRequestFlags(RequestName | RequestPath | RequestModified);
                Everything_SetSort(SortModifiedDescending);
                Everything_SetMax(Limit);
                if (!Everything_QueryW(true))
                {
                    var error = Everything_GetLastError();
                    throw new InvalidOperationException(error == ErrorIpc
                        ? "Связь с Everything потеряна. Запустите Everything и нажмите F5."
                        : $"Не удалось выполнить поиск в Everything (код {error}). Нажмите F5, чтобы повторить.");
                }

                var count = Everything_GetNumResults();
                for (uint i = 0; i < count; i++)
                {
                    var name = Marshal.PtrToStringUni(Everything_GetResultFileNameW(i));
                    var folder = Marshal.PtrToStringUni(Everything_GetResultPathW(i));
                    if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(folder))
                        continue;

                    var fullPath = Path.Combine(folder, name);
                    DateTime? modified = Everything_GetResultDateModified(i, out var fileTime) && fileTime > 0
                        ? DateTime.FromFileTime(fileTime)
                        : null;
                    if (query.ModifiedDate is null || modified?.Date == query.ModifiedDate)
                        results.Add(new SearchResult(name, fullPath, modified));
                }
            }
            finally
            {
                Everything_Reset();
            }

            return results;
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            throw new InvalidOperationException("Не удалось загрузить Everything64.dll. Восстановите DLL x64 из поставки приложения рядом с EXE.", ex);
        }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [DllImport(Sdk, ExactSpelling = true)]
    private static extern uint Everything_GetMajorVersion();

    [DllImport(Sdk, ExactSpelling = true)]
    private static extern bool Everything_IsDBLoaded();

    [DllImport(Sdk, ExactSpelling = true)]
    private static extern void Everything_Reset();

    [DllImport(Sdk, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern void Everything_SetSearchW(string search);

    [DllImport(Sdk, ExactSpelling = true)]
    private static extern void Everything_SetRequestFlags(uint flags);

    [DllImport(Sdk, ExactSpelling = true)]
    private static extern void Everything_SetSort(uint sort);

    [DllImport(Sdk, ExactSpelling = true)]
    private static extern void Everything_SetMax(uint max);

    [DllImport(Sdk, ExactSpelling = true)]
    private static extern bool Everything_QueryW(bool wait);

    [DllImport(Sdk, ExactSpelling = true)]
    private static extern uint Everything_GetLastError();

    [DllImport(Sdk, ExactSpelling = true)]
    private static extern uint Everything_GetNumResults();

    [DllImport(Sdk, ExactSpelling = true)]
    private static extern IntPtr Everything_GetResultFileNameW(uint index);

    [DllImport(Sdk, ExactSpelling = true)]
    private static extern IntPtr Everything_GetResultPathW(uint index);

    [DllImport(Sdk, ExactSpelling = true)]
    private static extern bool Everything_GetResultDateModified(uint index, out long fileTime);
}
