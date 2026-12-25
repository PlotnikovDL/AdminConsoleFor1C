# Справочник команд `rac`, файлов `.lic` и Sentinel LDK ACC

Ниже зафиксированы команды `rac.exe`, параметры, форматы ответов и особенности совместимости платформ 1С `8.3` и `8.5`, а также локальные источники лицензий (`.lic` и Sentinel LDK Admin Control Center), используемые в `AdminConsoleFor1C`.

Во всех примерах первым аргументом передаётся адрес сервера администрирования `ras.exe` (например, `127.0.0.1:<port>`). Для аутентификации администратора кластера (в актуальных клиентах `RacInfobaseClient`, `RacServerSessionClient`, `RacClusterClient`, `RacLicenseClient`) добавляются `--cluster-user=<user>` и `--cluster-pwd=<password>` (только для команд, принимающих эти параметры).

## Общие правила запуска

- Кодировка `stdout`/`stderr`: OEM-кодовая страница Windows (`GetOEMCP()`), провайдер `CodePagesEncodingProvider.Instance`.
- Пароли (`--cluster-pwd`, `--infobase-pwd`, `--db-pwd` и аналогичные флаги `*-pwd`) передаются `rac.exe` через аргументы командной строки - это ограничение самой утилиты `rac.exe` платформы 1С. Консоль маскирует их через `SecretRedactor` и не допускает попадания в UI, логи или сообщения об ошибках; сохранённые пароли шифруются через DPAPI (`CurrentUser`) отдельно от `server-connections.json`.
- Два режима RAS: `LocalManaged` (локальный `ras.exe` в пуле с TTL 3 минуты через `PooledRasSessionFactory`) и `RemoteServer` (прямое обращение `rac.exe` к уже запущенному `host:1545` без локального `ras.exe`).
- Проверка версии RAS (`rac agent version`): возвращает версию самого `ras`, а не `ragent`; команда появилась в 1С `8.3.16` (на неизвестную подкоманду реальный `rac.exe` завершается с кодом `0` и печатает справку в `stdout`). `RacAgentVersionValidator` запускает `rac agent version` только в режиме `RemoteServer` для платформ `>= 8.3.16`. В режиме `LocalManaged` (версии локальных `rac.exe` и `ras.exe` уже проверены через `FileVersionInfo` в `TemporaryRasSessionFactory.GetPlatformVersion`, а несовпадение с удалённым `ragent` отклоняется на первой рабочей команде, например `cluster list`) и для платформ `< 8.3.16` (включая `RemoteServer`) проверка пропускается - это убирает лишний запуск `rac.exe` на каждом запросе, но в `RemoteServer` для `< 8.3.16` не позволяет заранее проверить расхождение патча удалённого `ras`. Когда проверка выполняется (`RemoteServer`, `>= 8.3.16`), при совпадении `major.minor.release` и расхождении 4-й цифры патча чтение выполняется с предупреждением, а для мутаций (`infobase create`, `infobase update`, `infobase drop`, `session terminate`) требуется строгое совпадение всех четырёх цифр.
- Формат вывода `rac`: блоки `ключ : значение`, разделённые пустой строкой; строковые значения могут быть в двойных кавычках и содержать переносы строк (обрабатывается в `OneCRacOutputParser.ParseObjects`).
- Команда `ras cluster --port` не имеет флага для указания bind-адреса.
- При запуске локального `ras.exe` в `LocalManaged` (`TemporaryRasSessionFactory.BuildRasArguments`) нельзя передавать флаги `--monitor-*` (`--monitor-port`, `--monitor-address`, `--monitor-base`): флаг `--monitor-port` появился в 1С `8.3.25` (HTTP-шлюз OpenMetrics) и не даёт запуститься более ранним `ras.exe` (например, `8.3.15`-`8.3.24`). Без флагов `--monitor-*` `ras.exe` (`8.3.25+`) не запускает шлюз мониторинга и не занимает порт `1555`.

## Команды

### Агент, кластеры, серверы, менеджеры и процессы

Проверено на реальном `rac.exe` платформ 8.3 (8.3.27.2214) и 8.5 (8.5.1.1529):

- Проверка версии RAS (с `8.3.16`; возвращает версию самого `ras`, а не `ragent`): `rac <ras> agent version`
- Список кластеров: `rac <ras> cluster list` (без `--cluster-user`)
- Сведения о кластере: `rac <ras> cluster info --cluster=<cluster-uuid>`
  - Важно: `cluster info` принимает только `--cluster=<uuid>` (без `--cluster-user` / `--cluster-pwd`).
  - Поля ответа (совпадают для `cluster list` и `cluster info`): `cluster`, `host`, `port`, `name`, `expiration-timeout` (с), `lifetime-limit` (с), `max-memory-size` (КиБ), `max-memory-time-limit` (с), `security-level` (`0`/`1`/`2`), `session-fault-tolerance-level`, `load-balancing-mode` (`performance`/`memory`), `errors-count-threshold` (%), `kill-problem-processes` (`1`/`0`), `kill-by-memory-with-dump` (`1`/`0`), `allow-access-right-audit-events-recording` (`1`/`0`), `ping-period` (мс), `ping-timeout` (мс), `restart-schedule`.
