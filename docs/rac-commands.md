# Справочник команд `rac` (перенесён перед удалением `RacOneCClusterInventory`)

Класс `RacOneCClusterInventory` и связанные неиспользуемые модели удалены при чистке мёртвого кода (исходная реализация сохранена в истории Git до коммита удаления, последний коммит с ними - `b634409`). Ниже зафиксированы команды `rac.exe`, параметры и замечания, которые использовались в этом коде и пригодятся при реализации экранов подробностей ИБ, переноса баз, кластеров и лицензий.

Во всех примерах первым аргументом передаётся адрес сервера администрирования `ras.exe` (например, `127.0.0.1:<port>`). Для аутентификации администратора кластера (в актуальных клиентах `RacInfobaseClient` / `RacServerSessionClient`) добавляются `--cluster-user=<user>` и `--cluster-pwd=<password>`.

## Общие правила запуска

- Кодировка `stdout`/`stderr`: OEM-кодовая страница Windows (`GetOEMCP()`), провайдер `CodePagesEncodingProvider.Instance`.
- Пароли (`--cluster-pwd`, `--infobase-pwd`, `--db-pwd` и аналогичные флаги `*-pwd`) передаются `rac.exe` через аргументы командной строки - это ограничение самой утилиты `rac.exe` платформы 1С. Консоль маскирует их через `SecretRedactor` и не допускает попадания в UI, логи или сообщения об ошибках; сохранённые пароли шифруются через DPAPI (`CurrentUser`) отдельно от `server-connections.json`.
- Два режима RAS: `LocalManaged` (локальный `ras.exe` в пуле с TTL 3 минуты через `PooledRasSessionFactory`) и `RemoteServer` (прямое обращение `rac.exe` к уже запущенному `host:1545` без локального `ras.exe`).
- Проверка версии агента (`rac agent version`): при совпадении `major.minor.release` и расхождении 4-й цифры патча чтение выполняется с предупреждением (практически это работает в режиме `RemoteServer`, когда локальный `rac.exe` обращается к удалённому `ras` более нового/старого патча; в режиме `LocalManaged` сам `ragent` отклоняет соединение от локального `ras.exe` другой сборки); для мутаций (`infobase create`, `session terminate`) сохраняется строгое совпадение всех четырёх цифр.
- Формат вывода `rac`: блоки `ключ : значение`, разделённые пустой строкой; строковые значения могут быть в двойных кавычках и содержать переносы строк (обрабатывается в `OneCRacOutputParser.ParseObjects`).

## Команды

### Агент и кластеры

- Проверка версии агента (актуально): `rac <ras> agent version`
- Список кластеров: `rac <ras> cluster list` (в `RacOneCClusterInventory` таймаут 6 с; в `TemporaryRasSessionFactory` - 20 с)
- Список рабочих серверов кластера: `rac <ras> server list --cluster=<cluster-uuid>` (таймаут 6 с)
  - Поля ответа: `server`, `agent-host`, `agent-port`, `port-range`, `name`, `using`, `infobases-limit`, `connections-limit`, `cluster-port`.

### Информационные базы

- Краткий список ИБ: `rac <ras> infobase summary list --cluster=<cluster-uuid>`
- Полные сведения об ИБ: `rac <ras> infobase info --cluster=<cluster-uuid> --infobase=<infobase-uuid>` (таймаут 6 с)
  - Поля ответа: `infobase`, `name`, `descr`, `dbms`, `db-server`, `db-name`, `db-user`, `security-level`, `license-distribution`, `sessions-deny`, `scheduled-jobs-deny`, `locale`, `date-offset`.
- Создание или регистрация ИБ (таймаут 2 мин):
  ```text
  rac <ras> infobase create --cluster=<cluster-uuid> [--create-database] \
    --name=<name> --dbms=<MSSQLServer|PostgreSQL|IBMDB2|OracleDatabase> \
    --db-server=<host> --db-name=<db> --locale=<ru_RU> \
    [--db-user=<user>] [--db-pwd=<pwd>] [--descr=<text>] \
    [--date-offset=<0|2000>] [--security-level=<0|1|2>] \
    [--scheduled-jobs-deny=<on|off>] [--license-distribution=<allow|deny>]
  ```
  - Для переноса регистрации ИБ на другой агент без создания БД в СУБД `--create-database` не передаётся.
- Изменение ограничений ИБ (таймаут 20 с):
  ```text
  rac <ras> infobase update --cluster=<cluster-uuid> --infobase=<infobase-uuid> \
    [--sessions-deny=<on|off>] [--scheduled-jobs-deny=<on|off>]
  ```
  - В `RacOneCClusterInventory` при кратковременном разрыве TCP (`10054`, «принудительно разорвал», `forcibly closed`) выполнялся один повтор через 800 мс.
- Удаление регистрации ИБ (таймаут 30 с):
  ```text
  rac <ras> infobase drop --cluster=<cluster-uuid> --infobase=<infobase-uuid> [--drop-database]
  ```
  - Флаги `--drop-database` и `--clear-database` нельзя передавать без явного подтверждения пользователя.

### Сеансы

- Список сеансов кластера или ИБ (таймаут 30 с):
  - `rac <ras> session list --cluster=<cluster-uuid>`
  - `rac <ras> session list --cluster=<cluster-uuid> --infobase=<infobase-uuid>`
  - Замечание: при запросе по конкретной ИБ поле `infobase` в ответе может отсутствовать - в таком случае подставляется известный `infobaseUuid`.
- Сведения о конкретном сеансе (актуально, для перепроверки перед завершением):
  - `rac <ras> session info --cluster=<cluster-uuid> --session=<session-uuid>`
- Завершение сеанса (таймаут 30 с):
  - `rac <ras> session terminate --cluster=<cluster-uuid> --session=<session-uuid> --error-message=<message>`

### Лицензии

- Занятые серверные лицензии рабочих процессов (таймаут 6 с):
  - `rac <ras> process list --cluster=<cluster-uuid> --licenses`
  - Поля: `process`, `pid`, `server`, `port`, `license`, `license-file`.
- Занятые клиентские лицензии сеансов (таймаут 6 с):
  - `rac <ras> session list --cluster=<cluster-uuid> --licenses`
  - Поля: `session`, `session-id`, `user-name`, `host`, `app-id`, `client-license`, `series`, `issued-by-server` (`yes`/`no`), `license-type` (`HASP`/`soft`), `net` (`yes`/`no`), `max-users-all`, `max-users-cur`, `rmngr-pid`, `rmngr-address`, `rmngr-port`, `short-presentation`, `full-presentation`.
