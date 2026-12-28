#!/usr/bin/env bash
# Initializes the local HTTPS settings of a component.
component_prepare_config() (
  local component_role=$1 settings_dir=$2 prefix port config_work
  case $component_role in
    subscriptions) prefix=Subscriptions; port=${AMNEZIAGEO_COMPONENT_PORT:-2096} ;;
    proxy)
      umask 077
      mkdir -p "$settings_dir" || exit 1
      if [ ! -e "$settings_dir/proxies.json" ]; then
        printf '%s\n' '{"version":1,"proxies":[]}' > "$settings_dir/proxies.json" || exit 1
      fi
      touch "$settings_dir/service.env"
      exit $? ;;
    configs) prefix=Configs; port=2097 ;;
    *) return 2 ;;
  esac

  if [ -f "$settings_dir/$component_role.env" ]; then
    return 0
  fi

  if [[ ! $port =~ ^[1-9][0-9]{0,4}$ ]] || [ "$port" -gt 65535 ]; then
    printf 'invalid component port\n' >&2
    exit 1
  fi
  umask 077
  mkdir -p -- "$settings_dir" || exit 1
  config_work=$(mktemp -d "$settings_dir/.install.XXXXXXXX") || exit 1
  trap 'rm -rf -- "$config_work"' EXIT
  if [ ! -e "$settings_dir/tls" ]; then
    mkdir "$config_work/tls" || exit 1
    openssl req -new -x509 -nodes -days 365 -newkey ec \
      -pkeyopt ec_paramgen_curve:prime256v1 -sha256 -subj /CN=localhost \
      -addext 'subjectAltName=DNS:localhost,IP:127.0.0.1,IP:::1' \
      -addext 'basicConstraints=critical,CA:FALSE' \
      -addext 'keyUsage=critical,digitalSignature' -addext 'extendedKeyUsage=serverAuth' \
      -out "$config_work/tls/localhost.pem" -keyout "$config_work/tls/localhost.key" || exit 1
    mv -T -- "$config_work/tls" "$settings_dir/tls" || exit 1
  fi

  if [ ! -s "$settings_dir/tls/localhost.pem" ] || [ ! -s "$settings_dir/tls/localhost.key" ]; then
    printf '%s\n' "the local TLS certificate or key is missing in $settings_dir/tls" >&2
    exit 1
  fi

  {
    printf '%s__Listen__0=127.0.0.1\n' "$prefix"
    printf '%s__Port=%s\n' "$prefix" "$port"
    printf '%s__IsEnabled=true\n' "$prefix"
    printf '%s__Certificate=%s/tls/localhost.pem\n' "$prefix" "$settings_dir"
    printf '%s__CertificateKey=%s/tls/localhost.key\n' "$prefix" "$settings_dir"
  } > "$config_work/service.env" || exit 1
  mv -T -- "$config_work/service.env" "$settings_dir/$component_role.env"
)