- Список рабочих серверов кластера: `rac <ras> server list --cluster=<cluster-uuid>` (с опциональной аутентификацией администратора кластера)
  - Поля ответа: `server`, `agent-host`, `agent-port`, `port-range`, `name`, `using` (`main`/`normal`), `dedicate-managers` (`all`/`none`), `infobases-limit`, `memory-limit` (КиБ), `connections-limit`, `safe-working-processes-memory-limit` (байты), `safe-call-memory-limit` (байты), `cluster-port`, `critical-total-memory` (байты), `temporary-allowed-total-memory` (байты), `temporary-allowed-total-memory-time-limit` (с), `service-principal-name`, `restart-schedule`.
- Список менеджеров кластера: `rac <ras> manager list --cluster=<cluster-uuid>` (с опциональной аутентификацией)
  - Поля ответа: `manager`, `pid`, `using` (`main`/`normal`), `host`, `port`, `descr`.
- Список рабочих процессов кластера: `rac <ras> process list --cluster=<cluster-uuid>` (с опциональной аутентификацией)
  - Поля ответа: `process`, `host`, `port`, `pid`, `turned-on` (`yes`/`no`), `running` (`yes`/`no`), `started-at`, `use` (`used`/`unused`), `available-perfomance` (официальная опечатка 1С без буквы `r`, подтверждена в 8.3 и 8.5; парсер также принимает `available-performance`), `capacity`, `connections`, `memory-size` (КиБ, соответствует `PrivateMemorySize64 / 1024`), `memory-excess-time` (с), `selection-size`, `avg-call-time` (с), `avg-db-call-time` (с), `avg-lock-call-time` (с), `avg-server-call-time` (с), `avg-threads`, `reserve` (`yes`/`no`).

### Информационные базы

- Краткий список ИБ: `rac <ras> infobase summary list --cluster=<cluster-uuid>`
  - Обращается только к `rmngr` и возвращает лишь `infobase`, `name`, `descr` - без блокировок (`sessions-deny`, `scheduled-jobs-deny`) и параметров СУБД. Пакетной команды `infobase list` в `rac.exe` нет.
- Полные сведения об ИБ: `rac <ras> infobase info --cluster=<cluster-uuid> --infobase=<infobase-uuid>` (таймаут 6 с)
  - Поля ответа: `infobase`, `name`, `descr`, `dbms`, `db-server`, `db-name`, `db-user`, `security-level`, `license-distribution`, `sessions-deny`, `scheduled-jobs-deny`, `locale`, `date-offset`.
  - В платформе 8.3 поля `date-offset` и `locale` могут отсутствовать в ответе.
  - Команда обращается к рабочему процессу `rphost`: если на кластере 1С (подтверждено на `8.5.1.1529`) рабочий процесс остановлен (`running : no`), `infobase info` ждёт ~5 с и завершается с кодом `-1` и пустым выводом.
  - При фоновом дочитывании сведений по списку баз опрашивать `infobase info` последовательно (`maxConcurrency = 1` на сервер) внутри одной сессии `ras.exe` с прогрессивным обновлением строк и остановкой опроса сервера после `2` подряд транспортных или пустых сбоев `rphost` (продолжая обход при диагностических ошибках авторизации конкретной ИБ), чтобы не упираться в `infobases-limit` (по умолчанию `8`) и не провоцировать создание лишних `rphost`.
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
- Изменение параметров и ограничений ИБ (таймаут 20 с):
  ```text
  rac <ras> infobase update --cluster=<cluster-uuid> --infobase=<infobase-uuid> \
    [--descr=<text>] [--dbms=<MSSQLServer|PostgreSQL|IBMDB2|OracleDatabase>] \
    [--db-server=<host>] [--db-name=<db>] [--db-user=<user>] [--db-pwd=<pwd>] \
    [--license-distribution=<allow|deny>] \
    [--sessions-deny=<on|off>] [--scheduled-jobs-deny=<on|off>] \
    [--denied-from=<iso>] [--denied-to=<iso>] [--denied-message=<text>] \
    [--denied-parameter=<param>] [--permission-code=<code>]
  ```
  - Передаются только изменённые параметры; флаг `--db-pwd` передаётся только при явной смене пароля СУБД и маскируется через `SecretRedactor`.
  - **Ограничение `rac` (проверено в `8.3.27.2214` и `8.5.1.1529`):** `infobase update` не поддерживает `--security-level` (флаг доступен только в `infobase create`). Для смены уровня безопасности используется перенос регистрации (`infobase create` без `--create-database`).
  - При кратковременном разрыве TCP (`10054`, «принудительно разорвал», `forcibly closed`) выполняется один повтор через 800 мс.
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
  - **Важно:** `rac session list --licenses` возвращает только срез полей лицензии и опускает `infobase`, `session-id`, метки времени, блокировки, CPU/RAM/длительность, `client-ip` и `process`. Нельзя заменять им `session list` - нужно объединять результаты обеих команд по UUID без учёта регистра (запрос `--licenses` выполнять в режиме best-effort).
  - Особенности полей: счётчик называется `cpu-time-total` (поля `cpu-time-all` нет); `memory-last-5min` может быть отрицательным (дельта со знаком); даты и время могут требовать разбора с учётом культуры `ru-RU`.
