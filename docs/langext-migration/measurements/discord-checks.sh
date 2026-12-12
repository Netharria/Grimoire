#!/usr/bin/env bash
set -u

if [ -z "${DISCORD_TOKEN:-}" ]; then echo "Set DISCORD_TOKEN first." >&2; exit 1; fi

API=https://discord.com/api/v10
UA="DiscordBot (https://example.invalid, 1.0)"
BODY=$(mktemp)
FILE=$(mktemp --suffix=.txt)
trap 'rm -f "$BODY" "$FILE"' EXIT

SEND_MESSAGES=2048
VIEW_CHANNEL=1024
CONNECT=1048576
SPEAK=2097152

LAST=""

call() {
    local label=$1 method=$2 path=$3 data=${4:-} reason=${5:-}
    local args=(-s -o "$BODY" -w '%{http_code}' -X "$method" "$API$path"
        -H "Authorization: Bot $DISCORD_TOKEN" -H "User-Agent: $UA")
    [ -n "$data" ] && args+=(-H "Content-Type: application/json" --data "$data")
    [ -n "$reason" ] && args+=(-H "X-Audit-Log-Reason: $reason")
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

deny() { printf '{"type":0,"allow":"0","deny":"%s"}' "$1"; }

echo "== 1. Voice edits once the bot holds Connect (AQ-5)"
if need "1" MUTE VOICE_B; then
    call "1a deny View Channel to Muted (voice-b), bot holds it" PUT "/channels/$VOICE_B/permissions/$MUTE" "$(deny $VIEW_CHANNEL)"
    call "1b deny Connect to Muted (voice-b), bot holds it" PUT "/channels/$VOICE_B/permissions/$MUTE" "$(deny $CONNECT)"
    call "1c deny Speak to Muted (voice-b), bot lacks it" PUT "/channels/$VOICE_B/permissions/$MUTE" "$(deny $SPEAK)"
fi

echo
echo "== 2. Which 'parent' counts for denying a bit the bot lacks in the server (3.5 OQ-6)"
if need "2" MUTE CHILD OWN; then
    call "2a deny Send to Muted in a child; the category allows it" PUT "/channels/$CHILD/permissions/$MUTE" "$(deny $SEND_MESSAGES)"
    call "2b deny Send to Muted; only the channel's own overwrite allows it" PUT "/channels/$OWN/permissions/$MUTE" "$(deny $SEND_MESSAGES)"
fi

echo
echo "== 3. Lookups for guilds the bot can't reach (1.4 OQ-9)"
if need "3" BOGUS_GUILD; then
    call "3a GET guild: an id that isn't a guild" GET "/guilds/$BOGUS_GUILD"
fi
if need "3" NEVER_GUILD; then
    call "3b GET guild: a real guild the bot never joined" GET "/guilds/$NEVER_GUILD"
fi
if need "3" LEFT_GUILD; then
    call "3c GET guild: a guild the bot was removed from" GET "/guilds/$LEFT_GUILD"
    [ -n "${LEFT_MEMBER:-}" ] && call "3d GET member there" GET "/guilds/$LEFT_GUILD/members/$LEFT_MEMBER"
    [ -n "${LEFT_ROLE:-}" ] && call "3e GET role there" GET "/guilds/$LEFT_GUILD/roles/$LEFT_ROLE"
    [ -n "${LEFT_CHANNEL:-}" ] && call "3f GET channel there" GET "/channels/$LEFT_CHANNEL"
    [ -n "${LEFT_CHANNEL:-}" ] && [ -n "${LEFT_MESSAGE:-}" ] &&
        call "3g GET message there" GET "/channels/$LEFT_CHANNEL/messages/$LEFT_MESSAGE"
fi

echo
echo "== 4. Hidden and deleted channels and roles (3.8b, 3.8d)"
if need "4" MUTE HIDDEN; then
    call "4a GET a channel the bot can't see" GET "/channels/$HIDDEN"
    call "4b PUT an overwrite on it" PUT "/channels/$HIDDEN/permissions/$MUTE" "$(deny $SEND_MESSAGES)"
fi
if need "4" MUTE DELETED_CHANNEL; then
    call "4c GET a deleted channel" GET "/channels/$DELETED_CHANNEL"
    call "4d PUT an overwrite on it" PUT "/channels/$DELETED_CHANNEL/permissions/$MUTE" "$(deny $SEND_MESSAGES)"
fi
if need "4" GUILD DELETED_ROLE; then
    call "4e GET a deleted role" GET "/guilds/$GUILD/roles/$DELETED_ROLE"
fi

echo
echo "== 5. Deleting a message twice (1.4)"
if need "5" OWN; then
    call "5a POST a message" POST "/channels/$OWN/messages" '{"content":"check 5"}'
    id=$(json_id)
    if [ -n "$id" ]; then
        call "5b DELETE it" DELETE "/channels/$OWN/messages/$id"
        call "5c DELETE it again" DELETE "/channels/$OWN/messages/$id"
    fi
fi

echo
echo "== 6. Empty content and empty embed descriptions (C-1)"
if need "6" OWN; then
    call "6a POST empty content" POST "/channels/$OWN/messages" '{"content":""}'
    id=$(json_id); [ -n "$id" ] && call "   (cleanup)" DELETE "/channels/$OWN/messages/$id"
    call "6b POST an embed with an empty description" POST "/channels/$OWN/messages" '{"embeds":[{"description":""}]}'
    id=$(json_id); [ -n "$id" ] && call "   (cleanup)" DELETE "/channels/$OWN/messages/$id"
    call "6c POST an embed with only a title" POST "/channels/$OWN/messages" '{"embeds":[{"title":"check 6"}]}'
    id=$(json_id); [ -n "$id" ] && call "   (cleanup)" DELETE "/channels/$OWN/messages/$id"
fi

echo
echo "== 7. Two embeds over 6,000 characters together (L-5)"
if need "7" OWN; then
    a4000=$(printf 'a%.0s' $(seq 1 4000))
    b2900=$(printf 'b%.0s' $(seq 1 2900))
    b1900=$(printf 'b%.0s' $(seq 1 1900))
    call "7a 4,000 + 2,900 characters" POST "/channels/$OWN/messages" \
        "{\"embeds\":[{\"description\":\"$a4000\"},{\"description\":\"$b2900\"}]}"
    id=$(json_id); [ -n "$id" ] && call "   (cleanup)" DELETE "/channels/$OWN/messages/$id"
    call "7b 4,000 + 1,900 characters (control)" POST "/channels/$OWN/messages" \
        "{\"embeds\":[{\"description\":\"$a4000\"},{\"description\":\"$b1900\"}]}"
    id=$(json_id); [ -n "$id" ] && call "   (cleanup)" DELETE "/channels/$OWN/messages/$id"
fi

echo
echo "== 8. An attachment's URL after its message is deleted (L-1)"
if need "8" OWN; then
    echo "check 8" > "$FILE"
    code=$(curl -s -o "$BODY" -w '%{http_code}' -X POST "$API/channels/$OWN/messages" \
        -H "Authorization: Bot $DISCORD_TOKEN" -H "User-Agent: $UA" \
        --form-string 'payload_json={"content":"check 8"}' -F "files[0]=@$FILE;filename=check8.txt")
    LAST=$(cat "$BODY")
    printf '%-64s %s\n' "8a POST a message with a file" "$code"
    id=$(json_id)
    url=$(printf '%s' "$LAST" | python3 -c 'import json,sys; print(json.load(sys.stdin)["attachments"][0]["url"])' 2>/dev/null)
    if [ -n "$id" ] && [ -n "$url" ]; then
        printf '%-64s %s\n' "8b GET the URL while the message exists" "$(curl -s -o /dev/null -w '%{http_code}' "$url")"
        call "8c DELETE the message" DELETE "/channels/$OWN/messages/$id"
        sleep 10
        printf '%-64s %s\n' "8d GET the URL 10 s after the delete" "$(curl -s -o /dev/null -w '%{http_code}' "$url")"
        sleep 50
        printf '%-64s %s\n' "8e GET the URL 60 s after the delete" "$(curl -s -o /dev/null -w '%{http_code}' "$url")"
        echo "   URL, to try again later: $url"
    fi
fi

echo
echo "== 9. A 1,000-character audit log reason, and banning twice (branch review section 5)"
if need "9" GUILD TARGET_USER; then
    reason=$(printf 'r%.0s' $(seq 1 1000))
    call "9a ban with a 1,000-character reason" PUT "/guilds/$GUILD/bans/$TARGET_USER" '{}' "$reason"
    call "9b the audit log entry" GET "/guilds/$GUILD/audit-logs?action_type=22&limit=1"
    printf '%-64s %s\n' "   reason length stored" \
        "$(printf '%s' "$LAST" | python3 -c 'import json,sys; e=json.load(sys.stdin)["audit_log_entries"]; print(len(e[0].get("reason") or "") if e else "no entry")' 2>/dev/null)"
    call "9c ban again" PUT "/guilds/$GUILD/bans/$TARGET_USER" '{}' "check 9, second ban"
    call "9d unban" DELETE "/guilds/$GUILD/bans/$TARGET_USER"
    call "9e unban again" DELETE "/guilds/$GUILD/bans/$TARGET_USER"
fi
