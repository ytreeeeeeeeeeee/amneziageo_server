#!/usr/bin/env bash
# Packages the panel, its web interface, or a standalone service. VERSION and RUNTIME select the version and platform.
set -euo pipefail

root=$(cd "$(dirname "$0")/.." && pwd)
version=${VERSION:-}
runtime=${RUNTIME:-linux-x64}
channel=${RELEASE_CHANNEL:-}
kind=whole
case ${1:-} in
  --ui)
    kind=ui
    shift
    ;;
  --proxy)
    kind=proxy
    shift
    ;;
  --updates)
    kind=updates
    shift
    ;;
  --subscriptions)
    kind=subscriptions
    shift
    ;;
  --configs)
    kind=configs
    shift
    ;;
esac

case $kind in
  ui) out=${1:-$root/out/amneziageo-web} ;;
  proxy) out=${1:-$root/out/amneziageo-proxy} ;;
  updates) out=${1:-$root/out/amneziageo-updates} ;;
  subscriptions) out=${1:-$root/out/amneziageo-subscriptions} ;;
  configs) out=${1:-$root/out/amneziageo-configs} ;;
  *) out=${1:-$root/out/amneziageo-server} ;;
esac

# Packs every file of a package on its own and lists them, so an update fetches only the files a host lacks.
pack() {
  local top=$1 file name piece offset=0 length
  if [ -n "$(find "$top" ! -type f ! -type d -print -quit)" ]; then
    echo "the package holds more than files and directories" >&2
    exit 1
  fi

  piece=$(mktemp)
  : > "$top.pack"
  echo '# amneziageo-server files 1' > "$top.files"
  while IFS= read -r -d '' file; do
    name=${file#"$(dirname "$top")"/}
    gzip -9nc "$file" > "$piece"
    length=$(stat -c %s "$piece")
    cat "$piece" >> "$top.pack"
    printf '%s %s %s %s %s %s\n' "$(sha256sum "$file" | cut -c1-64)" "$(stat -c %a "$file")" \
      "$(stat -c %s "$file")" "$offset" "$length" "$name" >> "$top.files"
    offset=$((offset + length))
  done < <(find "$top" -type f -print0 | LC_ALL=C sort -z)
  rm -f "$piece"
}

if [ -n "${SOURCE_COMMIT:-}" ]; then
  [[ $SOURCE_COMMIT =~ ^[0-9a-f]{40}$ ]]
  commit=${SOURCE_COMMIT:0:7}
else
  commit=$(git -C "$root" rev-parse --short HEAD 2>/dev/null || echo local)
  if [ -n "$(git -C "$root" status --porcelain 2>/dev/null || true)" ]; then
    commit=$commit-dirty
  fi
fi

# Fingerprints the sources of the server, so a web interface knows the server it was built for.
fingerprint() {
  (
    cd "$root"
    if git rev-parse --is-inside-work-tree >/dev/null 2>&1; then
      git ls-files -co --exclude-standard -- amneziageo-server
    else
      find amneziageo-server -type f -not -path '*/bin/*' -not -path '*/obj/*' -not -path '*/wwwroot/*' -not -name '*.db*'
    fi | LC_ALL=C sort | while IFS= read -r file; do
      if [ -f "$file" ]; then
        sha1sum "$file"
      fi
    done | sha1sum | cut -c1-16
  )
}

rm -rf "$out"
mkdir -p "$out"
date -u +%Y%m%d-%H%M%S-"$commit" > "$out/release"
if [ "$kind" = updates ]; then
  npm --prefix "$root/amneziageo-web" run build:updates
  dotnet publish "$root/amneziageo-server/AmneziaGeo.Server.Updates.Host" \
    --configuration Release \
    --runtime "$runtime" \
    --self-contained true \
    --nologo \
    ${version:+-p:Version=$version} -p:ReleaseChannel="$channel" \
    --output "$out"
  printf '%s\n' "${version:-$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$root/Directory.Build.props")}" > "$out/version"
  install -m 755 "$root/deploy/updates-install.sh" "$out/install.sh"
  install -m 644 "$root/deploy/amneziageo-updates.service" "$out/"
  install -m 755 "$root/deploy/amneziageo-server" "$out/"
  tar --owner=0 --group=0 --numeric-owner -czf "$out.tar.gz" -C "$(dirname "$out")" "$(basename "$out")"
  echo "$(cat "$out/release") $(du -sh "$out.tar.gz" | cut -f1) $out.tar.gz"
  exit 0
