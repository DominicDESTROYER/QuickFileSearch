# QuickFileSearch

Компактный поиск файлов для Windows x64 по индексу Everything. Поддерживает русскую и английскую раскладки и запросы вроде «вчерашний pdf».

## Установка Everything

1. На [странице загрузок voidtools](https://www.voidtools.com/downloads/) найдите **Everything 1.4.1** и выберите **Download Installer 64-bit**. Версия Lite не поддерживает локальный IPC, который нужен QuickFileSearch.
2. Запустите установщик. Для индексации томов NTFS выберите **Install Everything service**. После установки запустите Everything и дождитесь загрузки индекса.
3. Оставьте Everything работать в фоне. Если QuickFileSearch уже открыт, нажмите в нём `F5`, чтобы повторить подключение.

## Запуск готовой версии

Скачайте [ZIP для Windows x64](https://github.com/DominicDESTROYER/QuickFileSearch/releases/latest), распакуйте архив целиком и откройте `QuickFileSearch.exe`. .NET уже включён в сборку. Оставьте файлы из архива рядом с EXE.

## Сборка и запуск QuickFileSearch

Установите [.NET SDK 10 x64](https://dotnet.microsoft.com/download/dotnet/10.0). Выполните в PowerShell:

```powershell
git clone https://github.com/DominicDESTROYER/QuickFileSearch.git
cd QuickFileSearch
dotnet publish -c Release -r win-x64 --self-contained false -o bin/Release/publish
```

Откройте `bin\Release\publish\QuickFileSearch.exe`. Сохраните остальные файлы сборки рядом с EXE. Если переносите сборку на другой компьютер, установите там [.NET Desktop Runtime 10 x64](https://dotnet.microsoft.com/download/dotnet/10.0) и Everything.

## Поиск

Нажмите `Alt+Space`. Если сочетание занято, приложение попробует `Ctrl+Alt+Space` и покажет действующее сочетание внизу окна. Поиск также открывается двойным щелчком по значку в трее.

| Ввод | Результат |
| --- | --- |
| `договор` | Имена файлов с таким фрагментом |
| `jnxtn` | В том числе имена с «отчет» или «отчёт» |
| `вчерашний pdf` | PDF с датой изменения «вчера» по времени Windows |
| `вчера pdf отчет` | Вчерашние PDF с «отчет» или «отчёт» в имени |

Результаты обновляются по мере ввода. В списке до 100 совпадений, сначала более свежие. `↑` и `↓` выбирают строку, `Enter` открывает файл, `Ctrl+Enter` выделяет его в Проводнике. `Esc` скрывает окно, `F5` обновляет результаты и повторяет подключение к Everything. Для завершения работы выберите **Выход** в меню значка в трее.

Поиск подключается к работающему клиенту через [Everything SDK](https://www.voidtools.com/support/everything/sdk/) и использует [синтаксис фильтров Everything](https://www.voidtools.com/support/everything/search_functions/). Запросы выполняются локально.

## Проверка

На Windows проверены запросы к временному индексу Everything 1.4.1.1032, включая обе раскладки, «отчет» и «отчёт», отсутствие совпадений, даты на границах суток и сообщение при остановленном Everything. С рабочего стола проверены Alt+Space, резервное Ctrl+Alt+Space при занятом Alt+Space, фокус поля ввода, стрелки и Esc. Enter открыл тестовый файл, а Ctrl+Enter выделил его в Проводнике.

## Лицензия

QuickFileSearch распространяется по [лицензии MIT](LICENSE). Библиотека `Everything64.dll` поставляется с [лицензией Everything SDK](vendor/Everything-SDK-LICENSE.txt).
