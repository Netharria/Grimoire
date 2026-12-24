// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using JetBrains.Annotations;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Shared.SettingsCleanup;

/// <summary>The shell: copies the deleted role and hands the effect to the runner.</summary>
[UsedImplicitly]
internal sealed class RoleDeletedHandler(EventRunner runner)
    : IEventHandler<GuildRoleDeletedEventArgs>
{
    public Task HandleEventAsync(DiscordClient sender, GuildRoleDeletedEventArgs args) =>
        this.Run(
            new DeletedRole(
                args.Guild.GetGuildId(),
                args.Role.GetRoleId(),
                DeletedNames.Of(args.Role.Name),
                new ModeratorId(sender.CurrentUser.Id)
            )
        );

    private Task Run(DeletedRole deleted) =>
        runner.Run(RoleDeleted<GrimoireRuntime>.Handler, deleted.Guild, () =>
            RoleDeleted<GrimoireRuntime>.Run(deleted)
        );
}

/// <summary>A role Discord deleted, and the bot, who writes the change. The name is only for the wording.</summary>
public sealed record DeletedRole(GuildId Guild, RoleId Role, Option<string> Name, ModeratorId Bot);

/// <summary>
///     A role is deleted in Discord: every setting of a module that's on that names it comes off (the mute role, a
///     reward, an XP exclusion, the diagnostics ignore list), written by the bot, and the moderators are told. A module
///     that's off is neither read nor written.
/// </summary>
public static class RoleDeleted<RT>
    where RT : Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, IGuildLogIO>,
        Has<Eff<RT>, IGuildIssueIO>
{
    public const string Handler = "ConfiguredRoleDeleted";

    public static Eff<RT, Unit> Run(DeletedRole deleted) =>
        from modules in Settings<RT>.Read<ModuleStates>(deleted.Guild)
        from removed in Cleanup<RT>.Many(
            deleted.Guild,
            deleted.Bot,
            modules,
            DeletedTargets.Role(deleted.Role)
        )
        from _ in SettingsCleanupTelemetry<RT>.Removed(removed, CleanupTrigger.Role)
        from __ in Cleanup<RT>.Tell(
            deleted.Guild,
            removed,
            () => SettingsCleanupEmbeds.Issue(deleted, removed),
            () => SettingsCleanupEmbeds.Line(deleted, removed)
        )
        select unit;
}
