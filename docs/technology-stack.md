# Стек и архитектурные ориентиры

Этот документ фиксирует согласованный стек `Центр администрирования 1С` и правила, на которые опираемся при дальнейшем развитии приложения.

Видимое имя приложения: `Центр администрирования 1С`.
Техническое имя проекта, EXE, namespace и winget `PackageIdentifier` остаются латиницей: `AdminConsoleFor1C` / `PlotnikovDL.AdminConsoleFor1C`.

## Базовая платформа

- Тип приложения: нативное Windows desktop-приложение для Windows 11.
- UI: WinUI 3.
- Runtime UI-платформы: Windows App SDK.
- Язык: C#.
- Разметка: XAML.
- Целевая платформа приложения: `net10.0-windows10.0.26100.0`.
- Минимальная версия Windows: `10.0.17763.0` (Windows 10 1809 / Windows Server 2019 и новее).
- Архитектура сборки: `x64`, `win-x64`.
- Nullability и implicit usings включены централизованно через `Directory.Build.props`.
- Версии всех NuGet-пакетов централизованы в `Directory.Packages.props` (`ManagePackageVersionsCentrally=true`).

Текущие версии пакетов (соответствуют релизу `1.4.0`):

- Модульные подпакеты Windows App SDK 1.8 (соответствуют метапакету `1.8.260317003`):
  - `Microsoft.WindowsAppSDK.Base`: `1.8.251216001`.
  - `Microsoft.WindowsAppSDK.DWrite`: `1.8.25122902`.
  - `Microsoft.WindowsAppSDK.Foundation`: `1.8.260222000`.
  - `Microsoft.WindowsAppSDK.InteractiveExperiences`: `1.8.260125001`.
  - `Microsoft.WindowsAppSDK.WinUI`: `1.8.260224000`.
  - Метапакет `Microsoft.WindowsAppSDK` (`1.8.260317003`) и транзитивные `.AI`, `.ML`, `.Widgets`, `.Runtime`, `System.Numerics.Tensors` (подтягивается только через `.ML`) подключены с `ExcludeAssets="all"` и `PrivateAssets="all"`: `CommunityToolkit.WinUI.Controls.SettingsControls`, `FluentIcons.WinUI`, `WinUI.TableView` и `Microsoft.Graphics.Win2D` транзитивно требуют метапакет `Microsoft.WindowsAppSDK >= 1.6`, поэтому фиксация `1.8.260317003` предотвращает откат на 1.6, а исключение ассетов `.Runtime`/`.ML`/`.AI`/`.Widgets` переводит self-contained сборку на покомпонентное копирование без `onnxruntime.dll`, `DirectML.dll`, `NpuDetect`, `Microsoft.Windows.AI.*`, `Microsoft.Windows.Widgets.dll` и `System.Numerics.Tensors.dll`.
- `Microsoft.Windows.SDK.BuildTools`: `10.0.26100.7705`.
- `Microsoft.Windows.SDK.BuildTools.WinApp`: `0.3.1`.
- `CommunityToolkit.Mvvm`: `8.4.2`.
- `CommunityToolkit.WinUI.Controls.SettingsControls`: `8.2.251219`.
- `FluentIcons.WinUI`: `2.1.328`.
- `WinUI.TableView`: `1.4.1` (MIT; используется для интерактивных таблиц кластеров, ИБ, сеансов и лицензий; собрана под `net10.0-windows10.0.19041` аналогично `FluentIcons.WinUI`, совместима с WinAppSDK 1.8.260317003, текст лицензии добавлен в `packaging/licenses/WinUI.TableView.LICENSE.txt`).
- `Microsoft.Extensions.DependencyInjection`: `10.0.14`.
- `System.Security.Cryptography.ProtectedData`: `10.0.10`.

## Библиотечный подход

Стандартные UI и MVVM-паттерны берём из поддерживаемых библиотек, а не пишем заново в каждом экране.

Приоритет источников:

- стандартные WinUI 3 / Windows App SDK controls;
- Windows Community Toolkit для готовых Windows 11 Settings-блоков: `SettingsCard`, `SettingsExpander` и родственные контролы;
- `WinUI.TableView` (MIT) для таблиц с сортировкой, изменением ширины и порядка колонок и копированием (`ClustersPage`, `InfobasesPage`, `SessionsPage`, `LicensesPage`); архивный `CommunityToolkit.WinUI.UI.Controls.DataGrid` не используется;
- `FluentIcons.WinUI` для иконок Fluent UI System Icons вместо ручных glyph-кодов и самодельных SVG;
- `CommunityToolkit.Mvvm` для `ObservableObject`, observable properties и relay commands;
- собственные App-level компоненты только для композиции страниц, адаптивного scaffold и сценариев администрирования 1С.

