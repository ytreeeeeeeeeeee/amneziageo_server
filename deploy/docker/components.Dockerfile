# syntax=docker/dockerfile:1

ARG DOTNET=10.0

FROM --platform=$BUILDPLATFORM node:24-trixie-slim AS subscription-web
WORKDIR /src
COPY amneziageo-web/package.json amneziageo-web/package-lock.json amneziageo-web/
RUN --mount=type=cache,target=/root/.npm,sharing=locked \
    npm --prefix amneziageo-web ci --no-audit --no-fund
COPY amneziageo-web/ amneziageo-web/
COPY TERMS.md TERMS.ru.md PRIVACY.md PRIVACY.ru.md THIRD-PARTY.md THIRD-PARTY.ru.md ./
RUN npm --prefix amneziageo-web run build:subscriptions -- --outDir /out

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:$DOTNET AS build
ARG TARGETARCH
ARG VERSION=0.0.1
WORKDIR /src
COPY Directory.Build.props .editorconfig ./
COPY amneziageo-server/AmneziaGeo.Server.Core/ amneziageo-server/AmneziaGeo.Server.Core/
COPY amneziageo-server/AmneziaGeo.Server.Awg/ amneziageo-server/AmneziaGeo.Server.Awg/
COPY amneziageo-server/AmneziaGeo.Server.Subscriptions/ amneziageo-server/AmneziaGeo.Server.Subscriptions/
COPY amneziageo-server/AmneziaGeo.Server.Auth/ amneziageo-server/AmneziaGeo.Server.Auth/
COPY amneziageo-server/AmneziaGeo.Server.Geo/ amneziageo-server/AmneziaGeo.Server.Geo/
COPY amneziageo-server/AmneziaGeo.Server.Routing/ amneziageo-server/AmneziaGeo.Server.Routing/
COPY amneziageo-server/AmneziaGeo.Server.Dal/ amneziageo-server/AmneziaGeo.Server.Dal/
COPY amneziageo-server/AmneziaGeo.Server.Updates/ amneziageo-server/AmneziaGeo.Server.Updates/
COPY amneziageo-server/AmneziaGeo.Server.Federation/ amneziageo-server/AmneziaGeo.Server.Federation/
RUN case "$TARGETARCH" in \
      amd64) printf '%s\n' linux-x64 > /rid ;; \
      arm64) printf '%s\n' linux-arm64 > /rid ;; \
      *) echo "no build for $TARGETARCH" >&2; exit 1 ;; \
    esac

FROM build AS subscriptions-build
COPY amneziageo-server/AmneziaGeo.Server.Subscriptions.Host/ amneziageo-server/AmneziaGeo.Server.Subscriptions.Host/
RUN --mount=type=cache,target=/root/.nuget/packages,sharing=locked \
    dotnet publish amneziageo-server/AmneziaGeo.Server.Subscriptions.Host -c Release -r "$(cat /rid)" \
      --self-contained false -p:Version="$VERSION" -o /out --nologo -v minimal

FROM build AS configs-build
COPY amneziageo-server/AmneziaGeo.Server.Configs.Host/ amneziageo-server/AmneziaGeo.Server.Configs.Host/
RUN --mount=type=cache,target=/root/.nuget/packages,sharing=locked \
    dotnet publish amneziageo-server/AmneziaGeo.Server.Configs.Host -c Release -r "$(cat /rid)" \
      --self-contained false -p:Version="$VERSION" -o /out --nologo -v minimal

FROM mcr.microsoft.com/dotnet/aspnet:$DOTNET AS runtime
RUN apt-get update \
 && apt-get install -y --no-install-recommends curl tini \
 && rm -rf /var/lib/apt/lists/*
COPY --chmod=755 deploy/docker/components-health.sh /usr/local/bin/amneziageo-component-health
ARG VERSION=0.0.1
LABEL org.opencontainers.image.source=https://github.com/bor-project/amneziageo_server \
      org.opencontainers.image.version=$VERSION
ENV DOTNET_NOLOGO=1 \
    ASPNETCORE_HTTP_PORTS=

FROM runtime AS subscriptions
COPY --from=subscriptions-build /out/ /opt/amneziageo-subscriptions/
COPY --from=subscription-web /out/ /opt/amneziageo-subscriptions/wwwroot/
ENV Subscriptions__Directory=/var/lib/amneziageo-subscriptions
WORKDIR /opt/amneziageo-subscriptions
EXPOSE 2096
HEALTHCHECK --interval=10s --timeout=5s --start-period=10s \
  CMD ["amneziageo-component-health", "Subscriptions", "2096"]
ENTRYPOINT ["tini", "--", "/opt/amneziageo-subscriptions/AmneziaGeo.Server.Subscriptions.Host"]

FROM runtime AS configs
COPY --from=configs-build /out/ /opt/amneziageo-configs/
ENV Configs__Directory=/var/lib/amneziageo-configs
WORKDIR /opt/amneziageo-configs
EXPOSE 2097
HEALTHCHECK --interval=10s --timeout=5s --start-period=10s \
  CMD ["amneziageo-component-health", "Configs", "2097"]
ENTRYPOINT ["tini", "--", "/opt/amneziageo-configs/AmneziaGeo.Server.Configs.Host"]