- Сведения о конкретном сеансе (актуально, для перепроверки перед завершением):
  - `rac <ras> session info --cluster=<cluster-uuid> --session=<session-uuid>`
- Завершение сеанса (таймаут 30 с):
  - `rac <ras> session terminate --cluster=<cluster-uuid> --session=<session-uuid> --error-message=<message>`

### Лицензии

Проверено на реальном `rac.exe` 8.3 и 8.5 (`RacLicenseClient`, только чтение, с опциональной аутентификацией администратора кластера):

- Занятые серверные лицензии рабочих процессов:
  - `rac <ras> process list --cluster=<cluster-uuid> --licenses`
  - Актуальные поля (8.3 / 8.5): `process`, `host`, `port`, `pid`, `full-name` (обычно URI файла лицензии `file://...lic`), `series`, `issued-by-server` (`yes`/`no`), `license-type` (`soft`/`HASP`), `net` (`yes`/`no`), `max-users-all`, `max-users-cur`, `rmngr-address`, `rmngr-port`, `rmngr-pid`, `short-presentation`, `full-presentation`. Также поддерживаются запасные поля `server`, `license`, `server-license`, `license-file`. Если лицензий нет, вывод пустой.
- Занятые клиентские лицензии сеансов:
  - `rac <ras> session list --cluster=<cluster-uuid> --licenses`
  - Поля: `session`, `user-name`, `host`, `app-id`, `full-name`, `series`, `issued-by-server` (`yes`/`no`), `license-type` (`HASP`/`soft`), `net` (`yes`/`no`), `max-users-all`, `max-users-cur`, `rmngr-pid`, `rmngr-address`, `rmngr-port`, `short-presentation`, `full-presentation` (и запасные `session-id`, `infobase`, `client-license`, `license-file`).
  - Замечания:
    - Команда `session list --licenses` опускает `session-id`, `infobase` и `client-ip`, поэтому при наличии занятых клиентских лицензий `RacLicenseClient` дополнительно читает `session list` и `infobase summary list` для обогащения сведений о владельце и базе. На пустых кластерах без клиентских лицензий эти дополнительные запросы не выполняются.
    - При получении лицензии на стороне клиента (`issued-by-server : no`) `rmngr-address` пуст, а `rmngr-port` равен `0` (трактуется как отсутствие порта).
    - Парсер поддерживает как одноблочный формат (`session`/`process` и поля лицензии в одном блоке), так и несколько блоков лицензий подряд для одного владельца (последующие блоки без повторения `session`/`process`).

### Локальные лицензии (`.lic` и Sentinel LDK ACC)

- Sentinel LDK ACC (`http://127.0.0.1:1947`): страницы `/_int_/tab_dev.html` и `/_int_/tab_feat.html` возвращают псевдо-JSON с комментариями `/* ... */` и завершающими итоговыми объектами без поля `haspid` (`tab_sess.html` возвращает `404`). Отфильтровывать `DEMOMA` (`vid == "37515"`, `typ == "placeholder"`). Vendor ID 1С - `71393`. Локальный `Sentinel HL Pro` отдаёт `logl == -1`, `cnt == "Station"`, `acc == "Loc"`.
- Файлы `.lic` (`ProgramData\1C\licenses`, `1cv8\conf`) - обычный текст UTF-8 формата «ключ - значение» (например, `Регистрационный номер`, `Тип лицензии`, `Наименование продукта`, `Дата производства`, `Срок действия`, `Количество пользователей`, `Привязка`). Нельзя сохранять в логах и сообщениях об ошибках PIN-коды, цифровые подписи и полные пути к `.lic` (учитывать, что `ex.Message` может содержать полный путь к файлу).