Если готовый контрол покрывает поведение и визуальный паттерн, используем его. Самописные аналоги библиотечных UI-блоков запрещены. Свой XAML/control пишем только когда нужно связать стандартные блоки в доменный сценарий 1С, добавить недостающую адаптивную композицию или явно зафиксировать приложение-специфичный контракт.

## UI и Windows 11

Интерфейс должен ощущаться продолжением Windows 11 Settings: спокойные списки, понятные карточки, стандартные WinUI-контролы, минимум декоративного шума.

Основные контролы и паттерны:

- `NavigationView` - основная левая навигация по разделам приложения.
- `BreadcrumbBar` - вложенность внутри разделов: например `Информационные базы > tradeCRM > Перенос`.
- `InfoBar` - ошибки, предупреждения и результат выполнения действий.
- `CommandBar`, `AppBarButton`, обычные `Button` с иконками - действия страницы и карточек.
- `ToggleSwitch` - двоичные состояния: вход пользователей, регламентные задания.
- `ContentDialog` - подтверждения и короткие мастера.
- `Expander` - редкие технические подробности, которые не нужны постоянно.
- `ListView`, `ItemsRepeater` или `TreeView` - списки и иерархии служб, кластеров, баз и сеансов.
- `SettingsCard`, `SettingsExpander` из Windows Community Toolkit - основной building block для строк и групп в стиле Windows 11 Settings.
- `FluentIcon` из `FluentIcons.WinUI` - основной источник иконок разделов, карточек и команд.

Цвета статусов должны быть сдержанными:

- `Работает` - зеленый акцент без яркой заливки.
- `Остановлен` - нейтральный серый.
- `Без службы` - нейтральный информационный статус, без ощущения ошибки.
- Ошибки показываются через `InfoBar` и красный системный стиль, а не постоянной агрессивной окраской карточек.

## Разделы приложения

Целевая навигация (сгруппирована в `NavigationView` на верхний «Обзор», группу «Инфраструктура 1С» и группу «Этот компьютер»):

- `Обзор` (`OverviewPage`, `OverviewPageViewModel`, `OverviewHealthEvaluator`, `WindowStatusIconUpdater`) - стартовый экран сводного состояния всей инфраструктуры 1С: карточка здоровья с живой иконкой приложения (синхронизируется с `TitleBar.IconSource` и верхним правым бейджем панели задач Windows 11 через `ITaskbarList3.SetOverlayIcon`), список пунктов внимания с прямым переходом к решению, 4 карточки разделов и полоса частых действий.
- Группа **«Инфраструктура 1С»**: `Кластеры`, `Информационные базы`, `Резервные копии`, `Сеансы`, `Лицензии`.
- Группа **«Этот компьютер»**: `Службы`, `Процессы`.
- В подвале: `Настройки`.

Подробно по рабочим разделам:

