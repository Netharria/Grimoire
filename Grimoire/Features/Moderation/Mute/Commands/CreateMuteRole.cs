// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Diagnostics;
using Grimoire.Features.Shared.Diagnostics;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Moderation.Mute.Commands;

public partial class MuteAdminCommands
{
    [JetBrains.Annotations.UsedImplicitly]
    [Command("Create")]
    [Description("Creates a mute role and denies it in every channel.")]
    [ModuleGate(Module.Moderation)]
    [PrivateReply]
    public Task CreateMuteRoleAsync(CommandContext ctx)
        => runner.Run(ctx,
            invocation => ModeratorCall.Of(invocation, ModeratorCallInput.From(ctx)),
            CreateMuteRole<CommandRuntime>.Run);
}

/// <summary>
///     <c>/Mutes Create</c>: makes a role with no permissions, saves it as the mute role, logs it, then runs Fix with
///     the role added to the layout it read, so the gateway's role event needn't have arrived. Refused while the mute
///     role is set and present. A role saved by nobody, because the settings couldn't be written, is a reply, not a
///     failure: nothing after the save runs.
/// </summary>
public static class CreateMuteRole<RT>
    where RT : Has<Eff<RT>, ICommandIO>, Has<Eff<RT>, ITimeIO>, Has<Eff<RT>, ILogIO>, Has<Eff<RT>, ITelemetryIO>,
    Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, IGuildLogIO>
{
    private const string Category = "Grimoire.Moderation.Mute";

    public static Eff<RT, Reply> Run(ModeratorCall call) =>
        from _ in Command<RT>.Progress(FixEmbeds.CreateTitle, FixEmbeds.Creating)
        from config in Settings<RT>.Read<ModerationConfig>(call.Guild)
        from layout in Discord<RT>.GetLayout(call.Guild)
        from __ in Unset(MuteRoleState.Of(Optional(config.MuteRole), layout))
        from role in Discord<RT>.CreateRole(call.Guild, FixEmbeds.MuteRoleName, DiscordPermissions.None,
            FixEmbeds.Reason(FixEmbeds.Create, call))
        from saved in Save(call, role)
        from reply in Saved(call, layout, role, saved)
        select reply;

    /// <summary>Refused while a mute role is set and Discord still has it; a deleted one is replaced.</summary>
    private static Eff<RT, Unit> Unset(MuteRoleState state) =>
        state is MuteRoleState.Present(var role)
            ? Eff<RT, Unit>.Fail(FixEmbeds.AlreadySet(role))
            : Effect.Done<RT>();

    /// <summary>The role as the mute role, by the call's moderator. False when the settings couldn't be written.</summary>
    private static Eff<RT, bool> Save(ModeratorCall call, RoleSnapshot role) =>
        Settings<RT>.Update<ModerationConfig>(call, current => Fin.Succ(current with { MuteRole = role.Id }))
            .Map(_ => true)
            .Match(Succ: Fin.Succ, Fail: Fin.Fail<bool>)
            .Bind(saved => saved.Match(
                Succ: Eff<RT, bool>.Pure,
                Fail: error => error is Unavailable
                    ? Log<RT>.Warning(Category, None, "Created mute role {RoleId} but could not save it: {Reason}",
                            role.Id.Value, error.Message)
                        .Map(_ => false)
                    : Eff<RT, bool>.Fail(error)));

    /// <summary>Once saved: the mod log line, then Fix with the new role. Not saved: the reply that says so.</summary>
    private static Eff<RT, Reply> Saved(ModeratorCall call, GuildLayout layout, RoleSnapshot role, bool saved) =>
        saved
            ? from _ in Telemetry<RT>.Tag(Tags.Of((TelemetryNames.MutesCreateSaved, true)))
              from __ in GuildLogs<RT>.Post(FixEmbeds.RoleCreated(call, role))
              from ignores in Settings<RT>.Read<DiagnosticsIgnoreList>(call.Guild)
              from outcome in ApplyFix<RT>.Run(call, layout.WithRole(role),
                  Some(new ModerationFix(Some(role.Id), ignores)), _ => [], FixEmbeds.Create)
              select FixEmbeds.Created(role, outcome)
            : Telemetry<RT>.Tag(Tags.Of((TelemetryNames.MutesCreateSaved, false))).Map(_ => FixEmbeds.NotSaved(role));
}
