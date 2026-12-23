// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Data.Dapper;
using Grimoire.Extensions;
using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.Mute;
using Grimoire.Functional.Discord;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Features.Moderation.ModerationFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Moderation.Mute;

using Mute = Grimoire.Domain.Mute;

/// <summary>The mute tests' guild: ModerationFixture's, with the mute role at 40 and Moderation on.</summary>
internal static class MuteFixture
{
    public const string ReadModeration = "settings.read Moderation";
    public const string GetMember = "discord Discord.GetMember";
    public const string GetRole = "discord Discord.GetRole";
    public const string Grant = "discord Discord.GrantRole";
    public const string Revoke = "discord Discord.RevokeRole";
    public const string SendDm = "discord Discord.SendDirectMessage";

    public static readonly RoleSnapshot TheMuteRole = new(
        MuteRole,
        Guild,
        "Muted",
        40,
        DiscordPermissions.None,
        false
    );

    /// <summary>A test env with the mute role configured and existing, Moderation on, and every mute write answered.</summary>
    public static TestEnv Env()
    {
        var env = new TestEnv();
        env.Settings.Has(Guild, new ModerationConfig { MuteRole = MuteRole });
        env.Settings.Has(Guild, new ModuleStates { Moderation = true });
        env.Discord.Has(TheMuteRole);
        env.Discord.Has(new GuildSnapshot(Guild, GuildName, Owner));
        env.Database.Returns("Sins.Insert", SinNumber)
            .Affects(MuteSql.ReplaceInForceName, 0)
            .Affects(MuteSql.InsertPendingName, 1)
            .Affects(MuteSql.ActivateName, 1)
            .Affects(MuteSql.ExpireName, 1)
            .Affects(MuteSql.RemoveName, 1)
            .Affects(MuteSql.FailedName, 1)
            .Affects(MuteSql.ParkName, 1)
            .Returns<MuteSql.MuteRecord>(MuteSql.InForceName)
            .Returns<MuteSql.MuteRecord>(MuteSql.LatestUnliftedName);
        return env;
    }

    /// <summary>A target member below the moderator, holding the mute role when <paramref name="muted" />.</summary>
    public static MemberSnapshot Muted(bool muted = true, bool bot = false) =>
        muted ? Member(Target, 10, bot, (MuteRole, 40)) : Member(Target, 10, bot);

    public static Mute AMute(
        ItemState state,
        DateTimeOffset end,
        RoleId? role = null,
        int attempts = 0,
        SinId? sin = null
    ) =>
        new(
            Guild,
            Target,
            sin ?? SinNumber,
            role ?? MuteRole,
            new ModerationActor.Moderator(new ModeratorId(Moderator.Value)),
            At,
            end,
            state
        )
        {
            Retry = new OutboxRetry(attempts, None, None),
        };

    /// <summary>The row Dapper would read for <paramref name="mute" />.</summary>
    public static MuteSql.MuteRecord Row(Mute mute) =>
        new(
            mute.Sin.Value,
            (long)mute.Guild.Value,
            (long)mute.User.Value,
            mute.MuteRole.Map(role => (long)role.Value).ToNullable(),
            DatabaseColumns.ActorColumn(mute.SetBy),
            mute.SetAt,
            mute.EndTime,
            ItemRecords.StateName(mute.State),
            mute.State is ItemState.Active(var activated) ? activated : null,
            mute.State switch
            {
                ItemState.Expired(var at) => at,
                ItemState.Removed(var at, _, _) => at,
                _ => null,
            },
            mute.State is ItemState.Removed(_, var by, _) ? (long)by.Value : null,
            null,
            mute.Retry.Attempts,
            mute.Retry.NextAttempt.ToNullable(),
            mute.Retry.LastFailure.Map(failure => failure.ToString()).OrNull()
        );

    public static object? Parameter(TestEnv env, string statement, string name) =>
        Value(env.Database.Calls.Last(call => call.Name == statement).Parameters!, name);
}
