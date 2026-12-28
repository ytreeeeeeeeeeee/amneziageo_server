# syntax=docker/dockerfile:1

FROM node:24-bookworm AS web-tools
FROM rust:1.99-bookworm AS proxy-tools

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS packages
ARG TARGETARCH
ARG VERSION
ARG SOURCE_COMMIT
ENV CARGO_HOME=/usr/local/cargo \
    RUSTUP_HOME=/usr/local/rustup \
    PATH=/usr/local/cargo/bin:$PATH \
    RELEASE_CHANNEL=test \
    QUIC_BUILD_ROOT=/quic-build \
    CARGO_BUILD_JOBS=2
COPY --from=web-tools /usr/local/bin/node /usr/local/bin/node
COPY --from=web-tools /usr/local/lib/node_modules /usr/local/lib/node_modules
COPY --from=proxy-tools /usr/local/cargo /usr/local/cargo
COPY --from=proxy-tools /usr/local/rustup /usr/local/rustup
RUN apt-get update \
 && apt-get install -y --no-install-recommends build-essential ca-certificates cmake git libclang-dev musl-tools patch \
 && rm -rf /var/lib/apt/lists/* \
 && ln -s /usr/local/lib/node_modules/npm/bin/npm-cli.js /usr/local/bin/npm \
 && case "$TARGETARCH" in \
      amd64) rustup target add x86_64-unknown-linux-musl ;; \
      arm64) rustup target add aarch64-unknown-linux-musl ;; \
      *) exit 1 ;; \
    esac

WORKDIR /src
COPY amneziageo-web/package.json amneziageo-web/package-lock.json amneziageo-web/
RUN npm --prefix amneziageo-web ci --no-audit --no-fund
COPY . .
RUN --mount=type=cache,target=/root/.nuget/packages,sharing=locked \
    --mount=type=cache,target=/usr/local/cargo/registry,sharing=locked \
    --mount=type=cache,target=/src/wstunnel/wstunnel/target,id=amneziageo-test-musl-${TARGETARCH},sharing=locked \
    --mount=type=cache,target=/quic-build,id=amneziageo-test-quic-musl-${TARGETARCH},sharing=locked \
    case "$TARGETARCH" in \
      amd64) export RUNTIME=linux-x64 ;; \
      arm64) export RUNTIME=linux-arm64 ;; \
      *) exit 1 ;; \
    esac \
 && git -C wstunnel/wstunnel init --quiet \
 && git -C wstunnel/wstunnel remote add origin "$(git config -f .gitmodules --get submodule.wstunnel/wstunnel.url)" \
 && deploy/publish.sh \
 && mkdir /dist \
 && mv out/amneziageo-server.tar.gz out/amneziageo-server.files out/amneziageo-server.pack /dist/ \
 && for component in updates subscriptions configs; do \
      deploy/publish.sh "--$component" && mv "out/amneziageo-$component.tar.gz" /dist/ || exit 1; \
    done

FROM scratch
COPY --from=packages /dist/ /
