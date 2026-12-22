#!/usr/bin/env sh
DIR="$(cd "$(dirname "$0")" && pwd)"
CMP="$DIR/ompivec.exe"
RUNNER="$DIR/linux/omv_linux_runner"
SERVER="$DIR/linux/omv_server"
CMD="$1"; [ -z "$CMD" ] && CMD="help"; shift 2>/dev/null || true
ensure_runner() { [ -x "$RUNNER" ] || gcc -O2 -march=native "$DIR/linux/omv_linux_runner.c" -o "$RUNNER" -lX11 -lGL -lm -pthread; }
ensure_server() { [ -x "$SERVER" ] || gcc -O2 -std=c11 -Wall -Wextra "$DIR/linux/omv_server.c" -o "$SERVER" -pthread; }
case "$CMD" in
  install)    gcc -O2 -std=c11 -Wall -Wextra "$DIR/linux/omv_server.c" -o "$SERVER" -pthread; chmod +x "$DIR/linux/install_linux.sh" && "$DIR/linux/install_linux.sh" ;;
  serve)      ensure_server && "$SERVER" "$@" ;;
  run)        case "$1" in *.omc) ensure_runner && "$RUNNER" "$@" ;; *) OUT="${1%.omv}.elf"; mono "$CMP" "$1" "$OUT" --target linux && chmod +x "$OUT" && "./$OUT" ;; esac ;;
  bench)      ensure_runner && "$RUNNER" "$@" --bench ;;
  build)      mono "$CMP" "$@" ;;
  http)       mono "$CMP" --http "$@" ;;
  json)       mono "$CMP" --json "$@" ;;
  ws-ping)    mono "$CMP" --ws-ping "$@" ;;
  pack)       F="$1"; shift 2>/dev/null || true; mono "$CMP" "$F" --target omc "$@" ;;
  linux)      mono "$CMP" "$1" --target linux ;;
  dll)        mono "$CMP" "$1" --target dll ;;
  offsets)    mono "$CMP" "$1" --emit-offsets ;;
  inspect)    mono "$CMP" --inspect "$1" ;;
  emulate)    mono "$CMP" --emulate "$1" ;;
  to-audio)   mono "$CMP" --to-audio "$@" ;;
  from-audio) mono "$CMP" --from-audio "$@" ;;
  fix)        mono "$CMP" "$1" --fix ;;
  addon)      mono "$CMP" --addon "$@" ;;
  native)     ACT="$1"; shift 2>/dev/null || true; [ -z "$ACT" ] && ACT="list"; mono "$CMP" --native-"$ACT" "$@" ;;
  status)     [ -x "$SERVER" ] && echo "server: OK" || echo "server: run './omv.sh serve'"; [ -x "$RUNNER" ] && echo "runner: OK" || echo "runner: run './omv.sh install'"; command -v mono >/dev/null && mono "$CMP" --addon list || echo "mono: not installed" ;;
  *)          echo "omv 2.2.1 (Linux): install | serve | http | json | ws-ping | run | bench | build | pack | linux | dll | offsets | inspect | emulate | to-audio | from-audio | fix | addon | native | status" ;;
esac