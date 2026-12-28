#!/bin/sh
set -eu

address=$(printenv "${1}__Listen__0") || address=127.0.0.1
port=$(printenv "${1}__Port") || port=$2
case "$address" in
  0.0.0.0) address=127.0.0.1 ;;
  ::) address='[::1]' ;;
  *:*) address="[$address]" ;;
esac
curl -fksS --noproxy '*' --max-time 4 -o /dev/null "https://$address:$port/health"
