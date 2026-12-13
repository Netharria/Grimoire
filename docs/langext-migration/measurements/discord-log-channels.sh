#!/usr/bin/env bash
set -u

if [ -z "${DISCORD_TOKEN:-}" ]; then echo "Set DISCORD_TOKEN first." >&2; exit 1; fi

API=https://discord.com/api/v10
UA="DiscordBot (https://example.invalid, 1.0)"
BODY=$(mktemp)
FILE=$(mktemp --suffix=.txt)
trap 'rm -f "$BODY" "$FILE"' EXIT

LAST=""

call() {
    local label=$1 method=$2 path=$3 data=${4:-}
    local args=(-s -o "$BODY" -w '%{http_code}' -X "$method" "$API$path"
        -H "Authorization: Bot $DISCORD_TOKEN" -H "User-Agent: $UA")
    [ -n "$data" ] && args+=(-H "Content-Type: application/json" --data "$data")
    local code
    code=$(curl "${args[@]}")
    LAST=$(cat "$BODY")
    printf '%-64s %s %s\n' "$label" "$code" "$(printf '%s' "$LAST" | head -c 160)"
    sleep 1
}

need() {
    local section=$1; shift
    for var in "$@"; do
        if [ -z "${!var:-}" ]; then echo "$section: skipped (set $var)"; return 1; fi
    done
    return 0
}

json_id() { printf '%s' "$LAST" | python3 -c 'import json,sys; print(json.load(sys.stdin)["id"])' 2>/dev/null; }

cleanup() {
    local channel=$1 id
    id=$(json_id)
    [ -n "$id" ] && call "   (cleanup)" DELETE "/channels/$channel/messages/$id"
}

embed() { call "$1" POST "/channels/$2/messages" '{"embeds":[{"title":"log check","description":"'"$1"'"}]}'; cleanup "$2"; }

file() {
    local label=$1 channel=$2 code
    echo "log check" > "$FILE"
    code=$(curl -s -o "$BODY" -w '%{http_code}' -X POST "$API/channels/$channel/messages" \
        -H "Authorization: Bot $DISCORD_TOKEN" -H "User-Agent: $UA" \
        --form-string 'payload_json={"embeds":[{"title":"log check"}]}' -F "files[0]=@$FILE;filename=check.md")
    LAST=$(cat "$BODY")
    printf '%-64s %s %s\n' "$label" "$code" "$(printf '%s' "$LAST" | head -c 160)"
    sleep 1
    cleanup "$channel"
}

echo "== L-1. A text channel (the control)"
if need "L-1" TEXT; then
    embed "L-1a embed in a text channel" "$TEXT"
    file "L-1b embed and file in a text channel" "$TEXT"
fi

echo
echo "== L-2. A voice channel's chat, the bot without Connect"
if need "L-2" VOICE; then
    call "L-2a GET the voice channel" GET "/channels/$VOICE"
    embed "L-2b embed in its chat" "$VOICE"
    file "L-2c embed and file in its chat" "$VOICE"
fi

echo
echo "== L-3. A voice channel's chat, Connect allowed to the bot's role there"
if need "L-3" VOICE_CONNECT; then
    embed "L-3a embed in its chat" "$VOICE_CONNECT"
    file "L-3b embed and file in its chat" "$VOICE_CONNECT"
fi

echo
echo "== L-4. A stage channel's chat, the bot without Connect"
if need "L-4" STAGE; then
    embed "L-4a embed in its chat" "$STAGE"
fi

echo
echo "== L-5. A thread whose parent denies Send Messages but allows Send Messages in Threads"
if need "L-5" THREAD; then
    embed "L-5a embed in the thread" "$THREAD"
fi
if need "L-5" THREAD_NO_THREADS; then
    embed "L-5b embed in a thread whose parent allows Send Messages, denies Send Messages in Threads" "$THREAD_NO_THREADS"
fi
