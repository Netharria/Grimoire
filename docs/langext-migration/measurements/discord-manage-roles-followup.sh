#!/usr/bin/env bash
set -u

for var in DISCORD_TOKEN MUTE TEXT_B TEXT_C VOICE_B; do
    if [ -z "${!var:-}" ]; then echo "Set $var first." >&2; exit 1; fi
done

SEND_MESSAGES=2048
VIEW_CHANNEL=1024

put() {
    local label=$1 channel=$2 target=$3 type=$4 allow=$5 deny=$6
    local body code
    body=$(mktemp)
    code=$(curl -s -o "$body" -w '%{http_code}' -X PUT \
        "https://discord.com/api/v10/channels/$channel/permissions/$target" \
        -H "Authorization: Bot $DISCORD_TOKEN" \
        -H "User-Agent: DiscordBot (https://example.invalid, 1.0)" \
        -H "Content-Type: application/json" \
        --data "{\"type\":$type,\"allow\":\"$allow\",\"deny\":\"$deny\"}")
    if [ "$code" = "204" ]; then
        printf '%-58s allowed (204)\n' "$label"
    else
        printf '%-58s refused (%s) %s\n' "$label" "$code" "$(cat "$body")"
    fi
    rm -f "$body"
    sleep 1
}

put "R-7a mute role deny Send Messages (text B, member set)" "$TEXT_B" "$MUTE" 0 0 $SEND_MESSAGES
put "R-7b mute role deny Send Messages (text C, role set)" "$TEXT_C" "$MUTE" 0 0 $SEND_MESSAGES
put "R-8  mute role deny View Channel (voice B)" "$VOICE_B" "$MUTE" 0 0 $VIEW_CHANNEL
