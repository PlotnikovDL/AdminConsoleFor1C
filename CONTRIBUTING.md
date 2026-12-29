# Участие в разработке

Спасибо за интерес к `AdminConsoleFor1C`. Перед открытием Pull Request ознакомьтесь с ключевыми правилами проекта.

## Ориентиры

- [docs/technology-stack.md](docs/technology-stack.md) - стек (WinUI 3, C#, .NET 10, Windows App SDK), NuGet-пакеты и архитектура.
- [docs/ui-guidelines.md](docs/ui-guidelines.md) - правила интерфейса Windows 11 / Fluent Design.
- [docs/rac-commands.md](docs/rac-commands.md) - команды `rac`, `.lic` и Sentinel LDK ACC, особенности `8.3` и `8.5`.
- [AGENTS.md](AGENTS.md) - краткие ограничения и договорённости репозитория.

## Как внести изменение

1. Для вопросов и обсуждения идей используйте [Discussions](https://github.com/PlotnikovDL/AdminConsoleFor1C/discussions), а для ошибок и крупных доработок сначала откройте [Issue](https://github.com/PlotnikovDL/AdminConsoleFor1C/issues), чтобы согласовать подход.
2. Сделайте fork репозитория и создайте отдельную ветку от `main`.
3. Сохраняйте перевод строк `CRLF` и кодировку `UTF-8` без BOM (настроено в `.gitattributes`).
4. Пишите сообщения коммитов по-русски, в прошедшем времени, в формате Conventional Commits (например, `fix: исправлен разбор даты в сеансах`, `docs: уточнено подключение к удалённому ras`).

## Сборка и проверка

Требуются Windows, `.NET SDK 10` и Visual Studio с инструментами WinUI/MSIX.

```powershell
dotnet build AdminConsoleFor1C.slnx -c Release
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\Invoke-Tests.ps1 -Configuration Release
```

Перед отправкой PR убедитесь, что:
- проходят все модульные тесты и проверки состояний ViewModel;
- в изменениях, тестах и скриншотах нет паролей, токенов, реальных имён серверов, IP-адресов, ФИО, серийных номеров и файлов `.lic`;
- для изменений интерфейса приложены скриншоты на тестовых данных.

## Конфиденциальность и уязвимости

Сообщения об уязвимостях отправляйте по правилам [SECURITY.md](SECURITY.md), а не в открытые Pull Request или Issues с деталями эксплуатации.
