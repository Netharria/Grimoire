// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared;
using LanguageExt;

namespace Grimoire.Features.Moderation;

/// <summary>
///     The one moderation action embed and DM. Pure. Mentions are built from ids, and an embed never pings, so reasons
///     are shown verbatim.
/// </summary>
public static class ModerationEmbeds
{
    /// <summary>What the reply shows for a ban whose event hasn't recorded it yet.</summary>
    public const string NotRecordedYet = "Not recorded yet: it will appear in the mod log.";

    /// <summary>
    ///     Author, User, Sin Id, Moderator, Reason, Notified, colour and time. A part with no value is left out, except
    ///     a missing sin when <paramref name="sinMissing" /> says what to show instead.
    /// </summary>
    [Pure]
    public static DiscordEmbedBuilder Action(string title, UserId user, Option<SinId> sin,
        Option<ModerationActor> moderator, Option<ModerationReason> reason, Option<DirectMessageOutcome> dm,
        DiscordColor colour, DateTimeOffset at, Option<string> sinMissing = default)
    {
        var embed = new DiscordEmbedBuilder()
            .WithAuthor(title)
            .AddField("User", MentionText.Of(user), true);
        sin.Map(id => $"**{id}**").Match(value => Some(value), () => sinMissing)
            .IfSome(value => embed.AddField("Sin Id", value, true));
        moderator.Bind(MentionOf).IfSome(value => embed.AddField("Moderator", value, true));
        reason.IfSome(value => embed.AddField("Reason", value.Value));
        dm.IfSome(value => embed.AddField("Notified", Notified(value)));
        return embed.WithColor(colour).WithTimestamp(at);
    }

    /// <summary>
    ///     What the member is sent: the author line, the text and the colour. Callers name the server in bold.
    /// </summary>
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

    /// <summary>Whether the member was told.</summary>
    [Pure]
    public static string Notified(DirectMessageOutcome dm) => dm switch
    {
        DirectMessageOutcome.Sent => "By DM",
        DirectMessageOutcome.NotInServer => "No: they aren't in the server",
        DirectMessageOutcome.Bot => "No: bots can't receive DMs",
        DirectMessageOutcome.Refused => "No: their DMs are closed",
        DirectMessageOutcome.Failed => "No: the DM couldn't be sent",
        _ => throw new UnreachableException($"Unhandled DM outcome {dm}.")
    };

    public const string NoReason = "No reason given";

    /// <summary>The reason as written, or <see cref="NoReason" />.</summary>
    [Pure]
    public static string ReasonText(Option<ModerationReason> reason) =>
        reason.Match(value => value.Value, () => NoReason);

    /// <summary>A moderator's mention; None for the system, which has nobody to name.</summary>
    [Pure]
    public static Option<string> MentionOf(ModerationActor actor) => actor switch
    {
        ModerationActor.Moderator moderator => MentionText.Of(moderator.Id),
        _ => None
    };
}
