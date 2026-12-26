---
name: winget-publish
description: >-
  Publishes a new package version to microsoft/winget-pkgs via GitHub Git Data API
  without cloning the repository. Use when a user asks to submit or update a WinGet
  manifest/PR after publishing a GitHub Release.
---

# Публикация обновления в `microsoft/winget-pkgs`

Процедура подаёт PR с обновлёнными манифестами WinGet через форк пользователя и GitHub Git Data API без `git clone` репозитория `microsoft/winget-pkgs`.

## Предусловия

- Авторизованный `gh` CLI и существующий форк `<owner>/winget-pkgs`.
- Установленный `winget` (для `winget validate`).
- Опубликованный (не draft) публичный GitHub Release с нужным установщиком.
- В Windows PowerShell 5.1 не использовать `gh api --jq` (разбирать JSON через `ConvertFrom-Json`), файлы записывать в UTF-8 без BOM, сложные `POST`-тела передавать через `--input <временный.json>`, а текст PR - через `--body-file`.

## Шаги

1. **Проверить релиз и SHA256 по публичной ссылке.**
   - Проверить через `gh api repos/<owner>/<repo>/releases/latest`, что `tag_name` равен `v<Version>`, `draft` и `prerelease` равны `false` (у `gh release view --json` нет поля `isLatest`).
   - Повторно скачать установщик и `.sha256` по публичным URL из GitHub Release во временную папку (`curl.exe -fSL`) и убедиться, что `Get-FileHash -Algorithm SHA256` совпадает с опубликованным `.sha256` и `InstallerSha256` в манифесте.
   - Проверить наличие предыдущего открытого PR для более старой версии (`gh pr list --repo microsoft/winget-pkgs --author <owner> --state open`), чтобы указать его как `Supersedes #<old>`.

2. **Сформировать и проверить манифесты.**
   - Сгенерировать 4 YAML-файла (`<id>.yaml`, `<id>.installer.yaml`, `<id>.locale.ru-RU.yaml`, `<id>.locale.en-US.yaml`) в UTF-8 без BOM (в `AdminConsoleFor1C` скрипт `scripts/New-WinGetManifest.ps1` обрабатывает все `*.yaml.template` из `packaging/winget/`).
   - В `locale.*.yaml.template` строки с `: ` внутри (например, `ShortDescription`) обязательно заключать в двойные кавычки (иначе `winget validate` падает с `mapping values are not allowed in this context`), в `Tags` держать не более `16` значений (жёсткий лимит схемы WinGet `1.12.0`), а у дополнительной локали `locale.en-US.yaml.template` указывать `ManifestType: locale` (не `defaultLocale`).
   - Выполнить `winget validate --manifest <каталог>` и убедиться в коде возврата `0`.

3. **Синхронизировать форк и получить базу `master`.**
   - `gh repo sync <owner>/winget-pkgs --source microsoft/winget-pkgs`
   - Через `gh api repos/<owner>/winget-pkgs/git/ref/heads/master` получить `baseCommitSha`.
   - Через `gh api repos/<owner>/winget-pkgs/git/commits/<baseCommitSha>` получить `baseTreeSha`.

4. **Создать blob, tree, commit и ветку через Git Data API.**
   - Убедиться, что у YAML-файлов нет UTF-8 BOM. Для каждого файла загрузить содержимое в base64 (`POST repos/<owner>/winget-pkgs/git/blobs`, `encoding: "base64"`, через `--input`) и сохранить полученный `sha`.
   - Создать дерево (`POST repos/<owner>/winget-pkgs/git/trees`) с `base_tree: <baseTreeSha>` и массивом `tree` (`path: manifests/<first-letter-lower>/<Publisher>/<Package>/<Version>/<file>`, `mode: "100644"`, `type: "blob"`, `sha`).
   - Создать коммит (`POST repos/<owner>/winget-pkgs/git/commits`) с `message: "Update: <PackageIdentifier> to <Version>"`, `tree`, `parents: [<baseCommitSha>]`.
   - Создать ветку (`POST repos/<owner>/winget-pkgs/git/refs`) с `ref: "refs/heads/new-version/<PackageIdentifier>/<Version>"` и `sha: <newCommitSha>`.

5. **Открыть PR, закрыть устаревший, обновить ссылки и убрать временные файлы.**
   - Выполнить `gh pr create --repo microsoft/winget-pkgs --base master --head <owner>:new-version/<PackageIdentifier>/<Version> --title "Update: <PackageIdentifier> to <Version>" --body-file <временный.md>` (при наличии предыдущего открытого PR указать `Supersedes #<old>`).
   - **Только после** получения ссылки на новый PR закрыть предыдущий открытый PR: `gh pr close <old> --repo microsoft/winget-pkgs --comment "Superseded by #<new> (version <Version>)."`.
   - В `AdminConsoleFor1C` обновить ссылки на заявку в `README.md` (раздел быстрой установки и раздел WinGet), `README.en.md` и `docs/releases/<Version>.md`, закоммитить (`docs: указал заявку #<new> на публикацию версии <Version> в WinGet`), запушить `main` и синхронизировать описание релиза (`gh release edit v<Version> --notes-file docs/releases/<Version>.md`).
   - Удалить временные JSON/MD-файлы и скачанный установщик.
