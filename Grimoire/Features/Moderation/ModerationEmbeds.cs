// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;

namespace Grimoire.Features.Moderation;

/// <summary>
///     The one moderation action embed and DM (MOD-3, spec 3.3 section 3.6). Pure. Mentions are built from ids, and an
///     embed never pings, so reasons are shown verbatim (MOD-68).
/// </summary>
public static class ModerationEmbeds
{
    /// <summary>What the reply shows for a ban whose event hasn't recorded it yet (UX 3).</summary>
    public const string NotRecordedYet = "Not recorded yet: it will appear in the mod log.";

    /// <summary>
    ///     Author, User, Sin Id, Moderator, Reason, Notified, colour and time. A part with no value is left out (OQ-3),
    ///     except a missing sin when <paramref name="sinMissing" /> says what to show instead.
    /// </summary>
    [Pure]
    public static DiscordEmbedBuilder Action(string title, UserId user, Option<SinId> sin,
        Option<ModerationActor> moderator, Option<ModerationReason> reason, Option<DirectMessageOutcome> dm,
        DiscordColor colour, DateTimeOffset at, Option<string> sinMissing = default)
    {
        var embed = new DiscordEmbedBuilder()
            .WithAuthor(title)
            .AddField("User", Mention(user), true);
        sin.Map(id => $"**{id}**").Match(value => Some(value), () => sinMissing)
            .IfSome(value => embed.AddField("Sin Id", value, true));
        moderator.Bind(MentionOf).IfSome(value => embed.AddField("Moderator", value, true));
        reason.IfSome(value => embed.AddField("Reason", value.Value));
        dm.IfSome(value => embed.AddField("Notified", Notified(value)));
        return embed.WithColor(colour).WithTimestamp(at);
    }

    /// <summary>What the member is sent. It names the server in bold, since they may share several with the bot.</summary>
    [Pure]
    public static DiscordEmbed DirectMessage(string author, string text, DiscordColor colour) =>
        new DiscordEmbedBuilder()
            .WithAuthor(author)
            .WithDescription(text)
            .WithColor(colour)
            .Build();

    /// <summary>" for {reason}", or nothing without one.</summary>
    [Pure]
    public static string ForReason(Option<ModerationReason> reason) =>
        reason.Match(value => $" for {value.Value}", () => string.Empty);

    /// <summary>Whether the member was told (Q3b, spec 3.2 OQ-2).</summary>
    [Pure]
    public static string Notified(DirectMessageOutcome dm) => dm switch
    {
        DirectMessageOutcome.Sent => "By DM",
        DirectMessageOutcome.NotInServer => "No: they aren't in the server",
        DirectMessageOutcome.Bot => "No: bots can't receive DMs",
        DirectMessageOutcome.Refused => "No: their DMs are closed",
        DirectMessageOutcome.Failed => "No: the DM couldn't be sent",
        // C# 15 can't prove this switch complete without closed (spec 4.1 Part B).
        _ => throw new UnreachableException($"Unhandled DM outcome {dm}.")
    };

    [Pure]
    public static string Mention(UserId user) => $"<@{user.Value}>";

    [Pure]
    public static string Mention(ModeratorId moderator) => $"<@{moderator.Value}>";

    /// <summary>A moderator's mention; None for the system, which has nobody to name.</summary>
    [Pure]
    public static Option<string> MentionOf(ModerationActor actor) => actor switch
    {
        ModerationActor.Moderator moderator => Mention(moderator.Id),
        _ => None
    };
}
