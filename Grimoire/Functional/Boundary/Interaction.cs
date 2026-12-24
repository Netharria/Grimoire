// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Settings.Enums;
using LanguageExt;

namespace Grimoire.Functional.Boundary;

/// <summary>
///     One action a feature answers: its name (the span's <c>grimoire.interaction.route</c>, from a bounded set), the
///     module it belongs to, the permission it needs, and the act, which starts from a <see cref="ModeratorCall" />.
/// </summary>
public sealed record InteractionRoute<RT>(
    string Name,
    Module Gate,
    DiscordPermission Requires,
    Func<Interaction, ModeratorCall, Eff<RT, Answer>> Act
);

/// <summary>
///     What a route's core may know about one button press, menu choice or modal submit, copied from DSharpPlus by the
///     runner. Its <see cref="Invocation" /> holds who, where and when, as a command's does.
/// </summary>
/// <param name="OnMessage">The interaction came from a message's component, whose message the answer can redraw.</param>
/// <param name="Values">A menu's chosen values, in order: ids for a role menu.</param>
/// <param name="Fields">A modal's text inputs, by custom id.</param>
/// <param name="Member">The invoker as the interaction carried them.</param>
public sealed record Interaction(
    Invocation Invocation,
    InteractionId Id,
    InteractionSource Source,
    bool OnMessage,
    Seq<string> Values,
    HashMap<string, string> Fields,
    Option<MemberSnapshot> Member
)
{
    /// <summary>The picked values that are roles, from the interaction's resolved data: a mentionable menu's roles.</summary>
    public Set<ulong> ResolvedRoles { get; init; }

    /// <summary>A modal's text input, or an empty text when it was left out.</summary>
    [Pure]
    public string Field(string customId) => this.Fields.Find(customId).IfNone(string.Empty);
}

/// <summary>
///     A component's or a modal's custom id: <c>feature:action:token</c>, where the token names the state the
///     component belongs to.
/// </summary>
public sealed record InteractionId(string Feature, string Action, string Token)
{
    /// <summary>Discord's limit on a custom id.</summary>
    public const int MaxLength = 100;

    /// <summary>The id as Discord stores it.</summary>
    public override string ToString() =>
        $"{this.Feature}{Separator}{this.Action}{Separator}{this.Token}";

    private const char Separator = ':';

    /// <summary>
    ///     Three parts, none empty, the last holding any further separators; anything else isn't one of ours. Pure.
    /// </summary>
    [Pure]
    public static Option<InteractionId> Parse(string? customId) =>
        customId?.Split(Separator, 3)
            is [{ Length: > 0 } feature, { Length: > 0 } action, { Length: > 0 } token]
            ? Some(new InteractionId(feature, action, token))
            : None;
}

/// <summary>Where an interaction came from.</summary>
public enum InteractionSource
{
    /// <summary>A button or a menu on a message.</summary>
    Component,

    /// <summary>A modal's submit.</summary>
    Modal,
}

/// <summary>
///     How a route answers: always the interaction's first response, a redrawn message or a modal. <see cref="Log" />,
///     if set, is posted after the answer.
/// </summary>
public closed record Answer
{
    public Option<GuildLogMessage> Log { get; init; }

    /// <summary>Posts <paramref name="log" /> after the answer.</summary>
    [Pure]
    public Answer Logged(GuildLogMessage log) => this with { Log = log };

    /// <summary>What a command's opening is as a button's answer: the same modal, or the message as a new one.</summary>
    [Pure]
    public static Answer Of(Opening opening) =>
        opening switch
        {
            Opening.Modal(var form) => new Modal(form),
            Opening.Message(var content) => new Private(content),
        };

    /// <summary>
    ///     The message the component sits on, redrawn: its text, embeds and components replaced with these. A
    ///     message with no components closes it. Only an ephemeral message is redrawn: from a public one, such as a
    ///     launcher, or a modal opened from a slash command, this is a new ephemeral message instead.
    /// </summary>
    public sealed record Update(DiscordInteractionResponseBuilder Message) : Answer;

    /// <summary>A modal. Only a button or a menu can answer with one.</summary>
    public sealed record Modal(DiscordModalBuilder Form) : Answer;

    /// <summary>A new ephemeral message, leaving the message the component sits on as it was.</summary>
    public sealed record Private(DiscordInteractionResponseBuilder Message) : Answer;

    /// <summary>This case as a <see cref="Answer" />.</summary>
    public Answer As() => this;
}

/// <summary>A slash command's first response when it opens something instead of replying.</summary>
public closed record Opening
{
    /// <summary>A modal.</summary>
    public sealed record Modal(DiscordModalBuilder Form) : Opening;

    /// <summary>A message with components, always ephemeral.</summary>
    public sealed record Message(DiscordInteractionResponseBuilder Content) : Opening;

    /// <summary>This case as a <see cref="Opening" />.</summary>
    public Opening As() => this;
}
