// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using System.Text.RegularExpressions;
using JetBrains.Annotations;

namespace Grimoire.Domain;

/// <summary>A reaction's identity: one member's emoji on one message, with where the message is.</summary>
public sealed record ReactionKey(
    GuildId Guild,
    ChannelId Channel,
    MessageId Message,
    UserId User,
    ReactionEmoji Emoji
);

/// <summary>
///     The emoji of a reaction: either a server's custom emoji or a standard Unicode emoji. The hierarchy is
///     closed, so these two cases are the only ones that can exist.
/// </summary>
public closed partial record ReactionEmoji
{
    /// <summary>The longest stored form: <c>&lt;a:</c> plus a 32-character name, a colon, a 20-digit id and <c>&gt;</c>.</summary>
    internal const int MaxLength = 64;

    /// <summary>
    ///     What an embed shows: a standard emoji itself; a custom one as its markup, which Discord draws when the bot
    ///     can use the emoji and otherwise shows as its name; a deleted one by its id.
    /// </summary>
    public abstract string Display { get; }

    /// <summary>
    ///     An emoji as Discord sends it: id 0 is a standard Unicode emoji, any other id a custom one, whose name is
    ///     missing once the emoji is deleted.
    /// </summary>
    [Pure]
    public static Validation<Error, ReactionEmoji> Of(ulong id, string? name, bool isAnimated) =>
        id == 0
            ? Standard.Create(name).Map(standard => standard.As())
            : (
                name is null
                    ? Success<Error, Option<EmojiName>>(None)
                    : EmojiName.Create(name).Map(Some)
            )
                .Bind(emojiName => Custom.Create(new EmojiId(id), emojiName, isAnimated))
                .Map(custom => custom.As());

    /// <summary>Reads the stored form written by <see cref="ToString" />.</summary>
    internal static ReactionEmoji ParseFromDatabase(string value) =>
        CustomMarkup().Match(value) is { Success: true } markup
            ? Custom.ParseStored(markup)
            : Standard.ParseStored(value);

    [GeneratedRegex(@"^<(a?):([A-Za-z0-9_]*):([0-9]+)>$", RegexOptions.None, 1000)]
    private static partial Regex CustomMarkup();

    /// <summary>A server emoji. Discord leaves the name out when the emoji has since been deleted.</summary>
    public sealed record Custom : ReactionEmoji
    {
        private Custom(EmojiId id, Option<EmojiName> name, bool isAnimated)
        {
            this.Id = id;
            this.Name = name;
            this.IsAnimated = isAnimated;
        }

        public EmojiId Id { get; }

        /// <summary>None when the emoji has been deleted.</summary>
        public Option<EmojiName> Name { get; }

        public bool IsAnimated { get; }

        public override string Display =>
            this.Name.Match(
                _ => this.ToString(),
                () => $"deleted emoji ({this.Id.Value.ToString(CultureInfo.InvariantCulture)})"
            );

        /// <param name="name"><c>None</c> for an emoji that has been deleted.</param>
        public static Validation<Error, Custom> Create(
            EmojiId id,
            Option<EmojiName> name,
            bool isAnimated
        ) =>
            id.Value == 0
                ? new Invalid("A custom emoji must have an id.")
                : Success<Error, Custom>(new Custom(id, name, isAnimated));

        internal static Custom ParseStored(Match markup) =>
            (
                markup.Groups[2].Length == 0
                    ? Success<Error, Option<EmojiName>>(None)
                    : EmojiName.Create(markup.Groups[2].Value).Map(Some)
            )
                .Bind(name =>
                    Create(
                        new EmojiId(
                            ulong.Parse(markup.Groups[3].ValueSpan, CultureInfo.InvariantCulture)
                        ),
                        name,
                        markup.Groups[1].Length != 0
                    )
                )
                .Match(
                    Succ: emoji => emoji,
                    Fail: _ =>
                        throw new ArgumentException(
                            $"'{markup.Value}' is not a valid custom emoji.",
                            nameof(markup)
                        )
                );

        /// <summary>Discord's message markup, which is also the stored form.</summary>
        public override string ToString() =>
            $"<{(this.IsAnimated ? "a" : "")}:{this.Name.Map(name => name.Value).IfNone(string.Empty)}:{this.Id.Value.ToString(CultureInfo.InvariantCulture)}>";
    }

    /// <summary>A standard Unicode emoji, such as 👍, stored as the emoji itself.</summary>
    public sealed record Standard : ReactionEmoji
    {
        private Standard(string value)
        {
            this.Value = value;
        }

        public string Value { get; }

        public override string Display => this.Value;

        public static Validation<Error, Standard> Create(string? value) =>
            value switch
            {
                null or "" => new Invalid("A standard emoji cannot be empty."),
                { Length: > MaxLength } => new Invalid(
                    $"A standard emoji cannot be longer than {MaxLength} characters."
                ),
                _ when value.StartsWith('<') || value.Any(char.IsWhiteSpace) => new Invalid(
                    "A standard emoji cannot contain markup or spaces."
                ),
                _ => Success<Error, Standard>(new Standard(value)),
            };

        internal static Standard ParseStored(string value) =>
            Create(value)
                .Match(
                    Succ: emoji => emoji,
                    Fail: _ =>
                        throw new ArgumentException(
                            $"'{value}' is not a valid standard emoji.",
                            nameof(value)
                        )
                );

        public override string ToString() => this.Value;
    }

    /// <summary>This case as a <see cref="ReactionEmoji" />.</summary>
    public ReactionEmoji As() => this;
}

/// <summary>A custom emoji's name: 2 to 32 letters, digits or underscores.</summary>
public readonly partial record struct EmojiName
{
    private EmojiName(string value)
    {
        this.Value = value;
    }

    public string Value { get; }

    public static Validation<Error, EmojiName> Create(string? value) =>
        value is not null && ValidName().IsMatch(value)
            ? Success<Error, EmojiName>(new EmojiName(value))
            : new Invalid("A custom emoji name must be 2 to 32 letters, digits or underscores.");

    [GeneratedRegex(@"^[A-Za-z0-9_]{2,32}$", RegexOptions.None, 1000)]
    private static partial Regex ValidName();

    public override string ToString() => this.Value;
}

/// <summary>Whether a recorded reaction is still on its message.</summary>
public closed record ReactionState
{
    /// <summary>The state the <c>RemovedAt</c> column holds: none is present.</summary>
    [Pure]
    public static ReactionState Of(DateTimeOffset? removedAt) =>
        removedAt is { } at ? new Removed(at).As() : _presentState;

    /// <summary>The one <see cref="Present" /> state.</summary>
    private static readonly ReactionState _presentState = new Present();

    public sealed record Present : ReactionState;

    public sealed record Removed(DateTimeOffset At) : ReactionState;

    /// <summary>This case as a <see cref="ReactionState" />.</summary>
    public ReactionState As() => this;
}
