// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Shared.Commands;

/// <summary>
///     Points a log at a channel, or turns it off: the channel is checked before anything is written; a change is
///     posted to the mod log, an unchanged setting isn't.
/// </summary>
public static class LogChannelSetting<RT>
    where RT : Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Set<T>(LogChannelRequest request)
        where T : class, ILogChannelDocument<T> =>
        from target in Chosen(request.Call, request.Choice, channel => Checked(request, channel))
        from write in Settings<RT>.Update<T>(request.Call, document =>
            Fin.Succ(
                document.WithLogChannel(
                    request.Log.Type,
                    target.Map(channel => channel.Id).ToNullable()
                )
            )
        )
        select LogChannelSetting.Render(request, target, write.Match(_ => true, () => false));

    /// <summary>
    ///     The chosen channel, looked up when given by id and passed through <paramref name="check" />; None for off,
    ///     without a lookup. A text-named channel Discord doesn't have, or in another server, is <c>Invalid</c>.
    /// </summary>
    public static Eff<RT, Option<ChannelSnapshot>> Chosen(
        ModeratorCall call,
        ChannelChoice choice,
        Func<ChannelSnapshot, Eff<RT, ChannelSnapshot>> check
    ) =>
        choice switch
        {
            ChannelChoice.ById byId => Discord<RT>.GetChannel(byId.Channel).Bind(check).Map(Some),
            ChannelChoice.Named named => InThisServer(call, named.Channel).Bind(check).Map(Some),
            ChannelChoice.Picked picked => check(picked.Channel).Map(Some),
            ChannelChoice.Off => Eff<RT, Option<ChannelSnapshot>>.Pure(None),
        };

    private static Eff<RT, ChannelSnapshot> InThisServer(ModeratorCall call, ChannelId channel) =>
        Effect
            .OrNone(Discord<RT>.GetChannel(channel))
            .Bind(found =>
                Effect.Require<RT, ChannelSnapshot>(
                    found.Filter(snapshot => snapshot.Guild == Some(call.Guild)),
                    new Invalid(ChannelChoice.NotFound)
                )
            );

    private static Eff<RT, ChannelSnapshot> Checked(
        LogChannelRequest request,
        ChannelSnapshot channel
    ) =>
        from permissions in Discord<RT>.PermissionsIn(
            request.Call.Guild,
            channel.Id,
            request.Call.Acting.Bot.User.Id
        )
        from checkedChannel in Effect.Validated<RT, ChannelSnapshot>(
            LogChannelCheck.Of(
                channel,
                permissions,
                request.Log.Needs,
                request.Call.Acting.Bot.User.Id
            )
        )
        select checkedChannel;
}

/// <summary>The setter's wording. Pure.</summary>
public static class LogChannelSetting
{
    /// <summary>
    ///     Green and logged when the setting changed; yellow, saying it's already so, when it didn't.
    /// </summary>
    [Pure]
    public static Reply Render(
        LogChannelRequest request,
        Option<ChannelSnapshot> target,
        bool changed
    ) => Render(request.Call, request.Log.Name, request.Log.Color, target, changed);

    /// <summary>
    ///     A channel setting named <paramref name="name" />: green and logged when it changed; yellow, saying it's
    ///     already so, when it didn't.
    /// </summary>
    [Pure]
    public static Reply Render(
        ModeratorCall call,
        string name,
        DiscordColor colour,
        Option<ChannelSnapshot> target,
        bool changed
    )
    {
        var moderator = MentionText.Of(call.Acting.Moderator);
        return target.Match(
            channel =>
                changed
                    ? Logged(
                        call,
                        colour,
                        $"Updated {name} to {MentionText.Of(channel.Id)}",
                        $"{moderator} updated {name} to {MentionText.Of(channel.Id)}."
                    )
                    : Reply.Of(
                        GrimoireColor.Yellow,
                        $"{Capitalized(name)} is already {MentionText.Of(channel.Id)}."
                    ),
            () =>
                changed
                    ? Logged(call, colour, $"Disabled {name}.", $"{moderator} disabled {name}.")
                    : Reply.Of(GrimoireColor.Yellow, $"{Capitalized(name)} is already off.")
        );
    }

    private static Reply Logged(
        ModeratorCall call,
        DiscordColor colour,
        string reply,
        string log
    ) =>
        Reply
            .Of(colour, reply)
            .Logged(
                GuildLogMessage.Text(call.Guild, GuildLogType.Moderation, call.At, log, colour)
            );

    private static string Capitalized(string name) =>
        name.Length == 0 ? name : char.ToUpperInvariant(name[0]) + name[1..];
}

/// <summary>A log-channel change that may be made. Only <see cref="Validate" /> makes one.</summary>
public sealed record LogChannelRequest
{
    private LogChannelRequest(ModeratorCall call, ChannelChoice choice, LogChannelKind log)
    {
        this.Call = call;
        this.Choice = choice;
        this.Log = log;
    }

    public ModeratorCall Call { get; }
    public ChannelChoice Choice { get; }
    public LogChannelKind Log { get; }

    /// <summary>Pure and applicative: the call, and the option read with its channel.</summary>
    [Pure]
    public static Validation<Error, LogChannelRequest> Validate(
        Invocation invocation,
        LogChannelInput input,
        LogChannelKind log
    ) =>
        (
            ModeratorCall.Of(invocation, input.Call),
            ChannelChoice.Of(input.Pick, input.Picked, invocation.Channel)
        )
            .Apply((call, choice) => new LogChannelRequest(call, choice, log))
            .As();
}

