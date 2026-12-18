// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Shared.Commands;

/// <summary>A log-channel command's arguments, as the shell copied them. Unchecked.</summary>
public sealed record LogChannelInput(ModeratorCallInput Call, ChannelOption Option, Option<ChannelSnapshot> Picked);

/// <summary>Where a log should go: off, a channel by id (the one the command ran in), or the picked one.</summary>
public abstract record LogChannelChoice
{
    public const string NoChannel = "Select a channel when using the Select Channel option.";

    private LogChannelChoice()
    {
    }

    /// <summary>The option read with the picked channel and the channel the command ran in. Pure.</summary>
    [Pure]
    public static Validation<Error, LogChannelChoice> Of(ChannelOption option, Option<ChannelSnapshot> picked,
        ChannelId current) =>
        option switch
        {
            ChannelOption.Off => Success<Error, LogChannelChoice>(new Off()),
            ChannelOption.CurrentChannel => Success<Error, LogChannelChoice>(new ById(current)),
            ChannelOption.SelectChannel => picked.Match(
                channel => Success<Error, LogChannelChoice>(new Picked(channel)),
                () => Fail<Error, LogChannelChoice>(new Invalid(NoChannel))),
            _ => throw new InvariantViolationException($"Unknown channel option {option}.")
        };

    public sealed record Off : LogChannelChoice;

    public sealed record ById(ChannelId Channel) : LogChannelChoice;

    public sealed record Picked(ChannelSnapshot Channel) : LogChannelChoice;
}

/// <summary>A log-channel change that may be made. Only <see cref="Validate" /> makes one.</summary>
public sealed record LogChannelRequest
{
    private LogChannelRequest(ModeratorCall call, LogChannelChoice choice, LogChannelKind log)
    {
        Call = call;
        Choice = choice;
        Log = log;
    }

    public ModeratorCall Call { get; }
    public LogChannelChoice Choice { get; }
    public LogChannelKind Log { get; }

    /// <summary>Pure and applicative: the call, and the option read with its channel.</summary>
    [Pure]
    public static Validation<Error, LogChannelRequest> Validate(Invocation invocation, LogChannelInput input,
        LogChannelKind log) =>
        (ModeratorCall.Of(invocation, input.Call),
            LogChannelChoice.Of(input.Option, input.Picked, invocation.Channel))
        .Apply((call, choice) => new LogChannelRequest(call, choice, log))
        .As();
}

/// <summary>
///     Which log a command sets: its type, its name in replies ("the level-up log"), what the bot needs in its channel
///     besides sending, and the colour of the reply and the mod log line.
/// </summary>
public sealed record LogChannelKind(GuildLogType Type, string Name, Seq<DiscordPermission> Needs, DiscordColor Color)
{
    /// <summary>What every log needs besides sending: each one is an embed.</summary>
    public static Seq<DiscordPermission> EmbedNeeds => [DiscordPermission.EmbedLinks];
}

/// <summary>Whether the bot can post a log in a channel. Pure.</summary>
public static class LogChannelCheck
{
    /// <summary>
    ///     The channel when it holds messages and the bot can send there, and has the log's other needs; otherwise
    ///     <c>Invalid</c> naming what's wrong. In a thread, sending is Send Messages in Threads.
    /// </summary>
    [Pure]
    public static Validation<Error, ChannelSnapshot> Of(ChannelSnapshot channel, DiscordPermissions bot,
        Seq<DiscordPermission> needs, UserId botId)
    {
        if (channel.Type is DiscordChannelType.Category or DiscordChannelType.GuildForum
            or DiscordChannelType.GuildMedia)
            return new Invalid($"{MentionText.Of(channel.Id)} can't hold messages. Pick a text channel.");

        var send = IsThread(channel.Type) ? DiscordPermission.SendThreadMessages : DiscordPermission.SendMessages;
        if (!bot.HasPermission(send))
            return new Invalid($"{MentionText.Of(botId)} doesn't have permission to send messages in that channel.");

        var missing = needs.Filter(permission => !bot.HasPermission(permission));
        return missing.IsEmpty
            ? Success<Error, ChannelSnapshot>(channel)
            : new Invalid($"{MentionText.Of(botId)} also needs {string.Join(" and ", missing.Map(NameOf))}"
                          + " in that channel to post these logs.");
    }

