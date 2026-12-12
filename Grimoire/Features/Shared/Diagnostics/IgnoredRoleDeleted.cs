// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using JetBrains.Annotations;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Shared.Diagnostics;

/// <summary>The shell: copies the deleted role and hands the effect to the runner.</summary>
[UsedImplicitly]
internal sealed class IgnoredRoleDeletedHandler(EventRunner runner) : IEventHandler<GuildRoleDeletedEventArgs>
{
    public Task HandleEventAsync(DiscordClient sender, GuildRoleDeletedEventArgs args)
    {
        var deleted = new DeletedRole(args.Guild.GetGuildId(), args.Role.GetRoleId(), args.Role.Name,
            new ModeratorId(sender.CurrentUser.Id));
        return runner.Run(IgnoredRoleDeleted<GrimoireRuntime>.Handler, deleted.Guild,
            () => IgnoredRoleDeleted<GrimoireRuntime>.Run(deleted));
    }
}

/// <summary>A role Discord deleted, and the bot, who writes the change.</summary>
public sealed record DeletedRole(GuildId Guild, RoleId Role, string Name, ModeratorId Bot);

/// <summary>
///     A role is deleted in Discord: if it was ignored, it comes off the list, written by the bot, and the mod log is
///     told. Does nothing, and reads no list, while Moderation is off.
/// </summary>
public static class IgnoredRoleDeleted<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>, Has<Eff<RT>, IGuildLogIO>
{
    public const string Handler = "DiagnosticsIgnoredRoleDeleted";

    public static Eff<RT, Unit> Run(DeletedRole deleted) =>
        Settings<RT>.IsEnabled(deleted.Guild, Module.Moderation)
            .Bind(enabled => enabled ? TakeOff(deleted) : Effect.Done<RT>());

    private static Eff<RT, Unit> TakeOff(DeletedRole deleted) =>
        from write in Settings<RT>.Update<DiagnosticsIgnoreList, Seq<DiagnosticsTarget>>(deleted.Guild, deleted.Bot,
            list =>
            {
                var (document, removed) = list.Remove([new DiagnosticsTarget.Role(deleted.Role)]);
                return Fin.Succ((document, toSeq(removed)));
            })
        from _ in Told(deleted, write)
        select unit;

    private static Eff<RT, Unit> Told(DeletedRole deleted, Write<Seq<DiagnosticsTarget>> write) =>
        write.Match(
            saved: _ => GuildLogs<RT>.Post(deleted.Guild, GuildLogType.Moderation,
                Clock<RT>.UtcNow.Map(now => GuildLogMessage.Text(deleted.Guild, GuildLogType.Moderation, now,
                    DiagnosticsEmbeds.RoleDeleted(deleted.Role, deleted.Name), GrimoireColor.Purple))),
            unchanged: Effect.Done<RT>);
}
