# AmneziaGeo Server

[English](README.md) | [Русский](README.ru.md) | **简体中文**

AmneziaGeo Server 是用于管理 Linux 上 AmneziaWG 服务器的面板，为客户端提供远程网络的 VPN 访问和连接管理。面板直接在内核中启用隧道接口，管理客户端，统计流量，并通过文件、二维码、链接和订阅分发配置。面板可以根据 Geo 数据库和域名将流量转发至其他服务器，让流量从本机直接发出，或阻止流量通过。支持在装有 `amneziawg` 内核模块的 Debian 和 Ubuntu 上以系统服务或 Docker 容器的形式运行，适用于 amd64 和 arm64 架构。

**[下载](https://github.com/bor-project/amneziageo_server/releases) · [文档](https://bor-project.github.io/amneziageo_server/index.zh-CN.html) · [客户端](https://github.com/bor-project/amneziageo/blob/master/README.zh-CN.md)**

## 功能

- 支持 AmneziaWG 3.1 配置中的所有混淆选项。面板直接在内核中配置接口，无需 `awg-quick`。通过 `awg-quick` 启用的接口可以连同其客户端一起迁移到面板。
- 通过配置文件、二维码、链接和订阅向客户端分发配置。模板根据 Geo 条目、网段和域名生成 `AllowedIPs`。
- 按顺序匹配域名、IP 地址范围、Geo 类别、客户端、接口和端口。每条规则均可选择直连、通过关联 VPN 服务器转发、使用负载均衡器或阻止流量，并可单独设置 DNS 策略。详见[路由规则](docs/rules.md)。
- 通过 DNS 解析关联服务器的地址时，如果 IPv4 不可用，VPN 直连和 WebSocket 代理连接均可切换到 IPv6。详见[关联服务器配置](docs/outbounds.md#ipv4-and-ipv6-transport)。
- 内置 DNS 解析器通过 HTTPS 或 TLS 查询上游服务器，使基于域名的规则可以在内核层生效。
- 还可以通过 WebSocket、HTTP GET/POST 或 QUIC 传输 VPN 流量，均须使用 TLS。功能和限制详见[代理文档](https://bor-project.github.io/amneziageo_server/service/panel/proxies.zh-CN.html)。
- 支持在面板中更新，更新失败时自动回滚。提供数据库备份功能，可在主机上运行 `amneziageo-server` 打开控制台菜单。

可以[安装为系统服务](https://bor-project.github.io/amneziageo_server/service/index.zh-CN.html)或[部署在 Docker 中](https://bor-project.github.io/amneziageo_server/docker/index.zh-CN.html)。配置和维护说明见 **[文档网站](https://bor-project.github.io/amneziageo_server/index.zh-CN.html)**。

## 客户端

**[AmneziaGeo 客户端](https://github.com/bor-project/amneziageo/blob/master/README.zh-CN.md)** 支持 Windows、Linux 和 Android，可自动从服务器获取 Geo 数据源、路由列表、订阅地址和测速信息。详见 **[客户端文档](https://bor-project.github.io/amneziageo/index.zh-CN.html)**。其他 AmneziaWG 应用也可以按普通 AmneziaWG 服务器的方式连接。

## 开发者文档

构建、仓库结构、子模块和版本发布说明见[开发者指南](https://bor-project.github.io/amneziageo_server/build.zh-CN.html)和 [HTTP API 参考](https://bor-project.github.io/amneziageo_server/api.zh-CN.html)。

以下英文参考文档随代码同步更新。

- [服务监听](docs/serving.md)介绍面板监听的地址和端口。
- [身份验证](docs/auth.md)介绍账号和令牌。
- [内核](docs/kernel.md)介绍面板与内核的通信方式。
- [外观](docs/appearance.md)介绍界面主题和语言。
- [概览](docs/overview.md)说明概览页从主机读取哪些信息。
- [服务器配置](docs/configs.md)介绍服务端接口的配置项。
- [客户端](docs/clients.md)介绍接口下各客户端的配置项。
- [模板](docs/templates.md)介绍客户端模板中的设置。
- [Geo 数据库](docs/geo.md)介绍数据库的内容。
- [出站连接](docs/outbounds.md)介绍流量离开主机的路径。
- [负载均衡器](docs/balancers.md)介绍流量在多个出口之间的分配方式。
- [路由规则](docs/rules.md)说明如何选择流量的去向。
- [DNS](docs/dns.md)介绍如何处理客户端的域名查询。
- [服务](docs/services.md)介绍接口通过 TCP 端口提供的服务，包括 WebSocket 隧道。
- [防火墙](docs/firewall.md)介绍如何在主机防火墙中放行面板端口。
- [安装](docs/install.md)和 [Docker](docs/docker.md) 介绍如何在服务器上部署面板。
- [更新](docs/updates.md)介绍面板的更新方式。

## 许可证

本项目采用 [GPL-3.0 或更高版本](LICENSE)许可证。[使用条款](TERMS.zh-CN.md)、[隐私说明](PRIVACY.zh-CN.md)和[第三方组件清单](THIRD-PARTY.zh-CN.md)位于仓库根目录。面板会在首次登录时显示这些内容，之后也可在“关于”页面查看。

## 致谢

服务端使用 [Amnezia VPN](https://github.com/amnezia-vpn) 生态中的 AmneziaWG 内核模块，通过 [wstunnel](https://github.com/erebe/wstunnel) 建立 WebSocket 隧道。默认使用的 Geo 数据库包括 [Loyalsoldier/v2ray-rules-dat](https://github.com/Loyalsoldier/v2ray-rules-dat)、[runetfreedom](https://github.com/runetfreedom)、[zkeen-ip](https://github.com/jameszeroX/zkeen-ip) 和本项目的 [amneziageo-geo](https://github.com/bor-project/amneziageo-geo)。
