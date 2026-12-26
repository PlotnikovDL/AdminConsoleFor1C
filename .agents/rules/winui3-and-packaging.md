---
trigger: model_decision
description: Особенности WinUI 3, WinUI.TableView, SelectorBar, SettingsCard, ContentDialog, смены темы, InfoBar, повышенного worker, MS SQL бэкапов (Microsoft.Data.SqlClient), Win32-служб и упаковки Inno Setup в AdminConsoleFor1C. Применять при правке XAML, диалогов, таблиц, бэкапов, ElevatedWorker, csproj/slnx и установщика.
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
- Штатный `SelectorBarItem` рисует короткое подчёркивание шириной `16` px. Для подчёркивания во всю ширину вкладки переопределять `ControlTemplate` через `VisualStateGroup x:Name="CombinedStates"` (`UnselectedNormal`, `UnselectedPointerOver`, `UnselectedPressed`, `SelectedNormal`, `SelectedPointerOver`, `SelectedPressed`) и `DisabledStates` (`Enabled`, `Disabled`), а не через стандартные `CommonStates`/`Selected`.
- В `FluentIcons.WinUI` часть значений `Symbol` (например `DatabaseArrowDown`) может не иметь глифа в шрифте и рендериться пустым местом - каждый новый символ иконки проверять на реальном скриншоте окна.
- В `SettingsCard` для длинных полей путей (`TextBox` к файлам, каталогам, UNC) задавать `ContentAlignment="Vertical"` вместе с `HorizontalContentAlignment="Stretch"`, иначе поле обрезается в правой колонке или не растягивается на ширину карточки.
- В `ContentDialog` значение `ContentDialogMaxWidth` по умолчанию равно `548` px, из-за чего широкие моноширинные логи и команды срезаются справа. Для диалогов просмотра логов явно задавать `dialog.Resources["ContentDialogMaxWidth"]` (в пределах `XamlRoot.Size.Width - 64`, например до `820`), ограничивать ширину внутреннего контейнера значением `dialogMaxWidth - 56`, включать `TextWrapping.Wrap` и отключать горизонтальную прокрутку при достаточном внутреннем `Padding`.
- На экранах master-detail с правой панелью подробностей не выбирать автоматически первую строку при открытии раздела и не раскрывать панель одиночным кликом по строке. Одиночный клик только выделяет строку, а панель открывается по двойному клику (`TableView.RowDoubleTapped`), кнопке-переключателю «Подробности» (`AppBarToggleButton` с `Mode=TwoWay`) или из контекстного меню ПКМ (`MenuFlyout`). Пока панель открыта, переключение строк обновляет её содержимое, а закрытие (`×`, повторное нажатие «Подробности» или `Esc`) скрывает панель с сохранением выделения строки.
- Генератор XAML WinUI 3 (`XamlTypeInfo.g.cs`) создаёт активаторы `new T()` для `public`-типов и свойств в сборке `App`, что вызывает ошибку `CS9035` при наличии C# `required`-членов. DTO результатов диалогов (например `ResultRequest`) объявлять `internal` или без `required`.

## Резервное копирование СУБД, `ibcmd` и устойчивость к остановке `rphost`

- Операции прямого доступа к СУБД (SQL-бэкап, `ibcmd`, восстановление) не должны блокироваться, когда `rac infobase info` недоступен (при остановленном `rphost.exe` `rac.exe` ждёт ~5 с и завершается с кодом `-1` без текста ошибки): переводить немой сбой `ReadInfoAsync` в понятную подсказку про `rphost.exe`, автоматически подставлять известные `СУБД / Сервер СУБД / Имя БД / Пользователь` из профилей заданий или `backup-history.json` и оставлять эти три поля доступными для ручного ввода/правки в диалогах бэкапа и восстановления.

- В `.NET 10` пакет `Microsoft.Data.SqlClient` `8.0.0` выделяет Azure-аутентификацию в отдельный пакет (не тянет Azure/MSAL DLL в установщик). При его обновлении держать `System.Security.Cryptography.ProtectedData` и `Microsoft.Bcl.Cryptography` на актуальной версии ветки (`10.0.16`+), иначе всплывают `NU1605`/`NU1903`.
- `BACKUP DATABASE ... TO DISK` не создаёт отсутствующие каталоги на сервере SQL (`Error 3201`, `OS error 3`). Перед запуском вызывать `EXEC master.sys.xp_create_subdir @dir`, подсказывать пользователю штатный каталог через `SERVERPROPERTY('InstanceDefaultBackupPath')`, а для `SqlException.Number == 3201` различать `OS error 3` (нет папки) и `OS error 5` (нет прав записи у учётной записи службы `MSSQLSERVER`).
- MS SQL Server Express (`SERVERPROPERTY('EngineEdition') == 4`) отклоняет `WITH COMPRESSION` (`Error 3098`) - проверять `EngineEdition` заранее и автоматически снимать `COMPRESSION` на Express.
- У не повышенного настольного процесса часто нет прав чтения ACL штатного каталога `MSSQL\Backup` (и доступа к дискам удалённого SQL-хоста), из-за чего `FileInfo.Length` даёт `0`. Итоговый размер `.bak` добирать через `msdb.dbo.backupset` (`COALESCE(compressed_backup_size, backup_size)`) в соединении с `msdb.dbo.backupmediafamily`.
- Сообщения `STATS` через `SqlConnection.InfoMessage` локализованы: русский MS SQL выводит `10 проц. обработано.`, английский - `10 percent processed.`. Регулярное выражение прогресса должно поддерживать оба варианта.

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
- Демо-скриншоты для `docs/screenshots/` и `README.md` снимать только на полностью синтетических данных (временная подмена DI: in-memory настройки/подключения, RFC 5737 IP, фиктивные пути профиля вроде `C:\Users\admin\...`, `SRV-1C-01`, фиктивные `.lic`/HASP) в размере `1600x940` DIP - не оставлять у профилей серверов `Host = "localhost"` (иначе `ServerConnectionPresentation.DisplayName` подставит реальный `Environment.MachineName`), перекрывать `ResolveCurrentWindowsUser()` синтетической учётной записью (`SRV-1C-01\admin`), не публиковать проверочные кадры с реальными хостами, базами, `fe80::` и ФИО. Модальные `ContentDialog` снимать запуском `_ = dialog.ShowAsync()` на `DispatcherQueue` с выдержкой ~850-950 мс, `PrintWindow(..., 0x00000002)` и `dialog.Hide()`. После съёмки удалять PNG-чанки метаданных (`tEXt`/`iTXt`/`zTXt`/`eXIf`), откатывать временные правки в `src/` и сверять SHA-256 `%AppData%\AdminConsoleFor1C\settings.json`.
