DO $$
DECLARE
    g_guild      CONSTANT numeric := 111000111000111001;

    g_chan_ignored  CONSTANT numeric := 222000222000222001;
    g_chan_lock     CONSTANT numeric := 222000222000222002;
    g_chan_msglog   CONSTANT numeric := 222000222000222003;
    g_chan_spam     CONSTANT numeric := 222000222000222004;

    g_mod_log_chan    CONSTANT numeric := 200900200900200901;
    g_user_cmd_chan   CONSTANT numeric := 200800200800200801;
    g_lvl_log_chan    CONSTANT numeric := 200700200700200701;
    g_del_log_chan    CONSTANT numeric := 200600200600200601;
    g_bulk_log_chan   CONSTANT numeric := 200500200500200501;
    g_edit_log_chan   CONSTANT numeric := 200400200400200401;
    g_pub_ban_chan    CONSTANT numeric := 200300200300200301;
    g_join_chan       CONSTANT numeric := 200200200200200201;
    g_leave_chan      CONSTANT numeric := 200100200100200101;
    g_uname_chan      CONSTANT numeric := 200050200050200051;
    g_nick_chan       CONSTANT numeric := 200040200040200041;
    g_avatar_chan     CONSTANT numeric := 200030200030200031;

    g_user       CONSTANT numeric := 333000333000333001;
    g_mute_role  CONSTANT numeric := 444000444000444001;
    g_rwrd_role  CONSTANT numeric := 444000444000444002;
BEGIN
    INSERT INTO public."Users" ("Id")
    VALUES (g_user)
    ON CONFLICT DO NOTHING;

    INSERT INTO public."Guilds" ("Id", "ModChannelLog", "UserCommandChannelId")
    VALUES (g_guild, NULL, NULL)
    ON CONFLICT DO NOTHING;

    INSERT INTO public."Channels" ("Id", "GuildId")
    VALUES
        (g_chan_ignored,  g_guild),
        (g_chan_lock,     g_guild),
        (g_chan_msglog,   g_guild),
        (g_chan_spam,     g_guild),
        (g_mod_log_chan,  g_guild),
        (g_user_cmd_chan, g_guild)
    ON CONFLICT DO NOTHING;

    UPDATE public."Guilds"
    SET "ModChannelLog"      = g_mod_log_chan,
        "UserCommandChannelId" = g_user_cmd_chan
    WHERE "Id" = g_guild
      AND "ModChannelLog" IS NULL;

    INSERT INTO public."Roles" ("Id", "GuildId")
    VALUES
        (g_mute_role, g_guild),
        (g_rwrd_role, g_guild)
    ON CONFLICT DO NOTHING;

    INSERT INTO public."Members" ("UserId", "GuildId")
    VALUES (g_user, g_guild)
    ON CONFLICT DO NOTHING;

    INSERT INTO public."GuildCommandsSettings" ("GuildId", "ModuleEnabled")
    VALUES (g_guild, true)
    ON CONFLICT DO NOTHING;

    INSERT INTO public."GuildLevelSettings"
        ("GuildId", "ModuleEnabled", "TextTime", "Base", "Modifier", "Amount", "LevelChannelLogId")
    VALUES
        (g_guild, true, INTERVAL '5 minutes', 20, 60, 8, NULL)
    ON CONFLICT DO NOTHING;

    INSERT INTO public."GuildMessageLogSettings"
        ("GuildId", "ModuleEnabled", "DeleteChannelLogId", "BulkDeleteChannelLogId", "EditChannelLogId")
    VALUES
        (g_guild, true, NULL, NULL, NULL)
    ON CONFLICT DO NOTHING;

    INSERT INTO public."GuildModerationSettings"
        ("GuildId", "ModuleEnabled", "AntiSpamEnabled", "PublicBanLog", "AutoPardonAfter", "MuteRole")
    VALUES
        (g_guild, true, true, NULL, INTERVAL '365 days', g_mute_role)
    ON CONFLICT DO NOTHING;

    INSERT INTO public."GuildUserLogSettings"
        ("GuildId", "ModuleEnabled", "JoinChannelLogId", "LeaveChannelLogId",
         "UsernameChannelLogId", "NicknameChannelLogId", "AvatarChannelLogId")
    VALUES
        (g_guild, true, NULL, NULL, NULL, NULL, NULL)
    ON CONFLICT DO NOTHING;

    INSERT INTO public."IgnoredChannels" ("ChannelId", "GuildId")
    VALUES (g_chan_ignored, g_guild)
    ON CONFLICT DO NOTHING;

    INSERT INTO public."IgnoredMembers" ("UserId", "GuildId")
    VALUES (g_user, g_guild)
    ON CONFLICT DO NOTHING;

    INSERT INTO public."IgnoredRoles" ("RoleId", "GuildId")
    VALUES (g_mute_role, g_guild)
    ON CONFLICT DO NOTHING;

    INSERT INTO public."Locks"
        ("ChannelId", "GuildId", "ModeratorId", "Reason",
         "PreviouslyAllowed", "PreviouslyDenied", "EndTime")
    VALUES
        (g_chan_lock, g_guild, g_user, 'Test lock for migration verification',
         0, 1024, NOW() + INTERVAL '1 hour')
    ON CONFLICT DO NOTHING;

    IF NOT EXISTS (
        SELECT 1 FROM public."Mutes"
        WHERE "UserId" = g_user AND "GuildId" = g_guild
    ) THEN
        WITH new_sin AS (
            INSERT INTO public."Sins"
                ("UserId", "GuildId", "Reason", "SinOn", "SinType")
            VALUES
                (g_user, g_guild, 'Test mute sin for migration verification',
                 NOW(), 1)
            RETURNING "Id"
        )
        INSERT INTO public."Mutes" ("SinId", "UserId", "GuildId", "EndTime")
        SELECT "Id", g_user, g_guild, NOW() + INTERVAL '2 hours'
        FROM new_sin;
    END IF;

    INSERT INTO public."Rewards" ("RoleId", "GuildId", "RewardLevel", "RewardMessage")
    VALUES (g_rwrd_role, g_guild, 10, 'Congratulations on reaching level 10!')
    ON CONFLICT DO NOTHING;

    INSERT INTO public."MessagesLogChannelOverrides" ("ChannelId", "GuildId", "ChannelOption")
    VALUES (g_chan_msglog, g_guild, 0)
    ON CONFLICT DO NOTHING;

    INSERT INTO public."SpamFilterOverrides" ("ChannelId", "GuildId", "ChannelOption")
    VALUES (g_chan_spam, g_guild, 1)
    ON CONFLICT DO NOTHING;

    RAISE NOTICE 'Seed data ready for test guild %', g_guild;
END $$;