- `Службы` - локальные службы Windows, агент сервера, управление запуском, остановкой и перезапуском, основные параметры службы и свёрнутый блок «Технические подробности».
- `Процессы` - процессы 1С (`ragent.exe`, `rmngr.exe`, `rphost.exe`, `ras.exe`, `dbgs.exe`, `crserver.exe`, `ibsrv.exe`), PID, роли, порты (IPv4 и IPv6), RAM, CPU %, время работы, фильтр, сортировка и параметры запуска.
- `Кластеры` - просмотр кластеров (`rac cluster list` / `cluster info`, только чтение) с быстрыми переходами в «Базы кластера», «Сеансы кластера» и «Лицензии кластера»; для выбранного кластера - вкладки `SelectorBar` «Рабочие серверы» (`server list`), «Менеджеры» (`manager list`), «Рабочие процессы» (`process list`, включая `available-perfomance` и память в КиБ) и «Параметры» на `WinUI.TableView`.
- `Информационные базы` - таблица ИБ на `WinUI.TableView` (компактные однострочные строки без дубля адреса сервера, фоновая догрузка блокировок и СУБД через `rac infobase info`, выбор колонок, контекстное меню ПКМ, сворачиваемый `InfoBar` ошибок подключения с копированием), ручная панель подробностей (`rac infobase info`), редактирование параметров ИБ (`rac infobase update`), перенос регистрации между кластерами без пересоздания БД, запуск 1С и копирование строки `Srvr/Ref`, быстрое управление блокировками и удаление регистрации ИБ, сценарий «Подготовить к обновлению» (со встроенным шагом резервной копии), переход к сеансам и созданию заданий резервного копирования, создание пустой серверной базы.
- `Резервные копии` - «Центр резервного копирования» с 4 вкладками `SelectorBar` (**«Задания»**, **«Базы»**, **«История и файлы»**, **«Настройки»**) и бейджем проблемных заданий в `NavigationView`:
  - сохранённые профили заданий (`%AppData%\AdminConsoleFor1C\backup-jobs.json`, без паролей) с нативной интеграцией в Планировщик заданий Windows (COM `Schedule.Service`, папка `\AdminConsoleFor1C`, режимы `InteractiveToken` и `StoredPassword` под текущим пользователем Windows с совместимостью с `DPAPI CurrentUser`) и консольным headless-режимом `AdminConsoleFor1C.App.exe --backup-run --job-id <guid>` без собственной Windows-службы;
  - SQL-бэкапы MS SQL Server (`Microsoft.Data.SqlClient 8.0.0`, `COPY_ONLY`/`COMPRESSION`/`CHECKSUM`/`RESTORE VERIFYONLY`, автопропуск `COMPRESSION` на Express) и PostgreSQL (`pg_dump -Fc`, `pg_restore --list`), а также выгрузки `.dt` через `ibcmd` (пароль СУБД через STDIN, изолированный `--data`, блокировка ИБ через `rac` со снятием в `finally`);
  - автоматическая ротация старых копий (хранить `N` копий или `N` дней, раздельно по форматам, строго после успешного создания новой копии, минимум 1 копия сохраняется всегда) и запись итогов в Журнал событий Windows (`Application`, источник `AdminConsoleFor1C`, Event ID `101`-`120`).
- `Сеансы` - таблица активных сеансов на `WinUI.TableView` (компактные строки `36` px, 9 колонок по умолчанию, выбор колонок, контекстное меню ПКМ) с диагностическими колонками (`rac session list` + `rac session list --licenses`), быстрыми фильтрами со счётчиками, правой панелью подробностей, единым флажком «Выбрать все», сворачиваемым `InfoBar` ошибок подключения, сохранением выделения при автообновлении и массовым завершением сеансов с пресетами причины и предупреждениями для `Designer` и `BackgroundJob`.
- `Лицензии` - просмотр доступных и занятых лицензий (только чтение) с двумя вкладками `SelectorBar`:
  - **«Доступные и остаток»** (по умолчанию) - сканирование локальных файлов программных лицензий `.lic` (`C:\ProgramData\1C\licenses`, `1cv8\conf`, дополнительные каталоги из `AppSettings`; без сохранения и логирования PIN-кодов и цифровой подписи), чтение аппаратных ключей HASP через локальный Sentinel Admin Control Center (`http://127.0.0.1:1947/_int_/tab_dev.html` и `tab_feat.html` при запущенной службе `hasplms`, с фильтрацией `DEMOMA`/`placeholder` и откатом на активные USB-устройства Windows PnP), группировка удалённых пулов из `rac`, подсчёт `Всего / Занято / Осталось` (включая комбинированные лицензии для разработчиков без вычитания серверной лицензии из клиентских мест и локальные ключи на станцию `1 ПК`), индикация срока действия, сводка, фильтры по источнику/серверу, типу и поиск, панель подробностей с переходом «Показать занятые».
  - **«Занятые»** - серверные (`rac process list --licenses`) и клиентские (`rac session list --licenses` в паре с `session list` и `infobase summary list`) лицензии: сводка по выбранной области (всего, клиентские, серверные, программные, HASP, выданы сервером), фильтры по серверу, кластеру, категории, типу, поиск, фильтр по выбранному пулу, таблица `WinUI.TableView` и панель подробностей (`full-presentation`, `license-file`/`full-name`, `series`, `rmngr`, `net`, `max-users-cur`/`all`, `issued-by-server`).
- `Настройки` - тема оформления (системная, светлая, тёмная), интервалы автообновления (данные кластера и процессы), таймауты запуска RAS / команд `rac` / создания ИБ и TTL пула RAS, дополнительные каталоги `1cv8`, открытие папки логов и настроек, сброс настроек, сведения «О программе», а также автоматическая и ручная проверка, скачивание и установка обновлений с GitHub Releases (с проверкой SHA-256).

