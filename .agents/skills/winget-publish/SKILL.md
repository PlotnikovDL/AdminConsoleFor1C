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
- В Windows PowerShell 5.1 не использовать `gh api --jq` (разбирать JSON через `ConvertFrom-Json`), файлы записывать в UTF-8 без BOM.

## Шаги

1. **Проверить релиз и SHA256 по публичной ссылке.**
   - Проверить метаданные релиза (`isDraft`, `isPrerelease`; у `gh release view --json` нет поля `isLatest`, при необходимости сверять через API `releases/latest`).
   - Повторно скачать установщик по публичному URL из GitHub Release во временную папку и убедиться, что `Get-FileHash -Algorithm SHA256` совпадает с опубликованным `.sha256` и значением в манифесте.

2. **Сформировать и проверить манифесты.**
   - Сгенерировать 3 YAML-файла (`<id>.yaml`, `<id>.installer.yaml`, `<id>.locale.<locale>.yaml`) в UTF-8 без BOM (в `AdminConsoleFor1C` - через `scripts/New-WinGetManifest.ps1`).
   - Выполнить `winget validate --manifest <каталог>` и убедиться в коде возврата `0`.

3. **Синхронизировать форк и получить базу `master`.**
   - `gh repo sync <owner>/winget-pkgs --source microsoft/winget-pkgs`
   - Через `gh api repos/<owner>/winget-pkgs/git/ref/heads/master` получить `baseCommitSha`.
   - Через `gh api repos/<owner>/winget-pkgs/git/commits/<baseCommitSha>` получить `baseTreeSha`.

4. **Создать blob, tree, commit и ветку через Git Data API.**
   - Для каждого YAML-файла загрузить содержимое в base64 (`POST repos/<owner>/winget-pkgs/git/blobs`, `encoding: "base64"`) и сохранить полученный `sha`.
   - Создать дерево (`POST repos/<owner>/winget-pkgs/git/trees`) с `base_tree: <baseTreeSha>` и массивом `tree` (`path: manifests/<first-letter-lower>/<Publisher>/<Package>/<Version>/<file>`, `mode: "100644"`, `type: "blob"`, `sha`).
   - Создать коммит (`POST repos/<owner>/winget-pkgs/git/commits`) с `message: "Update: <PackageIdentifier> to <Version>"`, `tree`, `parents: [<baseCommitSha>]`.
   - Создать ветку (`POST repos/<owner>/winget-pkgs/git/refs`) с `ref: "refs/heads/new-version/<PackageIdentifier>/<Version>"` и `sha: <newCommitSha>`.

5. **Открыть PR и убрать временные файлы.**
   - Выполнить `gh pr create --repo microsoft/winget-pkgs --base master --head <owner>:new-version/<PackageIdentifier>/<Version> --title "Update: <PackageIdentifier> to <Version>" --body "..."`.
   - Проверить полученную ссылку на PR и удалить временные файлы/скачанный установщик.
