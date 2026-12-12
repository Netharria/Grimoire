#!/usr/bin/env bash
set -u

for var in DISCORD_TOKEN BOT BOT_ROLE MUTE HIGH TEXT_A VOICE_A TEXT_B VOICE_B TEXT_C VOICE_C; do
    if [ -z "${!var:-}" ]; then echo "Set $var first." >&2; exit 1; fi
done

MANAGE_ROLES=268435456
MANAGE_MESSAGES=8192
SEND_MESSAGES=2048
CONNECT=1048576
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

echo "R-1 / R-2 / R-3: the bot's member overwrite (channels A)"
put "R-1  own member overwrite: Manage Roles" "$TEXT_A" "$BOT" 1 $MANAGE_ROLES 0
put "R-2  own member overwrite: + Manage Messages" "$TEXT_A" "$BOT" 1 $((MANAGE_ROLES | MANAGE_MESSAGES)) 0
put "R-3a mute role deny Send Messages (text A)" "$TEXT_A" "$MUTE" 0 0 $SEND_MESSAGES
put "R-3b own member overwrite: Manage Roles (voice A)" "$VOICE_A" "$BOT" 1 $MANAGE_ROLES 0
put "R-3c mute role deny Connect (voice A)" "$VOICE_A" "$MUTE" 0 0 $CONNECT

echo
echo "R-4: control, no Manage Roles overwrite (channels B)"
put "R-4a own member overwrite: Manage Messages" "$TEXT_B" "$BOT" 1 $MANAGE_MESSAGES 0
put "R-4b mute role deny Send Messages (text B)" "$TEXT_B" "$MUTE" 0 0 $SEND_MESSAGES
put "R-4c mute role deny Connect (voice B)" "$VOICE_B" "$MUTE" 0 0 $CONNECT

echo
echo "R-5: the bot's managed role overwrite (channels C)"
put "R-5a managed role overwrite: Manage Roles" "$TEXT_C" "$BOT_ROLE" 0 $MANAGE_ROLES 0
put "R-5b managed role overwrite: + Manage Messages" "$TEXT_C" "$BOT_ROLE" 0 $((MANAGE_ROLES | MANAGE_MESSAGES)) 0
put "R-5c mute role deny Send Messages (text C)" "$TEXT_C" "$MUTE" 0 0 $SEND_MESSAGES
put "R-5d managed role overwrite: Manage Roles (voice C)" "$VOICE_C" "$BOT_ROLE" 0 $MANAGE_ROLES 0
put "R-5e mute role deny Connect (voice C)" "$VOICE_C" "$MUTE" 0 0 $CONNECT

echo
echo "R-6: a role above the bot (text B)"
put "R-6  role above the bot: deny View Channel" "$TEXT_B" "$HIGH" 0 0 $VIEW_CHANNEL
