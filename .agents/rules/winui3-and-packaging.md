---
trigger: model_decision
description: Особенности WinUI 3, WinUI.TableView, смены темы, InfoBar, повышенного worker, Win32-служб и упаковки Inno Setup в AdminConsoleFor1C. Применять при правке XAML, диалогов, таблиц, ElevatedWorker, csproj/slnx и установщика.
---

# Подводные камни WinUI 3 и упаковки

Ниже собраны только неочевидные ограничения, которые не продублированы в `docs/ui-guidelines.md` и `docs/technology-stack.md`.

## `WinUI.TableView` (1.4.1)

- `TableViewTemplateColumn` создаётся с `CanSort = false` - задавать `CanSort="True"` явно.
- Встроенный `GetCellsContent` пропускает колонки, не унаследованные от `TableViewBoundColumn`, при `Ctrl+C` - обрабатывать `CopyToClipboard` через `column.GetClipboardContent(item)`.
- Внешний флажок «Выбрать все» дублирует встроенный угловой флажок заголовка (скрывать встроенный или использовать один) и требует перехвата `KeyDown` для `Ctrl+C` / `Ctrl+Shift+C`, когда фокус на нём.

## Тема оформления и стандартные контролы

- `ContentDialog` размещается в `PopupRoot` вне `RootGrid` - при переключении `RootGrid.RequestedTheme` явно копировать `RequestedTheme` из `XamlRoot.Content` в каждый диалог.
- На XAML-наследниках `ContentDialog` указывать `Style="{StaticResource DefaultContentDialogStyle}"` для скруглённых углов и корректного тёмного затемнения фона.
- В конвертерах значений не вызывать `Application.Current.Resources.TryGetValue(...)` для кистей темы (значение фиксируется по теме ОС) - привязывать `Style` с `{ThemeResource}`.
- Нажатие встроенной кнопки закрытия `InfoBar` записывает локальное `IsOpen = false` и навсегда перебивает `OneWay`-привязку (панель больше не открывается). Ставить `IsClosable="False"` либо синхронизировать `IsOpen` императивно через `Loaded`/`PropertyChanged` и событие `Closed` (`InfoBarCloseReason.CloseButton`).
- Прямое присваивание `ToggleButton.IsChecked` в обработчике клика аналогично перебивает `OneWay`-привязку.
- При переопределении кистей в `ThemeDictionaries` словаря, подключённого после `XamlControlsResources`, тёмная тема WinUI 3 хранится под `x:Key="Default"`. Если не задать явный `x:Key="HighContrast"`, в режиме высокой контрастности WinUI 3 возьмёт `Default` и перебьёт системные цвета тёмными - всегда добавлять явный `<ResourceDictionary x:Key="HighContrast">` с привязкой к динамическим системным цветам (`{ThemeResource SystemColorHighlightTextColor}`, `SystemColorHighlightColor`) по актуальному `generic.xaml` Windows App SDK.
- Для блокировки полей формы в `ContentDialog` на время операции или после завершения не полагаться на `Panel.IsHitTestVisible = false` (контролы остаются доступны с клавиатуры по `Tab`). Оборачивать форму в `ContentControl` (`IsTabStop="False"`, `HorizontalAlignment="Stretch"`, `HorizontalContentAlignment="Stretch"`) и переключать его `IsEnabled`.

## Повышение прав, завершение работы, Win32 и сборка

- `ProcessStartInfo.EnvironmentVariables` выбрасывает `InvalidOperationException` при `UseShellExecute = true` (`runas`), а UAC создаёт новый блок окружения - не передавать `DOTNET_ROOT` и другие переменные через `runas`.
- Результаты повышенного worker передавать через защищённый именованный канал с проверкой PID, а не через `--result`-файлы в доступном пользователю `%LocalAppData%`.
- NativeAOT несовместим с повышенным worker, пока он использует `System.Management` (WMI/COM) и рефлексивный `System.Text.Json`.
- `<SatelliteResourceLanguages>` не удаляет нативные папки `.mui` Windows App SDK - чистить их отдельным post-publish target.
- При удалении или переименовании файлов/локалей между версиями обновлять секцию `[InstallDelete]` в `packaging/AdminConsoleFor1C.iss` (`Type: files` и `dirifempty` для удалённых папок локалей), иначе обновление Inno Setup оставит старые файлы на диске.
- Не ждать синхронно `async`-закрытие канала внутри `Window.Closed` на `DispatcherQueue` UI без `ConfigureAwait(false)` и `Task.Run(...).Wait(timeout)` (риск взаимной блокировки).
- Win32 `ChangeServiceConfigW`: для gMSA (`DOMAIN\svc$`) передавать `lpPassword = null`, для встроенных учётных записей (`LocalSystem`, `NetworkService`, `LocalService`) - пустую строку `""`.
- Вспомогательные `AnyCPU`-проекты, собираемые из `Platform=x64`, подключать через `ProjectReference` с `ReferenceOutputAssembly="false" SetPlatform="Platform=AnyCPU"`, а не через `<MSBuild>` в `AfterTargets="Build"` (избегает двойной сборки и `MSB4126`).
- Для релизов `AdminConsoleFor1C` штатно используется `PublishReadyToRun=False` (задано в `AdminConsoleFor1C.App.csproj` с `1.3.0` для экономии ~50 MB): запускать `scripts\Build-Release.ps1` без переопределения `-PublishReadyToRun`.
- Скрипт `scripts\Test-ExeInstallation.ps1` принимает только изолированные установщики `AdminConsoleFor1C-InstallationTest-<ver>-win-x64-setup.exe` (собираются через `scripts\Build-ExeInstaller.ps1 -InstallationTest`, не затрагивают `C:\Program Files\AdminConsoleFor1C`) и проверяет хэш только `server-connections.json` - перед запуском отдельно сохранять и восстанавливать `%AppData%\AdminConsoleFor1C\settings.json`.
- Демо-скриншоты для `docs/screenshots/` и `README.md` снимать только на полностью синтетических данных (временная подмена DI: in-memory настройки/подключения, RFC 5737 IP, фиктивные пути профиля вроде `C:\Users\admin\...`, `SRV-1C-01`, фиктивные `.lic`/HASP) в размере `1600x940` DIP; не публиковать проверочные кадры с реальными хостами, базами, `fe80::` и ФИО. После съёмки удалять PNG-чанки метаданных (`tEXt`/`iTXt`/`zTXt`/`eXIf`), откатывать временные правки в `src/` и сверять SHA-256 `%AppData%\AdminConsoleFor1C\settings.json`.
