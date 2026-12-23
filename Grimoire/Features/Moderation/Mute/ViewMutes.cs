// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared;
using Grimoire.Features.Shared.Commands;
using Grimoire.Features.Shared.MemberNames;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;
using LanguageExt.Traits;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Moderation.Mute;

public partial class MuteAdminCommands
{
    [UsedImplicitly]
    [Command("View")]
    [Description("View the current configured mute role and any active mutes.")]
    [PrivateReply]
    public Task ViewMutesAsync(CommandContext ctx) =>
        runner.Run(
            ctx,
            (invocation, call) => ModeratorCall.Of(invocation, call),
            ViewMutes<CommandRuntime>.Run
        );
}

/// <summary><c>/Mutes View</c>: the mute role, and every mute in force, paged.</summary>
public static class ViewMutes<RT>
    where RT : Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(ModeratorCall call) =>
        from moderation in Settings<RT>.Read<ModerationConfig>(call.Guild)
        from role in MuteRoleLookup<RT>.Of(call.Guild, moderation.MuteRole)
        from rows in Db<RT>.Query<MuteSql.Listed>(MuteSql.InForceIn(call.Guild, call.At))
        from listed in Present(call, rows)
        from _ in Telemetry<RT>.Tag(Tags.Of((MuteTelemetry.MutesViewListed, listed.Count)))
        select ViewMutes.Render(role, listed);

    /// <summary>Each row with whether the member is in the server, cache first, a few lookups at a time.</summary>
    private static Eff<RT, Seq<MuteListing>> Present(
        ModeratorCall call,
        Seq<MuteSql.Listed> rows
    ) =>
        Effect.InGroups(rows, LookupWidth, row =>
            Discord<RT>
                .FindMember(call.Guild, row.User)
                .Map(member => MuteListing.Of(row, member.IsSome))
        );

    /// <summary>How many member lookups run at once.</summary>
    private const int LookupWidth = 4;
}

public static class ViewMutes
{
    /// <summary>The mute role, then one line per mute in force, or "None".</summary>
    [Pure]
    public static Reply Render(MuteRoleState role, Seq<MuteListing> mutes) =>
        Reply.Pages(
            GrimoireColor.Purple,
            Title,
            TextPages.Of(
                Seq($"**Mute role:** {MuteRoleLookup.Text(role)}\n", "\n", "**Muted members**\n")
                    + (mutes.IsEmpty ? Seq("None") : mutes.Map(mute => Line(mute) + "\n"))
            )
        );

    public const string Title = "Mutes";

    /// <summary>
    ///     "Name
    ///     <@id>
    ///         · ends
    ///         <t:… :R>
    ///             ", then the state: a Pending mute isn't on the member yet, queued while they're
    ///             here and waiting for them to rejoin when they aren't; an Active one whose member left says so.
    /// </summary>
    [Pure]
    public static string Line(MuteListing mute)
    {
        var (name, kind) = MemberName.Of(mute.DisplayName, mute.Username, mute.User);
        var who = kind is MemberNameKind.Mention ? name : $"{name} {MentionText.Of(mute.User)}";
        var state = (mute.InServer, mute.Pending) switch
        {
            (false, true) => " (waiting for them to rejoin)",
            (false, false) => " (left the server)",
            (true, true) => " (queued)",
            _ => "",
        };
        return $"{who} · ends <t:{mute.EndsAt.ToUnixTimeSeconds()}:R>{state}";
    }
}

/// <summary>A mute in force as the list shows it: who, until when, whether it's on them yet, and whether they're here.</summary>
public sealed record MuteListing(
    UserId User,
    DateTimeOffset EndsAt,
    bool Pending,
    Option<string> DisplayName,
    Option<string> Username,
    bool InServer
)
{
    [Pure]
    public static MuteListing Of(MuteSql.Listed row, bool inServer) =>
        new(
            row.User,
            row.EndsAt,
            row.State == "Pending",
            Optional(row.DisplayName),
            Optional(row.Username),
            inServer
        );
}