/// <summary>
///     Where a channel setting should point: off, a channel by id (the one the command ran in), a channel text named,
///     or the picked one.
/// </summary>
public closed record ChannelChoice
{
    /// <summary>The option read with the picked channel and the channel the command ran in. Pure.</summary>
    [Pure]
    public static Validation<Error, ChannelChoice> Of(
        ChannelOption option,
        Option<ChannelSnapshot> picked,
        ChannelId current
    ) => Of(new ChannelPick(option, None), picked, current);

    /// <summary>
    ///     The pick read with the picked channel and the channel the command ran in: a picked channel wins over one text
    ///     named. Pure.
    /// </summary>
    [Pure]
    public static Validation<Error, ChannelChoice> Of(
        ChannelPick pick,
        Option<ChannelSnapshot> picked,
        ChannelId current
    ) =>
        pick.Option switch
        {
            ChannelOption.Off => Success<Error, ChannelChoice>(new Off()),
            ChannelOption.CurrentChannel => Success<Error, ChannelChoice>(new ById(current)),
            ChannelOption.SelectChannel => picked.Match(
                channel => Success<Error, ChannelChoice>(new Picked(channel)),
                () =>
                    pick.Named.Match(
                        named => Success<Error, ChannelChoice>(new Named(named)),
                        () => Fail<Error, ChannelChoice>(new Invalid(NoChannel))
                    )
            ),
            _ => throw new InvariantViolationException($"Unknown channel option {pick.Option}."),
        };

    public const string NoChannel = "Select a channel when using the Select Channel option.";
    public const string NotFound = "I couldn't find that channel in this server.";

    /// <summary>The channel when it can hold messages; <c>Invalid</c> otherwise. Pure.</summary>
    [Pure]
    public static Validation<Error, ChannelSnapshot> HoldsMessages(ChannelSnapshot channel) =>
        LogChannelRules.HoldsMessages(channel.Type)
            ? Success<Error, ChannelSnapshot>(channel)
            : new Invalid(
                $"{MentionText.Of(channel.Id)} can't hold messages. Pick a text channel."
            );

    public sealed record Off : ChannelChoice;

    /// <summary>The channel the command ran in.</summary>
    public sealed record ById(ChannelId Channel) : ChannelChoice;

    /// <summary>A channel a text command named by mention, link or id: not looked up yet.</summary>
    public sealed record Named(ChannelId Channel) : ChannelChoice;

    public sealed record Picked(ChannelSnapshot Channel) : ChannelChoice;

    /// <summary>This case as a <see cref="ChannelChoice" />.</summary>
    public ChannelChoice As() => this;
}

/// <summary>
///     Which log a command sets: its type, its name in replies ("the level-up log"), what the bot needs in its channel
///     besides sending, and the colour of the reply and the mod log line.
/// </summary>
public sealed record LogChannelKind(
    GuildLogType Type,
    string Name,
    Seq<DiscordPermission> Needs,
    DiscordColor Color
)
{
    /// <summary>The log of <paramref name="type" />, needing Embed Links, and Attach Files when it sends files.</summary>
    [Pure]
    public static LogChannelKind For(GuildLogType type, string name, DiscordColor color) =>
        new(
            type,
            name,
            LogChannelRules.SendsFiles(type)
                ? EmbedNeeds.Add(DiscordPermission.AttachFiles)
                : EmbedNeeds,
            color
        );

    /// <summary>What every log needs besides sending: each one is an embed.</summary>
    public static Seq<DiscordPermission> EmbedNeeds => [DiscordPermission.EmbedLinks];
}

/// <summary>A channel setter's arguments, as the shell copied them. Unchecked.</summary>
public sealed record LogChannelInput(
    ModeratorCallInput Call,
    ChannelPick Pick,
    Option<ChannelSnapshot> Picked
);

/// <summary>Whether the bot can post a log in a channel. Pure.</summary>
public static class LogChannelCheck
{
    /// <summary>
    ///     The channel when it holds messages and the bot can send there, and has the log's other needs; otherwise
    ///     <c>Invalid</c> naming what's wrong. In a thread, sending is Send Messages in Threads.
    /// </summary>
    [Pure]
    public static Validation<Error, ChannelSnapshot> Of(
        ChannelSnapshot channel,
        DiscordPermissions bot,
        Seq<DiscordPermission> needs,
        UserId botId
    )
    {
        if (
            ChannelChoice.HoldsMessages(channel) is Validation<Error, ChannelSnapshot>.Fail(
                var error
            )
        )
            return error;

        var send = IsThread(channel.Type)
            ? DiscordPermission.SendThreadMessages
            : DiscordPermission.SendMessages;
        if (!bot.HasPermission(send))
            return new Invalid(
                $"{MentionText.Of(botId)} doesn't have permission to send messages in that channel."
            );

        var missing = needs.Filter(permission => !bot.HasPermission(permission));
        return missing.IsEmpty
            ? Success<Error, ChannelSnapshot>(channel)
            : new Invalid(
                $"{MentionText.Of(botId)} also needs {string.Join(" and ", missing.Map(NameOf))}"
                    + " in that channel to post these logs."
            );
    }

    [Pure]
    private static bool IsThread(DiscordChannelType type) =>
        type
            is DiscordChannelType.PublicThread
                or DiscordChannelType.PrivateThread
                or DiscordChannelType.NewsThread;

    [Pure]
    private static string NameOf(DiscordPermission permission) =>
        permission switch
        {
            DiscordPermission.EmbedLinks => "**Embed Links**",
            DiscordPermission.AttachFiles => "**Attach Files**",
            _ => $"**{permission}**",
        };
}
