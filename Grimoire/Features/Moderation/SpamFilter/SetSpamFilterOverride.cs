// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ContextChecks;
using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Moderation.SpamFilter;

/// <summary>
///     <c>/SpamFilter</c>: the shell (spec 3.7, section 2.4, OQ-4). Both subcommands need Manage Channels and the
///     AntiSpam module (KI-60).
/// </summary>
[Command("SpamFilter")]
[RequireGuild]
[ModuleGate(Module.AntiSpam)]
internal sealed class SpamFilterCommands(CommandRunner runner)
{
    [JetBrains.Annotations.UsedImplicitly]
    [Command("Override")]
    [Description("Overrides the default spam filter settings. Use this to control which channels are filtered.")]
    [RequireUserGuildPermissions(DiscordPermission.ManageChannels)]
    public Task OverrideAsync(CommandContext ctx,
        [Parameter("option")] [Description("Override option to set the channel to")]
        SpamFilterOverrideSetting option,
        [Parameter("channel")]
        [Description("The channel to override the spam filter settings of. Leave empty for current channel.")]
        DiscordChannel? channel = null)
        => runner.Run(ctx,
            invocation => SpamFilterOverrideRequest.Validate(invocation,
                new SpamFilterOverrideInput(ModeratorCallInput.From(ctx), ChannelSnapshot.From(channel ?? ctx.Channel),
                    option)),
            SetSpamFilterOverride<CommandRuntime>.Run);

    [JetBrains.Annotations.UsedImplicitly]
    [Command("View")]
    [Description("Views spam filter settings.")]
    [RequireUserGuildPermissions(DiscordPermission.ManageChannels)]
    public Task ViewAsync(CommandContext ctx)
        => runner.Run(ctx,
            invocation => ModeratorCall.Of(invocation, ModeratorCallInput.From(ctx)),
            ViewSpamFilterOverrides<CommandRuntime>.Run);
}

/// <summary>The slash option. <c>Inherit</c> clears the override, so the channel follows its parent (spec 2.5).</summary>
public enum SpamFilterOverrideSetting
{
    Always,
    Inherit,
    Never
}

/// <summary>The command's arguments, as the shell copied them. Unchecked.</summary>
public sealed record SpamFilterOverrideInput(
    ModeratorCallInput Call,
    ChannelSnapshot Channel,
    SpamFilterOverrideSetting Setting);

/// <summary>An override that may be set. Only <see cref="Validate" /> makes one.</summary>
public sealed record SpamFilterOverrideRequest
{
    public const string NotInThisServer = "That channel does not exist in this server.";

    private SpamFilterOverrideRequest(ModeratorCall call, ChannelSnapshot channel, SpamFilterOverrideSetting setting)
    {
        this.Call = call;
        this.Channel = channel;
        this.Setting = setting;
    }

    public ModeratorCall Call { get; }
    public ChannelSnapshot Channel { get; }
    public SpamFilterOverrideSetting Setting { get; }

    /// <summary>What the document stores for the setting: <c>Inherit</c> is no entry (spec 2.5).</summary>
    public Option<SpamFilterOverrideOption> Option => this.Setting switch
    {
        SpamFilterOverrideSetting.Always => SpamFilterOverrideOption.AlwaysFilter,
        SpamFilterOverrideSetting.Never => SpamFilterOverrideOption.NeverFilter,
        _ => None
    };

    /// <summary>
    ///     Pure and applicative (Q2a): the call, a channel of this server (a text command can name another guild's,
    ///     SPAM-52; <c>guild.Channels</c> holds no threads, so the channel's own guild is what's checked), and a listed
    ///     setting.
    /// </summary>
    public static Validation<Error, SpamFilterOverrideRequest> Validate(Invocation invocation,
        SpamFilterOverrideInput input) =>
        (ModeratorCall.Of(invocation, input.Call),
            invocation.Guild.Exists(guild => input.Channel.Guild == Some(guild))
                ? Success<Error, ChannelSnapshot>(input.Channel)
                : Fail<Error, ChannelSnapshot>(new Invalid(NotInThisServer)),
            Enum.IsDefined(input.Setting)
                ? Success<Error, SpamFilterOverrideSetting>(input.Setting)
                : Fail<Error, SpamFilterOverrideSetting>(new Invalid("Choose Always, Inherit or Never.")))
        .Apply((call, channel, setting) => new SpamFilterOverrideRequest(call, channel, setting))
        .As();
}

/// <summary>
///     <c>/SpamFilter Override</c>: one write, then the reply. <c>Saved</c> and <c>Unchanged</c> reply the same
///     (SPAM-46); the command words both (DD-10), and only a saved change is posted to the mod log (KI-60).
/// </summary>
public static class SetSpamFilterOverride<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(SpamFilterOverrideRequest request) =>
        Settings<RT>.Update<SpamFilterOverrides>(request.Call,
                overrides => Fin.Succ(overrides.With(request.Channel.Id, request.Option)))
            .Map(write => write.Match(
                saved: _ => Reply.Of(GrimoireColor.Purple, Wording(request))
                    .Logged(GuildLogMessage.Text(request.Call.Guild, GuildLogType.Moderation, request.Call.At,
                        Logged(request), GrimoireColor.Purple)),
                unchanged: () => Reply.Of(GrimoireColor.Purple, Wording(request))));

    /// <summary>Today's replies (SPAM-40 to 44, KI-37).</summary>
    [Pure]
    public static string Wording(SpamFilterOverrideRequest request) => request.Setting switch
    {
        SpamFilterOverrideSetting.Always =>
            $"Will now always filter spam messages from {Mention(request)} and its sub channels/threads.",
        SpamFilterOverrideSetting.Never =>
            $"Will now never filter spam messages from {Mention(request)} and its sub channels/threads.",
        _ => $"{Mention(request)} and its sub channels/threads will now follow the parent channel's spam filter setting."
    };

    /// <summary>The mod log line (KI-60).</summary>
    [Pure]
    public static string Logged(SpamFilterOverrideRequest request) =>
        $"{ModerationEmbeds.Mention(request.Call.Acting.Moderator)} set the spam filter override of "
        + $"{Mention(request)} to {request.Setting}.";

    [Pure]
    private static string Mention(SpamFilterOverrideRequest request) =>
        ChannelExtensions.Mention(request.Channel.Id);
}
