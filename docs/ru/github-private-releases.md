# Приватные выпуски клиентов на GitHub

Встроенный и автономный серверы обновлений получают с GitHub публичные выпуски. Ниже описан
проект подключения приватных репозиториев. Ввод токена GitHub в панели пока не поддерживается.
Не вставляйте токен в ссылку на репозиторий или в поле токена управления сервером обновлений.

## Кому будут доступны файлы

Права GitHub действуют только при скачивании с GitHub. Сейчас [сервер обновлений](../../amneziageo-server/AmneziaGeo.Server.Updates/UpdateApi.cs)
выдаёт манифесты и файлы по запросам `GET` и `HEAD` без проверки токена управления.
Каждый, у кого есть доступ к этому адресу, сможет скачать опубликованный файл.

Перед подключением приватного источника нужно определить, можно ли распространять сборки публично.
Если доступ ограничен, до публикации потребуется проверка прав на получение манифестов и файлов
на исходном сервере и каждом зеркале. Отзыв доступа к GitHub остановит новые загрузки.
Уже опубликованные копии останутся доступны, пока администратор отдельно не закроет их выдачу.

## Как выдать доступ серверу

Для чтения [списка выпусков](https://docs.github.com/en/rest/releases/releases#list-releases) и
[файлов выпуска](https://docs.github.com/en/rest/releases/assets#get-a-release-asset)
достаточно права `Contents: read` для одного репозитория. Оно также открывает
[содержимое репозитория](https://docs.github.com/en/rest/repos/contents#get-repository-content).
Если серверу нельзя читать исходный код, выделите отдельный репозиторий для готовых выпусков.

| Способ | Когда подходит | Как ограничить доступ |
| --- | --- | --- |
| [GitHub App](https://docs.github.com/en/apps/creating-github-apps/authenticating-with-a-github-app/generating-an-installation-access-token-for-a-github-app) | Рекомендуется для постоянной синхронизации. Работает независимо от личной учётной записи | Разрешить приложению доступ только к репозиторию выпусков. При выпуске токена указать один ID в `repository_ids` и право `contents: read`. Токен действует один час |
| [Fine-grained personal access token](https://docs.github.com/en/authentication/keeping-your-account-and-data-secure/managing-your-personal-access-tokens) | Временная проверка. Зависит от прав владельца, организация может требовать одобрения | Выбрать владельца и один репозиторий, дать `Contents: read`, установить короткий срок действия |
| [Классический PAT или OAuth с правом repo](https://docs.github.com/en/apps/oauth-apps/building-oauth-apps/scopes-for-oauth-apps#available-scopes) | Исключить из настроек сервера | Право `repo` допускает запись и доступ к другим репозиториям в пределах полномочий пользователя |

## Как сервер получит выпуск

1. Администратор задаёт репозиторий и каналы. Сервер хранит идентификатор установки и ссылку на
   секрет. Закрытый ключ GitHub App лучше держать в [хранилище с правом подписи](https://docs.github.com/en/apps/creating-github-apps/about-creating-github-apps/best-practices-for-creating-a-github-app#secure-your-apps-credentials).
   Если выбран PAT, доступ к нему получает только служба загрузки. Исключить секреты из настроек,
   снимков для отката и резервных копий панели.
2. Служба подписывает JWT и получает токен через `POST /app/installations/{installation_id}/access_tokens`.
   Токен хранится только в памяти до `expires_at` и обновляется перед следующей загрузкой при необходимости.
   Для PAT этот шаг пропускается.
3. Передавать `Authorization: Bearer` только по HTTPS на `api.github.com`. Получить список через
   `GET /repos/{owner}/{repo}/releases`. Пропустить черновики, сверить тег с каналом Stable или Beta.
   Скачивать по идентификатору файла через `GET /repos/{owner}/{repo}/releases/assets/{asset_id}`
   с `Accept: application/octet-stream`. При ответе `200` читать поток. При `302` проверить HTTPS
   и разрешённый хост хранилища GitHub, выполнить отдельный запрос без токена и файлов cookie.
4. Проверить размер, SHA-256 по метаданным GitHub и манифесту, формат файла, архитектуру и версию.
   При конфликте или ошибке сохранить прежний выпуск. Совпадение хеша подтверждает целостность
   относительно источника. Для отдельной проверки издателя нужна подпись манифеста с заранее
   известным ключом. У [неизменяемых выпусков](https://docs.github.com/en/code-security/concepts/supply-chain-security/immutable-releases)
   GitHub связывает тег, коммит и файлы аттестацией. Её можно [проверить через GitHub CLI](https://docs.github.com/en/code-security/how-tos/secure-your-supply-chain/secure-your-dependencies/verify-release-integrity).
5. Клиентам и связанным серверам передавать только разрешённые данные локального каталога и адрес
   локального сервера обновлений. Не включать ключи, токены, заголовки запросов, подписанные ссылки из `Location`
   и тела ответов GitHub в `hello`, обмен между серверами, журналы, трассировки и тексты ошибок.
   Для диагностики достаточно идентификатора источника, этапа и HTTP-статуса. При
   [ошибке 404](https://docs.github.com/en/rest/using-the-rest-api/troubleshooting-the-rest-api#404-not-found-for-an-existing-resource)
   проверить адрес и права доступа к приватному репозиторию.

## Как прекратить доступ

Остановить синхронизацию, [отозвать токен установки](https://docs.github.com/en/rest/apps/installations#revoke-an-installation-access-token)
через `DELETE /installation/token`, очистить кэш токена. Чтобы прекратить выдачу новых токенов
для репозитория, [убрать его из установки или приостановить приложение](https://docs.github.com/en/apps/using-github-apps/reviewing-and-modifying-installed-github-apps).
При утечке ключа удалить скомпрометированный ключ приложения в GitHub и заменить его в хранилище.
При использовании PAT [удалить токен в GitHub](https://docs.github.com/en/authentication/keeping-your-account-and-data-secure/managing-your-personal-access-tokens#deleting-a-personal-access-token)
и убрать его из хранилища. Проверить, что повторная синхронизация не получает закрытые файлы,
а откат настроек панели не восстанавливает отозванный доступ.
