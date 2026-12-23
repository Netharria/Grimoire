// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Moderation.Mute;

using Mute = Domain.Mute;

/// <summary>The guild download's shell: it copies the guild ids and hands the effect to the runner.</summary>
[UsedImplicitly]
internal sealed class MuteRestoreHandler(EventRunner runner)
    : IEventHandler<GuildDownloadCompletedEventArgs>
{
    public Task HandleEventAsync(DiscordClient sender, GuildDownloadCompletedEventArgs args)
    {
        var guilds = toSeq(args.Guilds.Keys.Select(id => new GuildId(id)).ToArray());
        return runner.Run(MuteRestore<GrimoireRuntime>.Handler, None, () =>
            MuteRestore<GrimoireRuntime>.Handle(guilds)
        );
    }
}

/// <summary>
///     The startup check: after a guild download, gives the role back to members whose mute is still Active but who
///     don't hold it, because they rejoined while the bot couldn't see the join. A role taken off by hand comes back
///     too: the mute is in force until <c>/Unmute</c> or its end.
/// </summary>
public static class MuteRestore<RT>
    where RT : Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, IGuildLogIO>,
        Has<Eff<RT>, IGuildIssueIO>
{
    /// <summary>Each mute on its own: a failure on one is logged, and the rest are still checked.</summary>
    public static Eff<RT, Unit> Handle(Seq<GuildId> guilds) =>
        from now in Clock<RT>.UtcNow
        from rows in Db<RT>.Query<MuteSql.MuteRecord>(MuteSql.ActiveInGuilds(guilds, now))
        from restored in RestoreEach(rows, now)
        from _ in Telemetry<RT>.Tag(
            Tags.Of(
                (MuteTelemetry.MutesChecked, rows.Count),
                (MuteTelemetry.MutesRestoredCount, restored)
            )
        )
        from __ in Log<RT>.Information(
            Category,
            "The startup check looked at {Checked} mutes and restored {Restored}",
            rows.Count,
            restored
        )
        select unit;

    /// <summary>How many mutes were given back, each tried one after another.</summary>
    private static Eff<RT, int> RestoreEach(Seq<MuteSql.MuteRecord> rows, DateTimeOffset now) =>
        rows.Map(row => row.ToMute())
            .Fold(Eff<RT, int>.Pure(0), (count, mute) =>
                count.Bind(sum => Attempted(mute, now).Map(one => one ? sum + 1 : sum))
            );

    private static Eff<RT, bool> Attempted(Mute mute, DateTimeOffset now) =>
        Boundary<RT>
            .Attempt(Restore(mute, now))
            .Bind(result =>
                result.Match(Eff<RT, bool>.Pure, error =>
                    Boundary<RT>.ShuttingDown.Bind(shuttingDown =>
                        shuttingDown
                            ? Eff<RT, bool>.Fail(error)
                            : from _ in Log<RT>.Warning(
                                Category,
                                Boundary<RT>.ExceptionOf(error),
                                "Could not restore mute {SinId} in guild {GuildId}: {Reason}",
                                mute.Sin.Value,
                                mute.Guild.Value,
                                error.Message
                            )
                            from __ in BotRefusals<RT>.Report(error, Category)
                            select false
                    )
                )
            );

    /// <summary>True when the role was given back.</summary>
    private static Eff<RT, bool> Restore(Mute mute, DateTimeOffset now) =>
        from enabled in Settings<RT>.IsEnabled(mute.Guild, Module.Moderation)
        from restored in RestoreWhen(enabled, mute, now)
        select restored;

    /// <summary>Nothing is given back while the module is off.</summary>
    private static Eff<RT, bool> RestoreWhen(bool enabled, Mute mute, DateTimeOffset now) =>
        enabled ? RestoreMember(mute, now) : Eff<RT, bool>.Pure(false);

    /// <summary>
    ///     Gives the role back to a present member who doesn't hold it. An absent member is skipped: the rejoin handler
    ///     gives it back when they return.
    /// </summary>
    private static Eff<RT, bool> RestoreMember(Mute mute, DateTimeOffset now) =>
        from member in Discord<RT>.FindMember(mute.Guild, mute.User)
        from restored in member.Match(
            None: () => Eff<RT, bool>.Pure(false),
            Some: present =>
                from configured in Settings<RT>
                    .Read<ModerationConfig>(mute.Guild)
                    .Map(config => Optional(config.MuteRole))
                from role in MuteActions<RT>.ResolveRole(mute.Guild, mute.MuteRole, configured)
                from given in role.Match(
                    None: () =>
                        (
                            configured.IsSome
                                ? GuildIssues<RT>.Report(
                                    GuildIssueCatalog.MuteRoleMissing(mute.Guild)
                                )
                                : Effect.Done<RT>()
                        ).Map(_ => false),
                    Some: found =>
                        MuteRoles.Holds(present, found)
                            ? Eff<RT, bool>.Pure(false)
                            : from _ in Discord<RT>.GrantRole(
                                mute.Guild,
                                mute.User,
                                found,
                                AuditReason
                            )
                            from __ in MuteTelemetry<RT>.Restored(MuteTelemetry.ViaStartup)
                            from ___ in GuildLogs<RT>.Post(
                                mute.Guild,
                                GuildLogType.Moderation,
                                Eff<RT, GuildLogMessage>.Pure(
                                    GuildLogMessage.Text(
                                        mute.Guild,
                                        GuildLogType.Moderation,
                                        now,
                                        MuteRestore.RestoredLog(mute.User)
                                    )
                                )
                            )
                            select true
                )
                select given
        )
        select restored;

    public const string Handler = "MuteRestore";
    private const string Category = "Grimoire.Moderation.Mute";
    public const string AuditReason = "Mute restored: rejoined while I was offline";
}

public static class MuteRestore
{
    /// <summary>The startup check's restore.</summary>
    [Pure]
    public static string RestoredLog(UserId user) =>
        $"{MentionText.Of(user)} rejoined while I was offline; the mute role is back on.";
}
