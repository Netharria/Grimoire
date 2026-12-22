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

/// <summary>
///     One member's reaction on a logged message, as the migrations model maps the table. A member can react once with
///     each emoji, so reacting again after removing it revives the same reaction. Reactions are soft deleted and are
///     purged with their message.
/// </summary>
[UsedImplicitly]
public sealed record Reaction
{
    public required MessageId MessageId { get; init; }
    public Message? Message { get; init; }
    public required UserId UserId { get; init; }
    public required GuildId GuildId { get; init; }
    public required ReactionEmoji Emoji { get; init; }

    /// <summary>When the member most recently added this reaction.</summary>
    public required DateTimeOffset ReactedAt { get; init; }

    /// <summary>When the reaction was taken off the message, or <c>null</c> while it is still there.</summary>
    public DateTimeOffset? RemovedAt { get; init; }
}

/// <summary>A reaction's identity: one member's emoji on one message, with where the message is.</summary>
public sealed record ReactionKey(GuildId Guild, ChannelId Channel, MessageId Message, UserId User, ReactionEmoji Emoji);

/// <summary>Whether a recorded reaction is still on its message.</summary>
public abstract record ReactionState
{
    private ReactionState()
    {
    }

    public sealed record Present : ReactionState;

    public sealed record Removed(DateTimeOffset At) : ReactionState;

    /// <summary>The state the <c>RemovedAt</c> column holds: none is present.</summary>
    [Pure]
    public static ReactionState Of(DateTimeOffset? removedAt) =>
        removedAt is { } at ? new Removed(at) : new Present();
}

/// <summary>A custom emoji's name: 2 to 32 letters, digits or underscores.</summary>
public readonly partial record struct EmojiName
{
    private EmojiName(string value) => Value = value;

    public string Value { get; }

    public static Validation<Error, EmojiName> Create(string? value) =>
        value is not null && ValidName().IsMatch(value)
            ? Success<Error, EmojiName>(new EmojiName(value))
            : new Invalid("A custom emoji name must be 2 to 32 letters, digits or underscores.");

    public override string ToString() => Value;

    [GeneratedRegex(@"^[A-Za-z0-9_]{2,32}$", RegexOptions.None, 1000)]
    private static partial Regex ValidName();
}

/// <summary>
///     The emoji of a reaction: either a server's custom emoji or a standard Unicode emoji. The hierarchy is
///     closed, so these two cases are the only ones that can exist.
/// </summary>
public abstract partial record ReactionEmoji
{
    /// <summary>The longest stored form: <c>&lt;a:</c> plus a 32-character name, a colon, a 20-digit id and <c>&gt;</c>.</summary>
    internal const int MaxLength = 64;

    private ReactionEmoji()
    {
    }

    /// <summary>
    ///     What an embed shows: a standard emoji itself; a custom one as its markup, which Discord draws when the bot
    ///     can use the emoji and otherwise shows as its name; a deleted one by its id.
    /// </summary>
    public abstract string Display { get; }

    /// <summary>Reads the stored form written by <see cref="ToString" />.</summary>
    internal static ReactionEmoji ParseFromDatabase(string value)
        => CustomMarkup().Match(value) is { Success: true } markup
            ? Custom.ParseStored(markup)
            : Standard.ParseStored(value);

    [GeneratedRegex(@"^<(a?):([A-Za-z0-9_]*):([0-9]+)>$", RegexOptions.None, 1000)]
    private static partial Regex CustomMarkup();

    /// <summary>A server emoji. Discord leaves the name out when the emoji has since been deleted.</summary>
    public sealed record Custom : ReactionEmoji
    {
        private Custom(EmojiId id, Option<EmojiName> name, bool isAnimated)
        {
            Id = id;
            Name = name;
            IsAnimated = isAnimated;
        }

        public EmojiId Id { get; }

        /// <summary>None when the emoji has been deleted.</summary>
        public Option<EmojiName> Name { get; }

        public bool IsAnimated { get; }

        public override string Display =>
            Name.Match(_ => ToString(), () => $"deleted emoji ({Id.Value.ToString(CultureInfo.InvariantCulture)})");

        public static Validation<Error, Custom> Create(EmojiId id, string? name, bool isAnimated)
            => (id.Value, name) switch
            {
                (0, _) => new Invalid("A custom emoji must have an id."),
                (_, null) => Success<Error, Custom>(new Custom(id, None, isAnimated)),
                _ => EmojiName.Create(name).Map(valid => new Custom(id, valid, isAnimated))
            };

        internal static Custom ParseStored(Match markup)
            => Create(
                    new EmojiId(ulong.Parse(markup.Groups[3].ValueSpan, CultureInfo.InvariantCulture)),
                    markup.Groups[2].Length == 0 ? null : markup.Groups[2].Value,
                    markup.Groups[1].Length != 0)
                .Match(
                    Succ: emoji => emoji,
                    Fail: _ => throw new ArgumentException($"'{markup.Value}' is not a valid custom emoji.",
                        nameof(markup)));

        /// <summary>Discord's message markup, which is also the stored form.</summary>
        public override string ToString()
            => $"<{(IsAnimated ? "a" : "")}:{Name.Map(name => name.Value).IfNone(string.Empty)}:{Id.Value.ToString(CultureInfo.InvariantCulture)}>";
    }

    /// <summary>A standard Unicode emoji, such as 👍, stored as the emoji itself.</summary>
    public sealed record Standard : ReactionEmoji
    {
        private Standard(string value)
        {
            Value = value;
        }

        public string Value { get; }

        public override string Display => Value;

        public static Validation<Error, Standard> Create(string? value)
            => value switch
            {
                null or "" => new Invalid("A standard emoji cannot be empty."),
                { Length: > MaxLength }
                    => new Invalid($"A standard emoji cannot be longer than {MaxLength} characters."),
                _ when value.StartsWith('<') || value.Any(char.IsWhiteSpace)
                    => new Invalid("A standard emoji cannot contain markup or spaces."),
                _ => Success<Error, Standard>(new Standard(value))
            };

        internal static Standard ParseStored(string value)
            => Create(value).Match(
                Succ: emoji => emoji,
                Fail: _ => throw new ArgumentException($"'{value}' is not a valid standard emoji.", nameof(value)));

        public override string ToString() => Value;
    }
}