fi

if [ "$kind" = subscriptions ] || [ "$kind" = configs ]; then
  dotnet publish "$root/amneziageo-server/AmneziaGeo.Server.${kind^}.Host" \
    --configuration Release \
    --runtime "$runtime" \
    --self-contained true \
    --nologo \
    ${version:+-p:Version=$version} -p:ReleaseChannel="$channel" \
    --output "$out"
  if [ "$kind" = subscriptions ]; then
    npm --prefix "$root/amneziageo-web" run build:subscriptions -- --outDir "$(cd "$out" && pwd)/wwwroot"
  fi
  printf '%s\n' "${version:-$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$root/Directory.Build.props")}" > "$out/version"
  install -m 755 "$root/deploy/components-native.sh" "$out/install.sh"
  install -m 644 "$root/deploy/components-settings.sh" "$root/deploy/amneziageo-$kind.service" "$out/"
  tar --owner=0 --group=0 --numeric-owner -czf "$out.tar.gz" -C "$(dirname "$out")" "$(basename "$out")"
  echo "$(cat "$out/release") $(du -sh "$out.tar.gz" | cut -f1) $out.tar.gz"
  exit 0
fi

if [ "$kind" = proxy ]; then
  dotnet publish "$root/amneziageo-server/AmneziaGeo.Server.Proxy.Host" --configuration Release --runtime "$runtime" \
    --self-contained true --nologo -p:StaticWebAssetsEnabled=false ${version:+-p:Version=$version} -p:ReleaseChannel="$channel" --output "$out"
  bash "$root/deploy/build-proxy-tools.sh" "$runtime" "$out"
  install -m 755 "$root/deploy/proxy-install.sh" "$out/install.sh"
  install -m 755 "$root/deploy/proxy-install.sh" "$out/proxy-install.sh"
  install -m 755 "$root/deploy/proxy-handover.sh" "$out/proxy-handover.sh"
  install -m 644 "$root/deploy/amneziageo-proxy.service" "$out/"
  printf '%s\n' "${version:-$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$root/Directory.Build.props")}" > "$out/version"
  tar --owner=0 --group=0 --numeric-owner -czf "$out.tar.gz" -C "$(dirname "$out")" "$(basename "$out")"
  echo "$out.tar.gz"
  exit 0
fi

fingerprint > "$out/server"

npm --prefix "$root/amneziageo-web" run build
cp "$root/deploy/install.sh" "$root/deploy/database-handover.sh" "$out/"
chmod +x "$out/install.sh"

if [ "$kind" = ui ]; then
  cp -a "$root/amneziageo-server/AmneziaGeo.Server.Api/wwwroot" "$out/wwwroot"
else
  printf '%s\n' "${version:-$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$root/Directory.Build.props")}" > "$out/version"
  for project in Api Cli Proxy.Host; do
    dotnet publish "$root/amneziageo-server/AmneziaGeo.Server.$project" \
      --configuration Release \
      --runtime "$runtime" \
      --self-contained true \
      --nologo \
      ${version:+-p:Version=$version} -p:ReleaseChannel="$channel" \
      --output "$out/publish"
  done

  bash "$root/deploy/build-proxy-tools.sh" "$runtime" "$out"
  cp "$root/THIRD-PARTY.md" "$root/THIRD-PARTY.ru.md" "$out/publish/"
  mkdir -p "$out/publish/licenses"
  cp "$root/licenses/BouncyCastle.Cryptography.txt" "$out/publish/licenses/"
  cp "$root/deploy/amneziageo-server.service" "$out/"
  cp "$root/deploy/amneziageo-proxy@.service" "$out/"
  cp "$root/deploy/amneziageo-proxy.service" "$root/deploy/proxy-install.sh" "$root/deploy/proxy-handover.sh" "$out/"
  install -m 755 "$root/deploy/amneziageo-server" "$out/"
fi

tar --owner=0 --group=0 --numeric-owner -czf "$out.tar.gz" -C "$(dirname "$out")" "$(basename "$out")"
if [ "$kind" = whole ]; then
  pack "$out"
fi

echo "$(cat "$out/release") $(du -sh "$out.tar.gz" | cut -f1) $out.tar.gz"
