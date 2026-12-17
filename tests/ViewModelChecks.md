# Проверка состояний ViewModel

Консольные проекты подключают рабочие исходники ViewModel и `CommunityToolkit.Mvvm`. Клиенты 1С, хранилище подключений и список служб заменены тестовыми объектами. Из WinUI подменяется только перечисление `InfoBarSeverity`; разметка, привязки и таймеры страниц требуют отдельной проверки запуском приложения.

Единый запуск всех тестов и проверок состояний из корня репозитория:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\Invoke-Tests.ps1 -Configuration Release
```

Отдельный запуск консольных проверок:

```powershell
dotnet run --project tests/AdminConsoleFor1C.InfobaseStateChecks/AdminConsoleFor1C.InfobaseStateChecks.csproj
dotnet run --project tests/AdminConsoleFor1C.SessionStateChecks/AdminConsoleFor1C.SessionStateChecks.csproj
dotnet run --project tests/AdminConsoleFor1C.ClusterLicenseStateChecks/AdminConsoleFor1C.ClusterLicenseStateChecks.csproj
```

Покрытие (всего 85 сценариев):

- `AdminConsoleFor1C.InfobaseStateChecks` (47 сценариев): общие и составные фильтры, одинаковые UUID на разных серверах, автоматический выбор единственного кластера и его сервера, ошибки и восстановление, сохранение пользовательского выбора, смена профиля во время чтения, прогрессивная загрузка и отмена, предупреждение о несовпадении патч-версии и повторные активации страницы.
- `AdminConsoleFor1C.SessionStateChecks` (29 сценариев): те же правила области «Сервер -> Кластер -> База -> Поиск», кэш снимков, прогрессивная загрузка, отмена, маскирование паролей в ошибках и форматирование строк `ServerSessionRow` (включая нулевой GUID, время CPU, дельты памяти и поля лицензий).
- `AdminConsoleFor1C.ClusterLicenseStateChecks` (9 сценариев): прогрессивная загрузка кластеров и топологии, частичные ошибки, отмена при переключении кластера, сброс фильтров категории и типа в «Лицензиях», сводка, уникальность ключей и форматирование `OccupiedLicenseRow`.

Ошибка любого сценария даёт ненулевой код завершения. Реальные серверы и службы не изменяются.
