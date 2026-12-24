// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Diagnostics;
using Grimoire.Features.Shared;
using Grimoire.Features.Shared.Diagnostics;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Moderation.Mute;

public partial class MuteAdminCommands
{
    [UsedImplicitly]
    [Command("Create")]
    [Description("Creates a mute role and denies it in every channel.")]
    [PrivateReply]
    public Task CreateMuteRoleAsync(CommandContext ctx) =>
        runner.Run(
            ctx,
            (invocation, call) => ModeratorCall.Of(invocation, call),
            CreateMuteRole<CommandRuntime>.Run
        );
}

/// <summary>
///     <c>/Mutes Create</c>: makes a role with no permissions, saves it as the mute role, logs it, then runs Fix with
///     the role added to the layout it read. Refused while the mute role is set and present. A role saved by nobody,
///     because the settings couldn't be written, is a reply, not a
///     failure: nothing after the save runs.
/// </summary>
public static class CreateMuteRole<RT>
    where RT : Has<Eff<RT>, ICommandIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, IGuildLogIO>
{
    public static Eff<RT, Reply> Run(ModeratorCall call) =>
        from _ in Command<RT>.Progress(MuteEmbeds.CreateTitle, CreateMuteRole.Creating)
        from config in Settings<RT>.Read<ModerationConfig>(call.Guild)
        from layout in Discord<RT>.GetLayout(call.Guild)
        from __ in Unset(MuteRoleState.Of(Optional(config.MuteRole), layout))
        from role in Discord<RT>.CreateRole(
            call.Guild,
            CreateMuteRole.MuteRoleName,
            DiscordPermissions.None,
            FixEmbeds.Reason(MuteEmbeds.Create, call, [ModerationFixReasons.BotOverwrite])
        )
        from saved in Save(call, role)
        from reply in Saved(call, layout, role, saved)
        select reply;

    /// <summary>Refused while a mute role is set and Discord still has it; a deleted one is replaced.</summary>
    private static Eff<RT, Unit> Unset(MuteRoleState state) =>
        state is MuteRoleState.Present(var role)
            ? Eff<RT, Unit>.Fail(CreateMuteRole.AlreadySet(role))
            : Effect.Done<RT>();

    /// <summary>The role as the mute role, by the call's moderator. False when the settings couldn't be written.</summary>
    private static Eff<RT, bool> Save(ModeratorCall call, RoleSnapshot role) =>
        Settings<RT>
            .Update<ModerationConfig>(call, current =>
                Fin.Succ(current with { MuteRole = role.Id })
            )
            .Map(_ => true)
            .Match(Fin.Succ, Fin.Fail<bool>)
            .Bind(saved =>
                saved.Match(Eff<RT, bool>.Pure, error =>
                    error is Unavailable
                        ? Log<RT>
                            .Warning(
                                Category,
                                None,
                                "Created mute role {RoleId} but could not save it: {Reason}",
                                role.Id.Value,
                                error.Message
                            )
                            .Map(_ => false)
                        : Eff<RT, bool>.Fail(error)
                )
            );

    private const string Category = "Grimoire.Moderation.Mute";

    /// <summary>Once saved: the mod log line, then Fix with the new role. Not saved: the reply that says so.</summary>
    private static Eff<RT, Reply> Saved(
        ModeratorCall call,
        GuildLayout layout,
        RoleSnapshot role,
        bool saved
    ) =>
        saved
            ? from _ in Telemetry<RT>.Tag(Tags.Of((MuteTelemetry.MutesCreateSaved, true)))
            from __ in GuildLogs<RT>.Post(CreateMuteRole.RoleCreated(call, role))
            from ignores in Settings<RT>.Read<DiagnosticsIgnoreList>(call.Guild)
            from outcome in ApplyFix<RT>.Run(
                call,
                layout.WithRole(role),
                [ModerationDiagnostics.Rules(Some(role.Id), ignores)],
                _ => [],
                MuteEmbeds.Create
            )
            select CreateMuteRole.Created(role, outcome)
            : Telemetry<RT>
                .Tag(Tags.Of((MuteTelemetry.MutesCreateSaved, false)))
                .Map(_ => CreateMuteRole.NotSaved(role));
}

public static class CreateMuteRole
{
    /// <summary><c>/Mutes Create</c>'s refusal when the mute role is already set and present.</summary>
    [Pure]
    public static Invalid AlreadySet(RoleSnapshot role) =>
        new(
            $"<@&{role.Id.Value}> is already the mute role. Run `{FixEmbeds.FixCommand}` to update its permissions, or "
                + "`/Mutes Set` to choose another."
        );

    /// <summary><c>/Mutes Create</c>'s reply: the role made and saved, then Fix's summary, with Fix's report attached.</summary>
    [Pure]
    public static Reply Created(RoleSnapshot role, FixOutcome outcome) =>
        CreateMuteRole.After(
            MuteEmbeds.CreateTitle,
            $"Created <@&{role.Id.Value}> and saved it as the mute role.",
            outcome
        );

    /// <summary><c>/Mutes Create</c>'s reply when the role was made but the setting couldn't be saved.</summary>
    [Pure]
    public static Reply NotSaved(RoleSnapshot role) =>
        Reply.Of(
            GrimoireColor.Yellow,
            $"I made <@&{role.Id.Value}> but couldn't save it as the mute role. Run `/Mutes Set` with it to try again.",
            MuteEmbeds.CreateTitle
        );

    /// <summary>The mod log line for the new role.</summary>
    [Pure]
    public static GuildLogMessage RoleCreated(ModeratorCall call, RoleSnapshot role) =>
        GuildLogMessage.Text(
            call.Guild,
            GuildLogType.Moderation,
            call.At,
            $"<@{call.Acting.Moderator.Value}> created <@&{role.Id.Value}> to use as the mute role.",
            GrimoireColor.Purple
        );

    /// <summary>
    ///     Another command's reply that ends with Fix's summary: <paramref name="intro" />, then the summary, with Fix's
    ///     report attached.
    /// </summary>
    [Pure]
    public static Reply After(string title, string intro, FixOutcome outcome) =>
        FixEmbeds.WithReport(
            FixEmbeds.Embed(
                title,
                FixEmbeds.Colour(outcome),
                $"{intro}\n\n{FixEmbeds.Body(outcome, TextStyle.Markdown)}"
            ),
            outcome
        );

    public const string Creating = "Step 1 of 3: creating the mute role…";

    public const string MuteRoleName = "Muted";
}
