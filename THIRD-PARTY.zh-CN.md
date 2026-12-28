# AmneziaGeo 服务端第三方组件

> 本文为[英文原文](https://github.com/bor-project/amneziageo_server/blob/master/THIRD-PARTY.md)的简体中文译文，仅供参考。

AmneziaGeo 服务端依照 GPL-3.0 或更高版本分发。构建服务端所用的下列组件均沿用各自作者的许可证。

## 隧道

- AmneziaWG 内核模块（Amnezia VPN、WireGuard LLC）采用 GPL-2.0。
- wstunnel（Erèbe）采用 BSD-3-Clause。

## 后台服务

- .NET、ASP.NET Core 和 Entity Framework Core 10.0（Microsoft、.NET Foundation）采用 MIT。
- Microsoft.Data.Sqlite 和 Microsoft.Extensions 10.0 采用 MIT。
- BouncyCastle.Cryptography 2.7 采用 MIT（The Legion of the Bouncy Castle）。
- SQLitePCLRaw 3.0 采用 Apache-2.0。SQLite 属于公有领域。

## 面板

- React 19 和 React DOM 采用 MIT。
- React Router 7 采用 MIT。
- Redux Toolkit 2 和 React Redux 9 采用 MIT。
- TanStack Query 5 采用 MIT。
- axios 1 采用 MIT。
- date-fns 4 采用 MIT。
- qrcode 1.5 采用 MIT。
- uuid 14 采用 MIT。

## Geo 数据库

Geo 数据库不属于程序本身。服务端从各个来源下载数据库，使用时须遵守各数据库作者的条款。默认来源均在 GitHub 上，包括 Loyalsoldier/v2ray-rules-dat、runetfreedom/russia-blocked-geosite、runetfreedom/russia-blocked-geoip、jameszeroX/zkeen-ip 和 bor-project/amneziageo-geo。
