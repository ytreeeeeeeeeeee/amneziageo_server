#!/usr/bin/env bash
set -euo pipefail

root=$(cd "$(dirname "$0")/.." && pwd)
if [ "$#" -ne 3 ]; then
  echo "usage: $0 {x64|arm64} vX.Y.Z.W-test.N <output-directory>" >&2
  exit 2
fi
arch=$1
case "$arch" in
  x64) platform=amd64; machine=x86_64 ;;
  arm64) platform=arm64; machine=aarch64 ;;
  *) echo "Unsupported Linux architecture: $arch" >&2; exit 2 ;;
esac
tag=$2
output=$(realpath -m "$3")
if [ -e "$output" ]; then
  echo "Output directory already exists: $output" >&2
  exit 1
fi

plan=$(python3 "$root/.github/scripts/release_policy.py" prepare-test --repo "$root" --tag "$tag")
version=$(jq -er .version <<< "$plan")
export VERSION="$version" RUNTIME="linux-$arch" RELEASE_CHANNEL=test
SOURCE_COMMIT=$(jq -er .source_commit <<< "$plan")
export SOURCE_COMMIT
docker=${AMNEZIAGEO_TEST_DOCKER:-docker}
docker_args=(buildx build)
if [ -n "${AMNEZIAGEO_TEST_BUILDER:-}" ]; then
  docker_args+=(--builder "$AMNEZIAGEO_TEST_BUILDER")
fi
git -C "$root" submodule update --init wstunnel/wstunnel

mkdir -p "$(dirname "$output")"
temporary=$(mktemp -d "$output.stage.XXXXXXXX")
trap 'rm -rf -- "$temporary"' EXIT
mkdir "$temporary/work" "$temporary/source"
git -C "$root" archive "$SOURCE_COMMIT" | tar -x -C "$temporary/source"
git -C "$root/wstunnel/wstunnel" archive HEAD | tar -x -C "$temporary/source/wstunnel/wstunnel"
cd "$root"
if [ "$machine" = "$(uname -m)" ]; then
  npm --prefix "$root/amneziageo-web" ci --no-audit --no-fund
  deploy/publish.sh "$temporary/work/amneziageo-server"
  for component in updates subscriptions configs; do
    deploy/publish.sh "--$component" "$temporary/work/amneziageo-$component"
  done
else
  "$docker" "${docker_args[@]}" --platform "linux/$platform" --file "$temporary/source/deploy/docker/test-packages.Dockerfile" \
    --build-arg "VERSION=$VERSION" --build-arg "SOURCE_COMMIT=$SOURCE_COMMIT" \
    --output "type=local,dest=$temporary/work" "$temporary/source"
fi

base="amneziageo-server-$version-linux-$arch"
for kind in tar.gz files pack; do
  mv "$temporary/work/amneziageo-server.$kind" "$temporary/$base.$kind"
done
for component in updates subscriptions configs; do
  mv "$temporary/work/amneziageo-$component.tar.gz" "$temporary/amneziageo-$component-$version-linux-$arch.tar.gz"
done

archive_image() {
  local name=$1 dockerfile=$2
  shift 2
  local archive="$temporary/work/$name.tar"
  "$docker" "${docker_args[@]}" --platform "linux/$platform" --file "$temporary/source/deploy/docker/$dockerfile" \
    --build-arg "VERSION=$VERSION" --tag "$name-test:$version" --output "type=docker,dest=$archive" \
    "$@" "$temporary/source"
  gzip -n -c "$archive" > "$temporary/$name-$version-linux-$arch.docker.tar.gz"
  rm -- "$archive"
}

archive_image amneziageo-server Dockerfile --build-arg "RELEASE_CHANNEL=$RELEASE_CHANNEL"
archive_image amneziageo-updates Dockerfile.updates
for component in subscriptions configs; do
  archive_image "amneziageo-$component" components.Dockerfile --target "$component"
done

rm -rf -- "$temporary/work" "$temporary/source"

printf '%s\n' "$plan" > "$temporary/build.json"
mv -T --no-clobber "$temporary" "$output"
test ! -d "$temporary"
