# Sourced by the delivery test and Mac demo. The caller sets sample and uses strict mode.
unset COVE_SERVER COVE_KEY COVE_NAME COVE_WORKLOAD COVE_TRACE COVE_CORE CARGO_TARGET_DIR
app=
server=
tmp=$(mktemp -d)
cleanup() {
  for pid in "${app:-}" "${server:-}"; do
    if [[ -n "$pid" ]]; then
      kill "$pid" 2>/dev/null || true
      wait "$pid" 2>/dev/null || true
    fi
  done
  rm -rf "$tmp"
}
trap cleanup EXIT
if [[ "$1" == isolated ]]; then
  export CARGO_TARGET_DIR="$tmp/target"
fi
cargo build -q --locked --manifest-path "$sample/Cargo.toml" -p cove-server
COVE_KEY=$(openssl rand -hex 24)
export COVE_KEY
COVE_SERVER=127.0.0.1:0 "${CARGO_TARGET_DIR:-$sample/target}/debug/cove-server" >"$tmp/room.log" &
server=$!
for ((i=0; i<100; i++)); do
  kill -0 "$server"
  [[ -s "$tmp/room.log" ]] && break
  sleep 0.05
done
read -r _ _ _ COVE_SERVER <"$tmp/room.log"
[[ "$COVE_SERVER" =~ ^127\.0\.0\.1:[1-9][0-9]*$ ]]
export COVE_SERVER
