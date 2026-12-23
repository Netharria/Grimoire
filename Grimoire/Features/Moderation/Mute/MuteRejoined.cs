// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Features.Shared.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Moderation.Mute;

using Mute = Domain.Mute;

/// <summary>The member join's shell: it copies the ids and hands the effect to the runner.</summary>
[UsedImplicitly]
internal sealed class MuteRejoinedHandler(EventRunner runner)
    : IEventHandler<GuildMemberAddedEventArgs>
{
    public Task HandleEventAsync(DiscordClient sender, GuildMemberAddedEventArgs args)
    {
        var guild = args.Guild.GetGuildId();
        var user = args.Member.GetUserId();
        return runner.Run(MuteRejoined<GrimoireRuntime>.Handler, guild, () =>
            MuteRejoined<GrimoireRuntime>.Handle(guild, user)
        );
    }
}

/// <summary>
///     A member joins. Leaving and rejoining doesn't escape a mute: a mute still in force gives its role back. A
///     Pending one becomes Active; an Active one gets its role again and stays as it is. A mute past its end gives
///     nothing: the processor closes it. Does nothing, and queries nothing, while Moderation is off.
/// </summary>
public static class MuteRejoined<RT>
    where RT : Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, IAlertIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, IGuildLogIO>,
        Has<Eff<RT>, IGuildIssueIO>
{
    public static Eff<RT, Unit> Handle(GuildId guild, UserId user) =>
        Settings<RT>
            .IsEnabled(guild, Module.Moderation)
            .Bind(enabled => enabled ? Reapply(guild, user) : Effect.Done<RT>());

    private static Eff<RT, Unit> Reapply(GuildId guild, UserId user) =>
        from now in Clock<RT>.UtcNow
        from row in Db<RT>.QueryOptional<MuteSql.MuteRecord>(MuteSql.InForce(guild, user))
        from _ in Effect.ForSome(
            row.Map(record => record.ToMute()).Filter(mute => mute.EndTime > now),
            mute => Give(mute, now)
        )
        select unit;

    private static Eff<RT, Unit> Give(Mute mute, DateTimeOffset now) =>
        from configured in MuteOutcomes<RT>.Configured(mute.Guild)
        from application in MuteActions<RT>.Apply(mute, configured, "Rejoined while muted")
        from _ in AfterGive(mute, application, now)
        select unit;

    /// <summary>A Pending mute goes the processor's way (Active, or a retry); an Active one was given again.</summary>
    private static Eff<RT, Unit> AfterGive(
        Mute mute,
        MuteApplication application,
        DateTimeOffset now
    ) =>
        mute.State is ItemState.Pending
            ? MuteOutcomes<RT>.AfterApply(mute, application, now, MuteTelemetry.ViaRejoin)
            : Reapplied(mute, application, now);

    /// <summary>An Active mute's role given again. A failure is reported, not stored: there's no try to count.</summary>
    private static Eff<RT, Unit> Reapplied(
        Mute mute,
        MuteApplication application,
        DateTimeOffset now
    ) =>
        application switch
        {
            MuteApplication.Applied => from _ in MuteTelemetry<RT>.Restored(MuteTelemetry.ViaRejoin)
            from __ in GuildLogs<RT>.Post(
                mute.Guild,
                GuildLogType.Moderation,
                Eff<RT, GuildLogMessage>.Pure(
                    GuildLogMessage.Text(
                        mute.Guild,
                        GuildLogType.Moderation,
                        now,
                        MuteRejoined.RejoinedLog(mute.User)
                    )
                )
            )
            select unit,
            MuteApplication.Queued(var error, var failure) => failure.Match(
                None: () => Eff<RT, Unit>.Fail(error),
                Some: stored =>
                    stored switch
                    {
                        ItemFailure.Refused => Boundary<RT>.Quietly(
                            GuildIssues<RT>.Report(
                                GuildIssueCatalog.CannotMuteMember(mute.Guild, mute.User)
                            ),
                            Category,
                            "Could not report the mute issue to guild {GuildId}",
                            mute.Guild.Value
                        ),
                        ItemFailure.RoleGone => Boundary<RT>.Quietly(
                            GuildIssues<RT>.Report(GuildIssueCatalog.MuteRoleMissing(mute.Guild)),
                            Category,
                            "Could not report the mute issue to guild {GuildId}",
                            mute.Guild.Value
                        ),
                        ItemFailure.Defect => Eff<RT, Unit>.Fail(error),
                        _ => Effect.Done<RT>(),
                    }
            ),
            MuteApplication.AwaitingRejoin => Effect.Done<RT>(),
        };

    public const string Handler = "MuteRejoined";
    private const string Category = "Grimoire.Moderation.Mute";
}

public static class MuteRejoined
{
    /// <summary>A member who rejoined during their mute.</summary>
    [Pure]
    public static string RejoinedLog(UserId user) =>
        $"{MentionText.Of(user)} rejoined while muted; the mute role is back on.";
}
