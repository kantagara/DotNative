#!/usr/bin/env bash
set -eu
[[ ${COVE_NAME:-} =~ ^[a-zA-Z0-9-]{1,24}$ ]] || { echo "Set COVE_NAME to 1-24 ASCII letters, digits or hyphens"; exit 1; }
[[ ${COVE_KEY:-} =~ ^[a-zA-Z0-9_-]{24,128}$ ]] || { echo "Set COVE_KEY to a random LAN room key"; exit 1; }
[[ ${COVE_SERVER:-} =~ ^([0-9]{1,3}\.){3}[0-9]{1,3}:[0-9]{1,5}$ ]] || { echo "Expected COVE_SERVER IPv4:port"; exit 1; }
[[ ${COVE_WORKLOAD:-} != 1 ]] || { echo "Unset COVE_WORKLOAD for live chat"; exit 1; }
IFS=.: read -r a b c d port <<< "$COVE_SERVER"
for octet in "$a" "$b" "$c" "$d"; do
  [[ $octet == 0 || $octet != 0* ]] && (( 10#$octet <= 255 )) || { echo "Invalid IPv4 address"; exit 1; }
done
(( 10#$port >= 1 && 10#$port <= 65535 )) || { echo "Invalid port"; exit 1; }