    [Pure]
    private static bool IsThread(DiscordChannelType type) =>
        type is DiscordChannelType.PublicThread or DiscordChannelType.PrivateThread
            or DiscordChannelType.NewsThread;

    [Pure]
    private static string NameOf(DiscordPermission permission) => permission switch
    {
        DiscordPermission.EmbedLinks => "**Embed Links**",
        DiscordPermission.AttachFiles => "**Attach Files**",
        _ => $"**{permission}**"
    };
}

/// <summary>
///     Points a log at a channel, or turns it off: the channel is checked before anything is written; a change is
///     posted to the mod log, an unchanged setting isn't.
/// </summary>
public static class LogChannelSetting<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Set<T>(LogChannelRequest request) where T : class, ILogChannelDocument<T> =>
        from target in Target(request)
        from write in Settings<RT>.Update<T>(request.Call,
            document => Fin.Succ(document.WithLogChannel(request.Log.Type, target.Map(channel => channel.Id)
                .ToNullable())))
        select LogChannelSetting.Render(request, target, write.Match(_ => true, () => false));

    /// <summary>The checked channel; None for off, without a lookup.</summary>
    private static Eff<RT, Option<ChannelSnapshot>> Target(LogChannelRequest request) =>
        request.Choice switch
        {
            LogChannelChoice.ById byId => Discord<RT>.GetChannel(byId.Channel)
                .Bind(channel => Checked(request, channel)),
            LogChannelChoice.Picked picked => Checked(request, picked.Channel),
            _ => Eff<RT, Option<ChannelSnapshot>>.Pure(None)
        };

    private static Eff<RT, Option<ChannelSnapshot>> Checked(LogChannelRequest request, ChannelSnapshot channel) =>
        from permissions in Discord<RT>.PermissionsIn(request.Call.Guild, channel.Id, request.Call.Acting.Bot.User.Id)
        from checkedChannel in Effect.Validated<RT, ChannelSnapshot>(LogChannelCheck.Of(channel, permissions,
            request.Log.Needs, request.Call.Acting.Bot.User.Id))
        select Some(checkedChannel);
}

/// <summary>The setter's wording. Pure.</summary>
public static class LogChannelSetting
{
    /// <summary>
    ///     Green and logged when the setting changed; yellow, saying it's already so, when it didn't.
    /// </summary>
    [Pure]
    public static Reply Render(LogChannelRequest request, Option<ChannelSnapshot> target, bool changed)
    {
        var name = request.Log.Name;
        var moderator = MentionText.Of(request.Call.Acting.Moderator);
        return target.Match(
            channel => changed
                ? Logged(request, $"Updated {name} to {MentionText.Of(channel.Id)}",
                    $"{moderator} updated {name} to {MentionText.Of(channel.Id)}.")
                : Reply.Of(GrimoireColor.Yellow, $"{Capitalized(name)} is already {MentionText.Of(channel.Id)}."),
            () => changed
                ? Logged(request, $"Disabled {name}.", $"{moderator} disabled {name}.")
                : Reply.Of(GrimoireColor.Yellow, $"{Capitalized(name)} is already off."));
    }

    private static Reply Logged(LogChannelRequest request, string reply, string log) =>
        Reply.Of(request.Log.Color, reply).Logged(GuildLogMessage.Text(request.Call.Guild, GuildLogType.Moderation,
            request.Call.At, log, request.Log.Color));

    private static string Capitalized(string name) =>
        name.Length == 0 ? name : char.ToUpperInvariant(name[0]) + name[1..];
}
