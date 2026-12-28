#!/usr/bin/env bash
# Puts the panel of this package on the host, whole or its web interface alone, and goes back a release.
set -euo pipefail
umask 077

base=/opt/amneziageo-server
data=/var/lib/amneziageo-server
unit=amneziageo-server
here=$(cd "$(dirname "$0")" && pwd)
release=$(cat "$here/release" 2>/dev/null || date -u +%Y%m%d-%H%M%S)
force=
proxy_choice=
from_version=${AMNEZIAGEO_UPDATE_FROM:-}
rollback_id=
if [[ ! $from_version =~ ^[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
  from_version=
fi

fail() {
  echo "$*" >&2
  exit 1
}

usage() {
  cat >&2 <<'EOF'
usage:
  install.sh              put the whole panel on and start the server over on it
  install.sh --ui         put the web interface on alone, the server keeps running
  install.sh --rollback [<snapshot>]   restore a release and its database snapshot
  install.sh --list       show the releases the host keeps
  install.sh --with-proxy install the VPN panel and independent proxy service
  install.sh --without-proxy disable the proxy service for this VPN installation
  install.sh --proxy-only install only the independent proxy service
  --force                 put the package on where the host already runs it, or runs another server
EOF
  exit 2
}

# Locks panel release changes.
lock_update() {
  local path=$data/.update-operation.lock
  mkdir -p "$data"
  if [ -L "$path" ] || { [ -e "$path" ] && [ ! -f "$path" ]; }; then
    fail 'the panel update lock is not a regular file'
  fi
  exec {update_lock}>>"$path"
  flock -n "$update_lock" || fail 'another panel update operation is running'
}

# Points a link at a target in one step.
point() {
  ln -sfn "$2" "$1.next"
  mv -Tf "$1.next" "$1"
}

# Puts a file in place where it differs, telling whether it did.
put() {
  if [ -f "$3" ] && cmp -s "$2" "$3"; then
    return 1
  fi

  install -m "$1" "$2" "$3"
}

# Moves a panel put on before releases into a release of its own.
adopt() {
  local name
  if [ -L "$base/AmneziaGeo.Server.Api" ] || [ ! -f "$base/AmneziaGeo.Server.Api" ]; then
    return 0
  fi

  name=legacy-$(date -u -r "$base/AmneziaGeo.Server.Api" +%Y%m%d-%H%M%S)
  mkdir -p "$base/releases/$name" "$base/web"
  find "$base" -mindepth 1 -maxdepth 1 ! -name releases ! -name web -exec mv -t "$base/releases/$name" {} +
  if [ -d "$base/releases/$name/wwwroot" ]; then
    mv -T "$base/releases/$name/wwwroot" "$base/web/$name"
  else
    mkdir -p "$base/web/$name"
  fi

  point "$base/current" "releases/$name"
  point "$base/wwwroot" "web/$name"
  echo "the panel put on before releases is kept as $name"
}

# Puts the server of the package into a release of its own, the web interface left out.
stage_release() {
  local target=$base/releases/$release tool
  if [ -d "$target" ]; then
    for tool in install.sh proxy-handover.sh database-handover.sh wstunnel wstunnel-get wstunnel-quic; do
      if [ -f "$here/$tool" ] && ! cmp -s "$here/$tool" "$target/$tool"; then
        install -m 755 "$here/$tool" "$target/$tool"
      fi
    done
    if [ -f "$here/version" ] && ! cmp -s "$here/version" "$target/version"; then
      install -m 644 "$here/version" "$target/version"
    fi
    return 0
  fi

  rm -rf "$target.new"
  cp -a --no-preserve=ownership "$here/publish" "$target.new"
  rm -rf "$target.new/wwwroot"
  cp "$here/install.sh" "$here/proxy-handover.sh" "$here/database-handover.sh" "$here/release" "$here/server" "$target.new/"
  if [ -f "$here/version" ]; then
    install -m 644 "$here/version" "$target.new/version"
  fi
  for tool in wstunnel wstunnel-get wstunnel-quic; do
    if [ -f "$here/$tool" ]; then
      install -m 755 "$here/$tool" "$target.new/"
    fi
  done
  if [ -f "$here/amneziageo-server" ]; then
    install -m 755 "$here/amneziageo-server" "$target.new/"
  fi

  chmod +x "$target.new/AmneziaGeo.Server.Api" "$target.new/AmneziaGeo.Server.Cli" "$target.new/install.sh"
  mv -T "$target.new" "$target"
}

# Puts a web interface into a directory of its own, with the files pages opened on the one before may still ask for.
stage_web() {
  local target=$base/web/$release before file name
  if [ -d "$target" ]; then
    return 0
  fi

  rm -rf "$target.new"
  cp -a --no-preserve=ownership "$1" "$target.new"
  before=$(readlink -f "$base/wwwroot" || true)
  if [ -n "$before" ] && [ -d "$before/assets" ]; then
    mkdir -p "$target.new/assets"
    for file in "$before"/assets/*; do
      name=${file##*/}
      if [ ! -f "$file" ] || [ -e "$target.new/assets/$name" ] || grep -qxF "$name" "$before/.carried" 2>/dev/null; then
        continue
      fi

      cp --preserve=mode,timestamps "$file" "$target.new/assets/"
      echo "$name" >> "$target.new/.carried"
    done
  fi

  mv -T "$target.new" "$target"
}

# Hands the releases and the web interfaces the host keeps to root.
own() {
  local dir
  for dir in "$base/releases" "$base/web"; do
    if [ -d "$dir" ]; then
      chown -R root:root "$dir"
    fi
  done
}

# Puts the services and the menu in place where they differ, and drops the unit of the relays.
shared() {
  local reload= file
  for file in amneziageo-server.service; do
    if put 644 "$here/$file" "/etc/systemd/system/$file"; then
      reload=1
    fi
  done

  if [ -f /etc/systemd/system/amneziageo-relay@.service ]; then
    rm -f /etc/systemd/system/amneziageo-relay@.service
    reload=1
  fi

  if [ -f "$here/amneziageo-server" ]; then
    put 755 "$here/amneziageo-server" /usr/local/bin/amneziageo-server || true
  fi

  if [ -n "$reload" ]; then
    systemctl daemon-reload
  fi

  if [ ! -f /etc/amneziageo-server/server.env ]; then
    cat > /etc/amneziageo-server/server.env <<'ENV'
# Web__Listen__0=*:8443
# Web__Path=/
# Web__Certificate=/etc/letsencrypt/live/example.org/fullchain.pem
# Web__CertificateKey=/etc/letsencrypt/live/example.org/privkey.pem
ENV
    chmod 600 /etc/amneziageo-server/server.env
  fi
}

# Gives a release staged before the websocket tool lived in releases the tool of another release.
carry_tunnel() {
  if [ -n "$1" ] && [ -d "$base/$1" ] && [ ! -x "$base/$1/wstunnel" ] && [ -x "$base/$2/wstunnel" ]; then
    cp -p "$base/$2/wstunnel" "$base/$1/wstunnel"
  fi
}

# Leads the paths the docs name to the current release.
shortcuts() {
  local tool
  for tool in AmneziaGeo.Server.Api AmneziaGeo.Server.Cli; do
    point "$base/$tool" "current/$tool"
  done
}

# Copies the database of the stopped server aside.
keep_database() {
  db_save "$data" "native:$1"
}

# Reads the version of a retained release.
release_version() {
  local name=$1 version
  if [ -f "$base/$name/version" ] && IFS= read -r version < "$base/$name/version" \
      && [[ $version =~ ^[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
    printf '%s\n' "$version"
  else
    printf '%s\n' "${name##*/}"
  fi
}

# Restores a matching database snapshot.
restore_database() {
  db_restore "$data" "$1"
}

# Starts the server and tells whether it came up and stayed up.
start_server() {
  local pid
  systemctl start "$unit" || return 1
  pid=$(systemctl show -p MainPID --value "$unit")
  sleep 5
  [ "$(systemctl is-active "$unit")" = active ] && [ "$(systemctl show -p MainPID --value "$unit")" = "$pid" ]
}

# Drops the releases and web interfaces the host no longer points at, and the oldest copies of the database.
prune() {
  local keep dir
  keep=" $(readlink -f "$base/current") $(readlink -f "$base/previous" || true) "
  for dir in "$base"/releases/*; do
    if [ -d "$dir" ] && [[ $keep != *" $dir "* ]]; then
      rm -rf "$dir"
    fi
  done

  keep=" $(readlink -f "$base/wwwroot") $(readlink -f "$base/previous-web" || true)"
  keep="$keep $base/web/$(basename "$(readlink "$base/current")")"
  keep="$keep $base/web/$(basename "$(readlink "$base/previous" || echo none)") "
  for dir in "$base"/web/*; do
    if [ -d "$dir" ] && [[ $keep != *" $dir "* ]]; then
      rm -rf "$dir"
    fi
  done

  if [ -d "$data/backup" ]; then
    db_prune "$data" native "native:$(readlink "$base/current")" "native:$(readlink "$base/previous" || true)"
  fi
}

# Restores the panel and proxy services after a failed installation.
whole_failed() {
  local status=$1
  trap - EXIT
  set +e
  if [ "$status" = 0 ]; then return; fi
  systemctl stop "$unit" || true
  if [ "$handover_changed" = 1 ]; then
    restore_database "$handover_saved" || true
    carry_tunnel "$handover_before" "releases/$release" || true
    if [ -n "$handover_before" ]; then point "$base/current" "$handover_before"; else rm -f "$base/current"; fi
    if [ -n "$handover_before_web" ]; then point "$base/wwwroot" "$handover_before_web"; else rm -f "$base/wwwroot"; fi
    if [ -n "$handover_before_previous" ]; then point "$base/previous" "$handover_before_previous"; else rm -f "$base/previous"; fi
    if [ -n "$handover_before_previous_web" ]; then point "$base/previous-web" "$handover_before_previous_web"; else rm -f "$base/previous-web"; fi
  fi
  proxy_enabled "$unit" "$handover_panel_enabled" || echo 'panel autostart state rollback failed' >&2
  if proxy_restore "$handover_proxy_saved"; then
    if [ "$handover_was" = active ]; then systemctl start "$unit" || true; fi
  else
    echo 'proxy service rollback failed; the panel remains stopped; inspect systemd journals' >&2
  fi
  exit "$status"
}

# Puts the whole panel on and starts the server over on it.
whole() {
  handover_before= handover_before_web= handover_before_previous= handover_before_previous_web= handover_was= handover_saved= handover_changed=0 handover_proxy_saved= handover_panel_enabled=
  if [ ! -d "$here/publish" ]; then
    fail "this package carries no server: put it on with --ui"
  fi
  source "$here/proxy-handover.sh"
  source "$here/database-handover.sh"
  install -d "$base/releases" "$base/web" "$data" /etc/amneziageo-server
  adopt
  own
  handover_before=$(readlink "$base/current" || true)
  handover_before_web=$(readlink "$base/wwwroot" || true)
  handover_before_previous=$(readlink "$base/previous" || true)
  handover_before_previous_web=$(readlink "$base/previous-web" || true)
  stage_release
  stage_web "$here/publish/wwwroot"
  shared
  handover_was=$(systemctl is-active "$unit" || true)
  handover_panel_enabled=$(systemctl is-enabled "$unit" 2>/dev/null || true)
  install -d -m 700 "$data/proxy-handover"
  handover_proxy_saved=$(mktemp -d "$data/proxy-handover/transaction.XXXXXX")
  proxy_snapshot "$handover_proxy_saved" || fail 'could not snapshot proxy service ownership'
  if [ "$handover_was" != active ] && grep -Eq $'\t(active|activating|reloading)$' "$handover_proxy_saved/legacy"; then
    fail 'start the panel before migrating its active legacy proxy services'
  fi
  trap 'whole_failed $?' EXIT
  if [ "$handover_was" = active ]; then systemctl stop "$unit"; fi
  proxy_snapshot_files "$handover_proxy_saved" || fail 'could not snapshot legacy proxy configuration files'
  if [ -n "$handover_before" ]; then proxy_remember "$handover_before" "$handover_proxy_saved"; fi
  proxy_suspend_legacy "$handover_proxy_saved"
  configure_proxy
  handover_saved=$(keep_database "$handover_before")
  handover_changed=1
  point "$base/current" "releases/$release"
  point "$base/wwwroot" "web/$release"
  if [ -n "$handover_before" ] && [ "$handover_before" != "releases/$release" ]; then
    point "$base/previous" "$handover_before"
    point "$base/previous-web" "$handover_before_web"
  fi
  shortcuts
  if [ -z "$handover_before" ]; then
    systemctl enable --quiet "$unit"
  fi
  if [ "$handover_was" = active ] && ! start_server; then
    fail "journalctl -u $unit tells what stopped $release; restoring the previous release"
  fi
  proxy_snapshot "$handover_proxy_saved/after" || fail 'could not snapshot updated proxy service ownership'
  proxy_remember "$release" "$handover_proxy_saved/after"
  proxy_keep_installer
  trap - EXIT
  prune
  if [ -n "$handover_saved" ] && [ -n "$handover_before" ] && [ "$handover_before" != "releases/$release" ]; then
    db_note_update "$handover_saved" "${from_version:-$(release_version "$handover_before")}" "$(release_version "releases/$release")" \
      || echo 'the update backup details could not be saved' >&2
  fi
  if [ "$handover_was" != active ]; then
    echo "$release is on the host, the server is not running"
    if [ ! -f "$data/server.db" ]; then
      echo "  $base/AmneziaGeo.Server.Cli init      make the first administrator"
    fi
    echo "  systemctl start $unit                  start it"
    return 0
  fi
  echo "the host runs $release${handover_before:+, install.sh --rollback goes back to ${handover_before##*/}}"
}

# Puts the web interface on alone while the server runs on.
web() {
  local source=$here/wwwroot old
  if [ ! -d "$source" ]; then
    source=$here/publish/wwwroot
  fi

  if [ ! -d "$source" ]; then
    fail "this package carries no web interface"
  fi

  if [ ! -L "$base/current" ] || [ ! -L "$base/wwwroot" ]; then
    fail "the host runs a panel put on before releases: put the whole package on first"
  fi

  if [ -z "$force" ] && ! cmp -s "$here/server" "$base/current/server"; then
    fail "this web interface was built for another server: put the whole package on, or add --force"
  fi

  own
  old=$(readlink "$base/wwwroot")
  if [ "$old" = "web/$release" ] && [ -z "$force" ]; then
    echo "the host already serves the web interface $release"
    return 0
  fi

  stage_web "$source"
  if [ "$old" != "web/$release" ]; then
    point "$base/previous-web" "$old"
  fi

  point "$base/wwwroot" "web/$release"
  prune
  echo "the host serves the web interface $release, the server kept running"
}

# Restores the running release after a failed rollback.
rollback_failed() {
  local status=$1
  trap - EXIT
  set +e
  if [ "$status" = 0 ]; then return; fi
  systemctl stop "$unit" || true
  if ! restore_database "$handover_saved"; then
    echo 'the database of the running release could not be restored; the panel remains stopped' >&2
    exit "$status"
  fi
  point "$base/current" "$handover_after"
  if [ -n "$handover_after_previous" ]; then point "$base/previous" "$handover_after_previous"; else rm -f "$base/previous"; fi
  point "$base/wwwroot" "$handover_after_web"
  if [ -n "$handover_after_previous_web" ]; then point "$base/previous-web" "$handover_after_previous_web"; else rm -f "$base/previous-web"; fi
  if proxy_restore "$handover_proxy_saved"; then
    if [ "$handover_was" = active ]; then systemctl start "$unit" || true; fi
  else
    echo 'proxy service rollback failed; the panel remains stopped; inspect systemd journals' >&2
  fi
  exit "$status"
}

# Goes back to the preceding panel and proxy service ownership.
rollback() {
  local identity
  handover_before= handover_after= handover_web= handover_was= handover_proxy_saved= handover_profile= handover_after_web= handover_after_previous_web= handover_saved= handover_database=
  source "$here/proxy-handover.sh"
  source "$here/database-handover.sh"
  handover_after_previous=$(readlink "$base/previous" || true)
  handover_after=$(readlink "$base/current" || true)
  if [[ ! $handover_after =~ ^releases/[a-zA-Z0-9][a-zA-Z0-9._-]*$ ]]; then fail 'the current release was not found'; fi
  if [ -n "$rollback_id" ]; then
    handover_database=$(db_snapshot "$data" "$rollback_id") || fail 'the selected database backup is missing or invalid'
    identity=$(cat "$handover_database/build")
    [[ $identity =~ ^native:releases/[a-zA-Z0-9][a-zA-Z0-9._-]*$ ]] || fail 'the selected backup does not belong to a panel package'
    handover_before=${identity#native:}
  else
    handover_before=$handover_after_previous
  fi
  if [[ ! $handover_before =~ ^releases/[a-zA-Z0-9][a-zA-Z0-9._-]*$ ]] || [ ! -d "$base/$handover_before" ]; then
    fail 'there is no retained release to go back to'
  fi
  if [ "$handover_before" = "$handover_after" ]; then fail 'the selected release is already running'; fi
  handover_web=web/${handover_before##*/}
  handover_profile=$(proxy_profile "$handover_before")
  if [ -n "$rollback_id" ]; then
    if [ -L "$base/releases" ] || [ -L "$base/$handover_before" ] \
        || [ ! -f "$base/$handover_before/AmneziaGeo.Server.Api" ] || [ -L "$base/$handover_before/AmneziaGeo.Server.Api" ] \
        || [ ! -x "$base/$handover_before/AmneziaGeo.Server.Api" ]; then
      fail 'the selected release executable is unavailable'
    fi
    if [ -L "$base/web" ] || [ -L "$base/$handover_web" ] || [ -L "$base/$handover_web/index.html" ] || [ ! -f "$base/$handover_web/index.html" ]; then
      fail 'the selected release web interface is unavailable'
    fi
    if [ -L "$data/proxy-handover" ] || [ -L "$data/proxy-handover/releases" ] \
        || [ -L "$handover_profile" ] || [ -L "$handover_profile/panel.env" ] \
        || [ -L "$handover_profile/legacy" ] || [ ! -f "$handover_profile/legacy" ]; then
      fail 'the selected release proxy configuration is unavailable'
    fi
  else
    handover_database=$(db_find "$data" "native:$handover_before") || {
      [ ! -f "$data/server.db" ] || fail 'the matching database backup for the preceding release is missing; the running release was kept'
      handover_database=
    }
    if [ ! -d "$base/$handover_web" ]; then handover_web=$(readlink "$base/previous-web" || readlink "$base/wwwroot"); fi
  fi
  if [ ! -f "$handover_profile/panel.env" ]; then fail 'proxy ownership state is missing for the selected release'; fi
  proxy_check_restore_files "$handover_profile" || fail 'the selected proxy configuration cannot be restored'
  echo "restoring ${handover_before##*/} with its pre-upgrade database; the current database will be saved in $data/backup"
  own
  handover_was=$(systemctl is-active "$unit" || true)
  handover_after_web=$(readlink "$base/wwwroot")
  handover_after_previous_web=$(readlink "$base/previous-web" || true)
  install -d -m 700 "$data/proxy-handover"
  handover_proxy_saved=$(mktemp -d "$data/proxy-handover/transaction.XXXXXX")
  proxy_snapshot "$handover_proxy_saved" || fail 'could not snapshot proxy service ownership'
  trap 'rollback_failed $?' EXIT
  if [ "$handover_was" = active ]; then systemctl stop "$unit"; fi
  proxy_snapshot_files "$handover_proxy_saved" || fail 'could not snapshot legacy proxy configuration files'
  proxy_remember "$handover_after" "$handover_proxy_saved"
  handover_saved=$(keep_database "$handover_after")
  proxy_suspend_legacy "$handover_proxy_saved"
  proxy_restore "$handover_profile"
  carry_tunnel "$handover_before" "$handover_after"
  restore_database "$handover_database" || fail 'the preceding database could not be restored'
  point "$base/previous-web" "$handover_after_web"
  point "$base/wwwroot" "$handover_web"
  point "$base/current" "$handover_before"
  point "$base/previous" "$handover_after"
  if [ "$handover_was" = active ] && ! start_server; then fail "the server did not come up on ${handover_before##*/}"; fi
  trap - EXIT
  echo "the host runs ${handover_before##*/}, install.sh --rollback goes back to ${handover_after##*/}"
  echo "the matching database was restored; the database of the release before rollback is kept in $data/backup"
}

# Shows the releases the host keeps.
list() {
  echo "current   $(readlink "$base/current" || echo none)"
  echo "previous  $(readlink "$base/previous" || echo none)"
  echo "wwwroot   $(readlink "$base/wwwroot" || echo none)"
  echo
  ls -1 "$base/releases" "$base/web" 2>/dev/null || true
}

# Selects the proxy service of the installation.
configure_proxy() {
  local choice=$proxy_choice file=/etc/amneziageo-server/server.env
  if [ -z "$choice" ]; then
    if grep -q '^Proxy__Enabled=false$' "$file"; then choice=external
    elif [ -L "$base/previous" ] || [ -L "$base/current" ]; then choice=on
    else choice=off; fi
  fi
  if [ "$choice" = on ]; then
    bash "$here/proxy-install.sh"
  elif [ "$choice" = off ] && systemctl list-unit-files amneziageo-proxy.service --no-legend | grep -q '^amneziageo-proxy.service'; then
    bash "$here/proxy-install.sh" --disable
  fi
  sed '/^Proxy__Enabled=/d; /^Proxy__Isolated=/d' "$file" > "$file.next"
  if [ "$choice" = on ]; then
    printf 'Proxy__Enabled=true\nProxy__Isolated=true\n' >> "$file.next"
  else
    printf 'Proxy__Enabled=false\nProxy__Isolated=false\n' >> "$file.next"
  fi
  chmod 600 "$file.next"
  mv -f "$file.next" "$file"
}

proxy_only() {
  exec bash "$here/proxy-install.sh"
}

mode=whole
while [ $# -gt 0 ]; do
  case $1 in
    --ui) mode=web ;;
    --rollback)
      mode=rollback
      if [ $# -gt 1 ] && [[ $2 != --* ]]; then
        rollback_id=$2
        [ -n "$rollback_id" ] || usage
        shift
      fi
      ;;
    --list) mode=list ;;
    --force) force=1 ;;
    --with-proxy) proxy_choice=on ;;
    --external-proxy) proxy_choice=external ;;
    --without-proxy) proxy_choice=off ;;
    --proxy-only) mode=proxy_only ;;
    *) usage ;;
  esac
  shift
done

if [ "$(id -u)" != 0 ]; then
  fail "run this as root"
fi

if [ "$mode" = whole ] && [ ! -d "$here/publish" ] && [ -d "$here/wwwroot" ]; then
  mode=web
fi

case $mode in
  whole | web | rollback) lock_update ;;
esac
"$mode"
