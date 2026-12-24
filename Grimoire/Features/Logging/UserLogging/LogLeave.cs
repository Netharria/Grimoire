// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;
using UsedImplicitly = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Logging.UserLogging;

/// <summary>The shell: copies the member who left.</summary>
[UsedImplicitly]
internal sealed class MemberLeaveEvents(EventRunner runner)
    : IEventHandler<GuildMemberRemovedEventArgs>
{
    public Task HandleEventAsync(DiscordClient sender, GuildMemberRemovedEventArgs args)
    {
        var left = LeftMember.From(args);
        return runner.Run(LogLeave<GrimoireRuntime>.Handler, left.Guild, () =>
            LogLeave<GrimoireRuntime>.Run(left)
        );
    }
}

/// <summary>A member who left, as DSharpPlus knew them.</summary>
/// <param name="Joined">When the member joined; None when it isn't known.</param>
/// <param name="Roles">The member's roles, without @everyone.</param>
/// <param name="MemberCount">The guild's members, without this one.</param>
public sealed record LeftMember(
    GuildId Guild,
    UserId User,
    string Avatar,
    DateTimeOffset Created,
    Option<DateTimeOffset> Joined,
    Seq<RoleId> Roles,
    int MemberCount
)
{
    /// <summary>The member an event reports, through <see cref="Of" />.</summary>
    public static LeftMember From(GuildMemberRemovedEventArgs args) =>
        Of(
            args.Guild.GetGuildId(),
            args.Member.GetUserId(),
            args.Member.DisplayAvatarUrl,
            args.Member.CreationTimestamp,
            args.Member.JoinedAt,
            args.Member.Roles.Select(role => role.Id),
            args.Guild.MemberCount
        );

    /// <summary>
    ///     The member who left: a default join time is unknown, and the guild's own id among the roles is @everyone.
    /// </summary>
    [Pure]
    public static LeftMember Of(
        GuildId guild,
        UserId user,
        string avatar,
        DateTimeOffset created,
        DateTimeOffset joined,
        IEnumerable<ulong> roles,
        int memberCount
    ) =>
        new(
            guild,
            user,
            avatar,
            created,
            joined == default ? None : Some(joined),
            toSeq(
                roles.Where(role => role != guild.Value).Select(role => new RoleId(role)).ToArray()
            ),
            memberCount
        );
}

/// <summary>A leave: the member's cache entry goes, and the leave is logged. Their history stays as it is.</summary>
public static class LogLeave<RT>
    where RT : Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, IGuildLogIO>,
        Has<Eff<RT>, IKnownProfilesIO>
{
    public const string Handler = "GuildMemberRemoved";

    public static Eff<RT, Unit> Run(LeftMember left) =>
        from at in Clock<RT>.UtcNow
        from _ in KnownProfiles<RT>.Forget(left.Guild, left.User)
        from __ in GuildLogs<RT>.Post(
            GuildLogMessage.Embed(left.Guild, GuildLogType.UserLeft, at, LogLeave.Left(left, at))
        )
        select unit;
}

public static class LogLeave
{
    [Pure]
    public static DiscordEmbed Left(LeftMember left, DateTimeOffset at)
    {
        var roles = left.Roles.Map(role => $"<@&{role.Value}>");
        return new DiscordEmbedBuilder()
            .WithAuthor("User Left")
            .AddField("Name", UserLogEmbeds.Mention(left.User), true)
            .AddField("Created", Formatter.Timestamp(left.Created), true)
            .AddField(
                "Joined",
                left.Joined.Map(joined => Formatter.Timestamp(joined)).IfNone("Unknown"),
                true
            )
            .WithColor(GrimoireColor.Red)
            .WithThumbnail(left.Avatar)
            .WithFooter($"Total Members: {left.MemberCount}")
            .WithTimestamp(at)
            .AddMessageTextToFields(
                $"Roles[{roles.Count}]",
                roles.IsEmpty ? "None" : string.Join(' ', roles)
            )
            .Build();
    }
}