Важное правило: карточки слева остаются навигационным списком и показывают только минимум для выбора. Подробности, команды и опасные действия живут в правой области или на отдельной странице.

## Архитектура проекта

Слои проекта:

- `AdminConsoleFor1C.Core` - доменные модели 1С, разбор командных строк, результат парсинга `rac`.
- `AdminConsoleFor1C.Application` - интерфейсы сценариев и портов приложения.
- `AdminConsoleFor1C.Infrastructure` - Windows Services, процессы, запуск `rac/ras`, обработчик повышенных команд `ElevatedWorkerCommandRunner`, интеграции с ОС и 1С.
- `AdminConsoleFor1C.App` - единое WinUI 3 приложение (`AdminConsoleFor1C.App.exe`), XAML, view models, пользовательские сценарии и собственный `Program.cs` (`DISABLE_XAML_GENERATED_MAIN`) с режимом `--elevated-worker`.
- `tests` - автоматические тесты (`xUnit`) и 3 консольных проекта проверки состояний ViewModel (`InfobaseStateChecks`, `SessionStateChecks`, `ClusterLicenseStateChecks`).

Правило зависимостей: UI вызывает сценарии через application/infrastructure-слой, а доменные модели не должны зависеть от WinUI, Windows Services или файловой системы.

## Администрирование 1С

Основные источники данных:

- Windows Services API - список и управление службами агента сервера 1С.
- Windows process inventory - процессы `ragent.exe`, `rmngr.exe`, `rphost.exe`, `dbgs.exe`, `ras.exe`, `crserver.exe`, `ibsrv.exe`.
- `rac.exe` - кластеры, рабочие серверы, информационные базы, сеансы, занятые лицензии.
- Локальные источники лицензий - текстовые метаданные файлов `.lic` (только чтение, без сохранения PIN-кодов и подписей), Sentinel Admin Control Center (`http://127.0.0.1:1947`, служба `hasplms`) и Windows PnP (резервное обнаружение активных USB-ключей HASP).
- `ras.exe` - сервер администрирования: в режиме `LocalManaged` запускается локально и переиспользуется из пула (по умолчанию TTL 3 минуты, настраивается в «Настройках», привязка к Windows Job Object с завершением при закрытии приложения); в режиме `RemoteServer` утилита `rac.exe` подключается напрямую к уже запущенному удалённому `ras` (`host:1545`) без запуска локального `ras.exe`.

Операции с ИБ:

- создание регистрации ИБ через `rac infobase create`;
- изменение ограничений ИБ;
- завершение сеансов;
- перенос регистрации ИБ на другой агент 1С без переноса данных СУБД;
- удаление старой регистрации ИБ без `--drop-database` и без `--clear-database`, если пользователь явно не согласовал опасный сценарий.

## Повышенные действия

