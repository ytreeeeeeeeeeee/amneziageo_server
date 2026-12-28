#!/usr/bin/env bash

# Installs a standalone TLS component in its own Compose project.
component_docker_install() (
  local role=$1 image_ref=$2 service base etc data work had_compose='' running='' policy=no owner container=''
  case $role in
    subscriptions | configs | proxy) ;;
    *) printf 'unknown Docker component: %s\n' "$role" >&2; return 2 ;;
  esac
  if [ "$(id -u)" != 0 ]; then
    printf 'run this as root\n' >&2
    return 1
  fi
  if [[ ! $image_ref =~ ^[[:alnum:]][[:alnum:]./:_@-]*$ ]]; then
    printf 'invalid image reference for %s\n' "$role" >&2
    return 2
  fi

  local env_name=$role extra="" runtime=""
  if [ "$role" = proxy ]; then
    env_name=service
    extra='    entrypoint: ["tini", "--", "/opt/amneziageo-server/AmneziaGeo.Server.Proxy.Host", "serve"]
    healthcheck:
      test: ["CMD-SHELL", "test -S /run/amneziageo-proxy/control.sock && test -s /var/lib/amneziageo-proxy/status.json"]
      interval: 5s
      timeout: 3s
      retries: 5'
    runtime='      - /run/amneziageo-proxy:mode=0700'
  fi
  service=amneziageo-$role
  base=/opt/$service
  etc=/etc/$service
  data=/var/lib/$service
  umask 077
  install -d -m 700 /run/amneziageo-components || return 1
  exec 9>"/run/amneziageo-components/$role.lock" || return 1
  flock 9 || return 1

  if [ -e "$base/current" ] || [ -L "$base/current" ] || [ -f "/etc/systemd/system/$service.service" ]; then
    printf '%s is installed as a package\n' "$service" >&2
    return 1
  fi
  if ! docker image inspect "$image_ref" > /dev/null 2>&1; then
    docker pull "$image_ref" || return 1
  fi
  if owner=$(docker inspect --type container -f '{{index .Config.Labels "com.docker.compose.project.working_dir"}}' \
    "$service" 2> /dev/null); then
    container=1
    if [ "$owner" != "$base" ]; then
      printf 'the container %s belongs to another Compose project\n' "$service" >&2
      return 1
    fi
  fi
  if [ -f "$base/compose.yaml" ]; then
    had_compose=1
    if [ ! -f "$base/.env" ]; then
      printf '%s is missing its .env file\n' "$base" >&2
      return 1
    fi
  elif [ -n "$container" ] || [ -e "$base/.env" ] || [ -L "$base/.env" ]; then
    printf '%s already has a container or image settings without a compose project\n' "$service" >&2
    return 1
  fi

  if [ "$(docker inspect --type container -f '{{.State.Running}}' "$service" 2> /dev/null)" = true ]; then
    running=1
  fi

  if [ -n "$had_compose" ]; then
    policy=$(docker inspect --type container \
      -f '{{.HostConfig.RestartPolicy.Name}}{{if .HostConfig.RestartPolicy.MaximumRetryCount}}:{{.HostConfig.RestartPolicy.MaximumRetryCount}}{{end}}' \
      "$service" 2> /dev/null) || policy=$(sed -n 's/^AMNEZIAGEO_COMPONENT_RESTART=//p' "$base/.env")
    case $policy in
      no | always | unless-stopped | on-failure) ;;
      *) if [[ ! $policy =~ ^on-failure:[1-9][0-9]*$ ]]; then policy=no; fi ;;
    esac
  fi

  install -d -m 755 "$base" || return 1
  install -d -m 700 "$etc" "$data" || return 1
  component_prepare_config "$role" "$etc" || return 1
  work=$(mktemp -d "$base/.install.XXXXXXXX") || return 1
  trap 'rm -rf -- "$work"' EXIT
  if [ -n "$had_compose" ]; then
    cp -p "$base/.env" "$work/prior.env" || return 1
  else
    cat > "$work/compose.yaml" <<COMPOSE || return 1
name: $service
services:
  $role:
    image: \${AMNEZIAGEO_COMPONENT_IMAGE:?set the installed image}
    container_name: $service
$extra
    network_mode: host
    env_file:
      - $etc/$env_name.env
    volumes:
      - $data:/var/lib/$service
      - $etc:/etc/$service:ro
    read_only: true
    tmpfs:
      - /tmp
$runtime
    cap_drop: [ALL]
    cap_add: [NET_BIND_SERVICE]
    security_opt: ["no-new-privileges:true"]
    restart: "\${AMNEZIAGEO_COMPONENT_RESTART:-no}"
    logging:
      driver: json-file
      options:
        max-size: 10m
        max-file: "3"
COMPOSE
  fi
  printf 'AMNEZIAGEO_COMPONENT_IMAGE=%s\nAMNEZIAGEO_COMPONENT_RESTART=%s\n' \
    "$image_ref" "$policy" > "$work/component.env" || return 1
  mv -fT "$work/component.env" "$base/.env" || return 1
  if [ -z "$had_compose" ] && ! mv -fT "$work/compose.yaml" "$base/compose.yaml"; then
    rm -f "$base/.env"
    return 1
  fi

  unset AMNEZIAGEO_COMPONENT_IMAGE AMNEZIAGEO_COMPONENT_RESTART
  component_compose() {
    docker compose --project-name "$service" --project-directory "$base" \
      --env-file "$base/.env" -f "$base/compose.yaml" "$@"
  }
  if [ -n "$running" ]; then
    if component_compose up -d --wait --wait-timeout 60 "$role"; then
      return 0
    fi
  elif component_compose create "$role"; then
    return 0
  fi

  if [ -n "$had_compose" ]; then
    mv -fT "$work/prior.env" "$base/.env" || return 1
    if [ -n "$running" ]; then
      component_compose up -d --wait --wait-timeout 60 "$role" || \
        printf 'could not restart the previous %s image\n' "$service" >&2
    else
      component_compose create "$role" || printf 'could not restore the previous %s container\n' "$service" >&2
    fi
  else
    component_compose rm -f "$role" || return 1
    rm -f "$base/compose.yaml" "$base/.env"
  fi
  return 1
)
