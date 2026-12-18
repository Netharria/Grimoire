// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Services;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Leveling.Ignores;

/// <summary>Whether <c>/Ignore</c> leaves targets out of XP gain or lets them earn again.</summary>
public enum IgnoreDirection
{
    Ignore,
    Unignore
}

/// <summary>The command's arguments, as the shell copied them. Unchecked.</summary>
public sealed record IgnoreInput(ModeratorCallInput Call, IgnoreDirection Direction, Seq<IgnoreWord> Words)
{
    /// <summary>The channel option's words (all of text's), then each slash item as a role or member.</summary>
    public static Seq<IgnoreWord> WordsOf(IgnoreLead? lead, IEnumerable<SnowflakeObject>? items) =>
        (lead?.Words ?? []) + toSeq((items ?? []).Select(IgnoreWord (item) => item switch
        {
            DiscordRole role => new IgnoreWord.Known(new XpTarget.Role(new RoleId(role.Id))),
            DiscordChannel channel => new IgnoreWord.Known(new XpTarget.Channel(new ChannelId(channel.Id))),
            _ => new IgnoreWord.Known(new XpTarget.Member(new UserId(item.Id)))
        }).ToArray());
}

/// <summary>A change to the ignore list. Only <see cref="Validate" /> makes one: at least one word, all readable.</summary>
public sealed record IgnoreRequest
{
    public const string NothingNamed = "Name at least one channel, role or member.";

    private IgnoreRequest(ModeratorCall call, IgnoreDirection direction, Seq<IgnoreWord> words)
    {
        Call = call;
        Direction = direction;
        Words = words;
    }

    public ModeratorCall Call { get; }
    public IgnoreDirection Direction { get; }
    public Seq<IgnoreWord> Words { get; }

    /// <summary>Pure and applicative: the call, and words that are all channels, roles or members.</summary>
    [Pure]
    public static Validation<Error, IgnoreRequest> Validate(Invocation invocation, IgnoreInput input) =>
        (ModeratorCall.Of(invocation, input.Call), Readable(input.Words))
        .Apply((call, words) => new IgnoreRequest(call, input.Direction, words))
        .As();

    [Pure]
    private static Validation<Error, Seq<IgnoreWord>> Readable(Seq<IgnoreWord> words) =>
        words.IsEmpty
            ? Fail<Error, Seq<IgnoreWord>>(new Invalid(NothingNamed))
            : words.Find(word => word is IgnoreWord.Unreadable).Match(
                unreadable => Fail<Error, Seq<IgnoreWord>>(new Invalid(
                    $"I couldn't read `{((IgnoreWord.Unreadable)unreadable).Word}`. "
                    + "Use channel, role or member mentions or ids.")),
                () => Success<Error, Seq<IgnoreWord>>(words));
}

/// <summary>Turns the words into targets. Pure.</summary>
public static class IgnoreTargets
{
    public const string Everyone = "@everyone can't be ignored: turn leveling off with `/Modules` instead.";

    /// <summary>
    ///     Each word's target, without repeats: a bare id is a channel when the layout has one, else a role when it has
    ///     one, else a member. @everyone is refused.
    /// </summary>
    [Pure]
    public static Validation<Error, Seq<XpTarget>> Resolve(GuildId guild, Seq<IgnoreWord> words,
        Option<GuildLayout> layout)
    {
        var targets = toSeq(words.Map(word => Of(word, layout)).Somes().Distinct().ToArray());
        return targets.Exists(target => target is XpTarget.Role role && role.Id.Value == guild.Value)
            ? Fail<Error, Seq<XpTarget>>(new Invalid(Everyone))
            : Success<Error, Seq<XpTarget>>(targets);
    }

    [Pure]
    private static Option<XpTarget> Of(IgnoreWord word, Option<GuildLayout> layout) => word switch
    {
        IgnoreWord.Known known => known.Target,
        IgnoreWord.ById byId => Some(ById(byId.Id, layout)),
        _ => None
    };

    [Pure]
    private static XpTarget ById(ulong id, Option<GuildLayout> layout) =>
        layout.Exists(found => found.Channel(new ChannelId(id)).IsSome)
            ? new XpTarget.Channel(new ChannelId(id))
            : layout.Exists(found => found.Roles.Exists(role => role.Id.Value == id))
                ? new XpTarget.Role(new RoleId(id))
                : new XpTarget.Member(new UserId(id));

    /// <summary>The layout is needed for a bare id, and to name an ignored category.</summary>
    [Pure]
    public static bool NeedsLayout(Seq<IgnoreWord> words) =>
        words.Exists(word => word is IgnoreWord.ById or IgnoreWord.Known { Target: XpTarget.Channel });
}

/// <summary>
///     <c>/Ignore Add</c> and <c>Remove</c>: the targets, then one write. Saved names what changed, and is posted to the
///     mod log with who changed it; a write that changed nothing says so, and isn't.
/// </summary>
public static class ChangeIgnores<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(IgnoreRequest request) =>
        from layout in Layout(request)
        from targets in Effect.Validated<RT, Seq<XpTarget>>(
            IgnoreTargets.Resolve(request.Call.Guild, request.Words, layout))
        from write in Settings<RT>.Update<XpExclusions, IReadOnlySet<XpTarget>>(request.Call,
            exclusions => Fin.Succ(Change(request.Direction, exclusions, targets)))
        select LevelingEmbeds.IgnoresChanged(request.Call, request.Direction, targets, write, layout);

    private static Eff<RT, Option<GuildLayout>> Layout(IgnoreRequest request) =>
        IgnoreTargets.NeedsLayout(request.Words)
            ? Discord<RT>.GetLayout(request.Call.Guild).Map(Optional)
            : Eff<RT, Option<GuildLayout>>.Pure(None);

    private static (XpExclusions, IReadOnlySet<XpTarget>) Change(IgnoreDirection direction, XpExclusions exclusions,
        Seq<XpTarget> targets) =>
        direction is IgnoreDirection.Ignore ? exclusions.Add(targets) : exclusions.Remove(targets);
}
