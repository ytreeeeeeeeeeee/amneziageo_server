#!/usr/bin/env bash
# Installs a standalone systemd component from its package.
set -euo pipefail

fail() {
  printf '%s\n' "$*" >&2
  exit 1
}

if [ "$(id -u)" != 0 ]; then
  fail 'run this as root'
fi

role=${1:-}
case $role in
  subscriptions) host=AmneziaGeo.Server.Subscriptions.Host ;;
  configs) host=AmneziaGeo.Server.Configs.Host ;;
  *) fail 'usage: install.sh subscriptions|configs' ;;
esac
[ "$#" -eq 1 ] || fail 'usage: install.sh subscriptions|configs'

here=$(cd "$(dirname "$0")" && pwd)
unit=amneziageo-$role
base=/opt/$unit
etc=/etc/$unit
data=/var/lib/$unit
unit_file=/etc/systemd/system/$unit.service

if [ ! -f "$here/$host" ] || [ ! -s "$here/version" ] || [ ! -s "$here/$unit.service" ]; then
  fail "the package does not contain $role"
fi

release=$(cat "$here/release")
[[ $release =~ ^[a-zA-Z0-9][a-zA-Z0-9._-]*$ ]] || fail 'invalid component release'

# shellcheck source=deploy/components-settings.sh
source "$here/components-settings.sh"

# Creates the service account and its private store.
prepare_store() {
  if ! getent passwd "$unit" > /dev/null; then
    if ! getent group "$unit" > /dev/null; then
      groupadd --system "$unit"
    fi
    useradd --system --gid "$unit" --no-create-home --home-dir "$data" --shell /usr/sbin/nologin "$unit"
  fi

  if [ "$(id -u "$unit")" = 0 ] || [ "$(id -g "$unit")" = 0 ] || [ "$(id -gn "$unit")" != "$unit" ]; then
    fail "the account $unit does not match the component"
  fi

  install -d -o "$unit" -g "$unit" -m 700 "$data"
  install -d -o root -g "$unit" -m 750 "$etc"
  component_prepare_config "$role" "$etc"
  if [ -f "$etc/tls/localhost.pem" ] && [ -f "$etc/tls/localhost.key" ]; then
    chown root:"$unit" "$etc/tls" "$etc/tls/localhost.pem" "$etc/tls/localhost.key"
    chmod 750 "$etc/tls"
    chmod 640 "$etc/tls/localhost.pem" "$etc/tls/localhost.key"
  fi
}

# Stages the package under its release ID.
stage_release() {
  local target=$base/releases/$release
  if [ -d "$target" ]; then
    [ -x "$target/$host" ] || fail "the release $release is incomplete"
    return 0
  fi

  if [ -n "$(find "$here" ! -type f ! -type d -print -quit)" ]; then
    fail 'the package holds more than files and directories'
  fi

  mkdir "$work/release"
  cp -R -- "$here/." "$work/release"
  chmod -R u=rwX,go=rX "$work/release"
  chmod 755 "$work/release/$host"
  mv -T -- "$work/release" "$target"
}

# Moves a release link into place.
point_release() {
  ln -sfn -- "$2" "$work/current" || return 1
  mv -Tf -- "$work/current" "$base/$1"
}

# Replaces the unit file.
put_unit() {
  local staged
  staged=$(mktemp /etc/systemd/system/."$unit".XXXXXXXX) || return 1
  if install -m 644 "$1" "$staged" && mv -Tf -- "$staged" "$unit_file"; then
    return 0
  fi

  rm -f -- "$staged"
  return 1
}

# Starts the unit and checks its main process.
start_component() {
  local pid
  systemctl start "$unit" 9>&- || return 1
  pid=$(systemctl show -p MainPID --value "$unit") || return 1
  [[ $pid =~ ^[1-9][0-9]*$ ]] || return 1
  sleep 2
  systemctl is-active --quiet "$unit" && [ "$(systemctl show -p MainPID --value "$unit")" = "$pid" ]
}

# Selects a release, keeping the previous unit and release on failure.
activate_release() {
  local before was_running=0 unit_changed=0
  before=$(readlink "$base/current" || true)
  if [ -e "$base/current" ] || [ -L "$base/current" ]; then
    if [[ ! $before =~ ^releases/[a-zA-Z0-9][a-zA-Z0-9._-]*$ ]] || [ ! -x "$base/$before/$host" ]; then
      fail "$unit has an invalid current release"
    fi
  fi

  if [ -f "$unit_file" ] && [ -z "$before" ] && ! cmp -s "$here/$unit.service" "$unit_file"; then
    fail "$unit has an invalid current release"
  fi

  if ! cmp -s "$here/$unit.service" "$unit_file"; then
    unit_changed=1
    if [ -f "$unit_file" ]; then
      cp -- "$unit_file" "$work/old.service"
    fi
  fi

  if [ "$before" = "releases/$release" ] && [ "$unit_changed" = 0 ]; then
    return 0
  fi

  if systemctl is-active --quiet "$unit"; then
    [ -n "$before" ] || fail "$unit runs without a current release"
    was_running=1
    systemctl stop "$unit"
  fi

  if { [ "$unit_changed" = 0 ] || { put_unit "$here/$unit.service" && systemctl daemon-reload; }; } \
    && point_release current "releases/$release" \
    && { [ "$was_running" = 0 ] || start_component; } \
    && { [ -z "$before" ] || [ "$before" = "releases/$release" ] || point_release previous "$before"; }; then
    return 0
  fi

  if [ "$was_running" = 1 ]; then
    systemctl stop "$unit" || true
  fi
  if [ -n "$before" ]; then
    point_release current "$before"
  else
    rm -f -- "$base/current"
  fi
  if [ "$unit_changed" = 1 ]; then
    if [ -f "$work/old.service" ]; then
      put_unit "$work/old.service"
    else
      rm -f -- "$unit_file"
    fi
    systemctl daemon-reload
  fi
  if [ "$was_running" = 1 ]; then
    systemctl start "$unit" 9>&- || true
  fi
  fail "could not load $unit from $release; inspect journalctl -u $unit"
}

install -d -m 700 /run/amneziageo-components
exec 9> "/run/amneziageo-components/$role.lock"
flock -x 9
if [ -e "$base/compose.yaml" ]; then
  fail "$unit is installed with Docker"
fi

install -d -m 755 "$base/releases"
work=$(mktemp -d "$base/.install.XXXXXXXX")
trap 'rm -rf -- "$work"' EXIT
stage_release
prepare_store
activate_release
printf '%s\n' "$unit $release is installed"
