# AmneziaGeo Server

[English](README.md) | **Русский** | [简体中文](README.zh-CN.md)

Сервер AmneziaGeo - панель управления сервером AmneziaWG на Linux. Предоставляет клиентам VPN-доступ к удалённой сети и управляет подключениями: сама поднимает интерфейсы туннеля в ядре, ведёт клиентов и выдаёт им конфигурации файлом, QR-кодом, ссылкой и подпиской, считает трафик, а трафик клиентов умеет направлять дальше: по гео-базам и доменам через другие серверы, через сам хост или в блок. Работает на Debian и Ubuntu с модулем `amneziawg` в ядре, службой или в Docker, на amd64 и arm64.

**[Скачать](https://github.com/ytreeeeeeeeeeee/amneziageo_server/releases) · [Документация](https://bor-project.github.io/amneziageo_server/index.ru.html) · [Клиент](https://github.com/ytreeeeeeeeeeee/amneziageo/blob/master/README.ru.md)**

## Возможности

- Интерфейсы AmneziaWG со всей обфускацией профиля 3.1: панель кладёт их в ядро сама, без `awg-quick`; интерфейсы, поднятые `awg-quick`, переходят в панель вместе с клиентами.
- Клиенты с файлом конфигурации, QR-кодом, ссылкой и подпиской; шаблоны собирают `AllowedIPs` из гео-ключей, сетей и доменов.
- Упорядоченные правила по доменам, IP-сетям, геокатегориям, клиентам, интерфейсам и портам. Для каждой строки выбираются прямой выход, связанный VPN-сервер, балансировщик или блокировка и свой DNS. Подробнее в [описании правил](docs/rules.md).
- Связанные серверы могут использовать IPv6 при отказе IPv4 для прямого VPN-подключения и подключения через WebSocket. См. [настройку адресов связанных серверов](docs/outbounds.md#ipv4-and-ipv6-transport).
- Резолвер для клиентов по HTTPS или TLS: так правила по доменам работают на уровне ядра.
- Дополнительные транспорты VPN: WebSocket, HTTP GET/POST и QUIC с обязательным TLS. Возможности и ограничения - в [документации прокси](https://bor-project.github.io/amneziageo_server/service/panel/proxies.ru.html).
- Обновления из панели с откатом при сбое, резервные копии базы и консольное меню `amneziageo-server` на хосте.

Установка [службой](https://bor-project.github.io/amneziageo_server/service/index.ru.html) или [в Docker](https://bor-project.github.io/amneziageo_server/docker/index.ru.html), настройка и обслуживание - на **[сайте документации](https://bor-project.github.io/amneziageo_server/index.ru.html)**.

## Клиент

**[Клиент AmneziaGeo](https://github.com/ytreeeeeeeeeeee/amneziageo/blob/master/README.ru.md)** для Windows, Linux и Android сам читает с сервера гео-источники, списки маршрутизации, адрес подписки и замер скорости: подробности на его **[сайте документации](https://bor-project.github.io/amneziageo/index.ru.html)**. Любое другое приложение AmneziaWG работает с сервером как с обычным сервером AmneziaWG.

## Разработчикам

Сборка, устройство репозитория, подмодули и выпуски: [для разработчика](https://bor-project.github.io/amneziageo_server/build.ru.html), [HTTP API](https://bor-project.github.io/amneziageo_server/api.ru.html).

Справочник по разделам на английском, он пишется вместе с кодом: список в [README.md](README.md#for-developers).

## Связь с автором

[bor.project.mail@gmail.com](mailto:bor.project.mail@gmail.com)

## Лицензия

[GPL-3.0 или более поздняя](LICENSE). [Условия использования](TERMS.ru.md), [конфиденциальность](PRIVACY.ru.md) и [сторонние компоненты](THIRD-PARTY.ru.md) лежат в корне репозитория; панель показывает их при первом входе и на странице «О программе».

## Благодарности

Сервер построен на экосистеме [Amnezia VPN](https://github.com/amnezia-vpn): модуль ядра AmneziaWG. Туннель внутри WebSocket несёт [wstunnel](https://github.com/erebe/wstunnel). Гео-базы по умолчанию: [Loyalsoldier/v2ray-rules-dat](https://github.com/Loyalsoldier/v2ray-rules-dat), [runetfreedom](https://github.com/runetfreedom), [zkeen-ip](https://github.com/jameszeroX/zkeen-ip) и наша [amneziageo-geo](https://github.com/bor-project/amneziageo-geo).