Все операции, требующие прав администратора, выполняются через дочерний повышенный процесс того же исполняемого файла `AdminConsoleFor1C.App.exe --elevated-worker ...` (отдельный проект `AdminConsoleFor1C.ElevatedWorker` и папка `ElevatedWorker\` удалены в `1.3.0`, чтобы не дублировать среду .NET). При первом аргументе `--elevated-worker` точка входа `Program.cs` вызывает `ElevatedWorkerCommandRunner.RunAsync` на потоке пула (MTA) **до** инициализации WinUI/XAML, не создавая GUI-окно:

- регистрация службы Windows;
- запуск, остановка и перезапуск службы;
- удаление службы;
- будущие действия, меняющие системные настройки.

Если приложение уже запущено с правами администратора, операции со службами выполняются напрямую без повторного UAC. При обычном запуске по умолчанию используется разовый elevated worker на каждую операцию; дополнительно доступен опциональный сессионный elevated worker (общий защищённый именованный канал с проверкой PID и автоматическим завершением при выходе приложения или после простоя). Обычный UI-процесс не должен незаметно требовать постоянного запуска от администратора.

## Хранение данных

Именование без пробелов:

- EXE: `AdminConsoleFor1C.App.exe`.
- Техническая папка: `AdminConsoleFor1C`.

Сохранённые подключения находятся в `%AppData%\AdminConsoleFor1C\server-connections.json`, профили заданий резервного копирования - в `%AppData%\AdminConsoleFor1C\backup-jobs.json` (оба файла без паролей). Автоматически обнаруженные локальные службы не сохраняются, пока пользователь явно не сохранит подключение.

Опционально (по флажку «Запомнить пароль») пароли администратора кластера и администратора ИБ шифруются через Windows DPAPI (`CurrentUser`) и сохраняются отдельно в `%LocalAppData%\AdminConsoleFor1C\credentials.dat`, а пароли СУБД и администратора ИБ для резервного копирования - в `%LocalAppData%\AdminConsoleFor1C\backup-credentials.dat`. Журнал запусков бэкапов хранится в `%LocalAppData%\AdminConsoleFor1C\backup-history.json` (с межпроцессным `Mutex` между GUI и `--backup-run`). Ограничение самой `rac.exe` сохраняется: пароли передаются ей аргументами командной строки (в UI, ошибках и логах они маскируются через `SecretRedactor`).

Результаты действий с повышенными правами передаются через локальный именованный канал.

Пользовательские настройки и состояние интерфейса хранятся в `%AppData%\AdminConsoleFor1C\settings.json` (атомарная запись через временный файл, устойчивость к повреждённому или частично некорректному JSON с сохранением резервной копии `.corrupt.bak` и откатом к значениям по умолчанию). Пароли в этот файл не записываются; в нём хранятся тема оформления, интервалы автообновления, таймауты RAS/rac и TTL пула, дополнительные каталоги `1cv8`, последний открытый раздел, а также размер, позиция и состояние главного окна.

Диагностические журналы с ротацией (с маскированием секретов) пишутся в `%LocalAppData%\AdminConsoleFor1C\Logs`.

## Установка и распространение

Основные форматы публичной поставки (оба автономные, unpackaged, self-contained; .NET и модульный Windows App SDK входят в комплект, оставлены только локали `ru-RU` и `en-us`, `PublishReadyToRun=False`, `PublishTrimmed=False`):

- EXE-установщик Inno Setup (`AdminConsoleFor1C-<версия>-win-x64-setup.exe` + `.sha256`).
- Portable ZIP-архив (`AdminConsoleFor1C-<версия>-win-x64-portable.zip` + `.sha256`).

Для очистки старых локальных сборок в `artifacts\release` предусмотрен скрипт `scripts\Clear-OldReleases.ps1` (по умолчанию `-Keep 3`, поддерживает `-WhatIf`).

Сборка MSIX сохранена как дополнительный вариант. Самоподписанный MSIX предназначен для тестирования и не используется в публичном каталоге WinGet.

Текущие EXE-сборки не подписаны доверенным сертификатом; для публичных OSS-релизов планируется рассмотреть подписание через `SignPath.io`.

Целевой канал распространения:

- GitHub Releases - публикация EXE-установщика, portable ZIP и файлов `.sha256`.
- winget - установка через Windows Package Manager.
- UniGetUI - установка через доступный источник winget.

Идея: пользователь должен находить приложение как обычный Windows-инструмент, устанавливать одной командой или через GUI, а не запускать набор скриптов.

## Рабочий процесс разработки

Основная команда запуска в разработке:

```powershell
dotnet run --project src\AdminConsoleFor1C.App\AdminConsoleFor1C.App.csproj --launch-profile "Центр администрирования 1С (Package)"
```

Проверка перед UI-коммитом:

```powershell
dotnet build AdminConsoleFor1C.slnx
```

После сборки нужно запустить приложение и визуально проверить основной экран, диалоги и состояния ошибок.

Коммиты пишутся на русском языке, в прошедшем времени.

## Официальные ориентиры

- Windows app design: https://learn.microsoft.com/en-us/windows/apps/design/
- Design basics for Windows apps: https://learn.microsoft.com/en-us/windows/apps/design/basics/
- Windows App SDK: https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/
- WinUI 3: https://learn.microsoft.com/windows/apps/winui/winui3/
- WinUI controls and patterns: https://learn.microsoft.com/en-us/windows/apps/develop/ui/controls/
- NavigationView: https://learn.microsoft.com/en-us/windows/apps/develop/ui/controls/navigationview
- App settings guidelines: https://learn.microsoft.com/en-us/windows/apps/design/app-settings/guidelines-for-app-settings
- MSIX app packages: https://learn.microsoft.com/en-us/windows/msix/overview
- Windows Package Manager manifests: https://learn.microsoft.com/en-us/windows/package-manager/package/manifest
- Fluent 2 design system: https://fluent2.microsoft.design/
