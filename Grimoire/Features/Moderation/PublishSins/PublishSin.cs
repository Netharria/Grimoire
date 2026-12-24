// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ArgumentModifiers;
using DSharpPlus.Commands.ContextChecks;
using Grimoire.Features.Shared;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Moderation.PublishSins;

[RequireGuild]
[ModuleGate(Module.Moderation)]
[RequireUserGuildPermissions(DiscordPermission.ManageMessages)]
[Command("Publish")]
[Description("Publishes a ban or unban to the public ban log channel.")]
public sealed class PublishCommands(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("Ban")]
    [Description("Publish a ban reason to the public ban log.")]
    public Task PublishBanAsync(
        CommandContext ctx,
        [MinMaxValue(1)]
        [Parameter("sin_id")]
        [Description("The id of the sin to be published.")]
            SinId sinId
    ) => this.Publish(ctx, sinId, PublishType.Ban);

    private Task Publish(CommandContext ctx, SinId sinId, PublishType what) =>
        runner.Run(
            ctx,
            (invocation, call) =>
                PublishRequest.Validate(invocation, new PublishInput(call, sinId, what)),
            PublishSin<CommandRuntime>.Run
        );

    [UsedImplicitly]
    [Command("Kick")]
    [Description("Publish a kick reason to the public ban log.")]
    public Task PublishKickAsync(
        CommandContext ctx,
        [MinMaxValue(1)]
        [Parameter("sin_id")]
        [Description("The id of the sin to be published.")]
            SinId sinId
    ) => this.Publish(ctx, sinId, PublishType.Kick);

    [UsedImplicitly]
    [Command("Unban")]
    [Description("Publish an unban reason to the public ban log.")]
    public Task PublishUnbanAsync(
        CommandContext ctx,
        [MinMaxValue(1)]
        [Parameter("sin_id")]
        [Description("The id of the sin to be published.")]
            SinId sinId
    ) => this.Publish(ctx, sinId, PublishType.Unban);
}

public sealed record PublishInput(ModeratorCallInput Call, SinId Sin, PublishType What);

public sealed record PublishRequest
{
    private PublishRequest(ModeratorCall call, SinId sin, PublishType what)
    {
        this.Call = call;
        this.Sin = sin;
        this.What = what;
    }

    public ModeratorCall Call { get; }
    public SinId Sin { get; }
    public PublishType What { get; }

    /// <summary>The sin type, from what is published: Kick for a kick, Ban for a ban or an unban.</summary>
    public SinType SinType => this.What is PublishType.Kick ? SinType.Kick : SinType.Ban;

    /// <summary>"ban", "kick" or "unban", as the replies name it.</summary>
    public string Noun => this.What.ToString().ToLowerInvariant();

    [Pure]
    public static Validation<Error, PublishRequest> Validate(
        Invocation invocation,
        PublishInput input
    ) =>
        ModeratorCall
            .Of(invocation, input.Call)
            .Map(call => new PublishRequest(call, input.Sin, input.What));
}

public static class PublishSin<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ILogIO>
{
    /// <summary>
    ///     Posts the public entry, or edits the one posted before; remembers a new post so the next publish edits it.
    ///     The post comes before the remember: a remember that fails leaves the post, and the next publish posts again.
    /// </summary>
    public static Eff<RT, Reply> Run(PublishRequest request) =>
        from config in Settings<RT>.Read<ModerationConfig>(request.Call.Guild)
        from channel in Effect.Require<RT, ChannelId>(
            Optional(config.PublicModerationLogChannel),
            new NotFound(NoBanLogMessage)
        )
        from found in Target(request)
        from _ in Effect.When(
            request.What is PublishType.Unban && found.Sin.Pardon.IsNone,
            Eff<RT, Unit>.Fail(new Invalid(NotPardonedMessage))
        )
        from __ in ChannelExists(channel)
        from stored in Db<RT>.QueryOptional<MessageId>(PublishSql.Stored(request.Sin, request.What))
        from post in Post(channel, stored, PublishSin.Public(found, request.What))
        from ___ in Remember(request, post)
        from ____ in ModerationTelemetry<RT>.Acted($"publish_{request.Noun}")
        from _____ in Telemetry<RT>.Tag(Tags.Of((ModerationTelemetry.PublishPostTag, post.Tag)))
        select Reply
            .Of(GrimoireColor.Green, $"Successfully published {request.Noun} : {request.Sin}")
            .Logged(
                GuildLogMessage.Text(
                    request.Call.Guild,
                    GuildLogType.Moderation,
                    request.Call.At,
                    $"{MentionText.Of(request.Call.Acting.Moderator)} published {request.Noun} reason of sin "
                        + request.Sin,
                    GrimoireColor.Purple
                )
            );

    /// <summary>What /Publish says when the guild has no public ban log.</summary>
    public const string NoBanLogMessage =
        "No public ban log is set. Use `/ModSettings PublicBanLog` to set one.";

    /// <summary>The sin, if it's in this guild and of the type published; otherwise <c>NotFound</c>.</summary>
    private static Eff<RT, FoundSin> Target(PublishRequest request) =>
        Db<RT>
            .QueryOptional<SinSql.FoundRow>(SinSql.Find(request.Call.Guild, request.Sin))
            .Bind(row =>
                Effect.Require<RT, FoundSin>(
                    row.Map(found => found.ToFound())
                        .Filter(found => found.Sin.Type == request.SinType),
                    new NotFound(
                        request.What is PublishType.Unban
                            ? $"Could not find a ban with Sin Id: {request.Sin}"
                            : $"Could not find a {request.Noun} with that Sin Id."
                    )
                )
            );

    public const string NotPardonedMessage =
        "The ban must be pardoned first before the unban can be published.";

    /// <summary>
    ///     Fails with <see cref="ChannelGoneMessage" /> when the channel was deleted; any other lookup failure fails as
    ///     it is.
    /// </summary>
    private static Eff<RT, Unit> ChannelExists(ChannelId channel) =>
        Effect
            .OrNone(Discord<RT>.GetChannel(channel))
            .Bind(found =>
                Effect.Unless(found.IsSome, Eff<RT, Unit>.Fail(new Invalid(ChannelGoneMessage)))
            );

    public const string ChannelGoneMessage =
        "The public ban log channel no longer exists. Use `/ModSettings PublicBanLog` to set another.";

    private static Eff<RT, PublishPost> Post(
        ChannelId channel,
        Option<MessageId> stored,
        DiscordEmbed embed
    ) =>
        stored.Match(
            message => Edit(channel, message, embed),
            () => Send(channel, embed).Map(id => new PublishPost.Posted(id).As())
        );

    /// <summary>An edit; when the old post was deleted, a new one.</summary>
    private static Eff<RT, PublishPost> Edit(
        ChannelId channel,
        MessageId message,
        DiscordEmbed embed
    ) =>
        Effect
            .OrNone(
                Discord<RT>.EditMessage(
                    channel,
                    message,
                    new DiscordMessageBuilder().AddEmbed(embed)
                )
            )
            .Bind(edited =>
                edited.Match(
                    _ => Eff<RT, PublishPost>.Pure(new PublishPost.Edited(message)),
                    () => Send(channel, embed).Map(id => new PublishPost.Reposted(id).As())
                )
            );

    /// <summary>Posts the embed. Never retried.</summary>
    private static Eff<RT, MessageId> Send(ChannelId channel, DiscordEmbed embed) =>
        Discord<RT>.SendMessage(channel, new DiscordMessageBuilder().AddEmbed(embed));

    /// <summary>
    ///     Only a new post is remembered. A sin forgotten since the lookup can't be remembered; the post went out, so
    ///     the reply still says published.
    /// </summary>
    private static Eff<RT, Unit> Remember(PublishRequest request, PublishPost post) =>
        post is PublishPost.Edited
            ? Effect.Done<RT>()
            : Db<RT>
                .WriteReturning<bool>(PublishSql.Remember(request.Sin, request.What, post.Message))
                .Bind(found =>
                    Effect.Unless(
                        found,
                        Log<RT>.Debug(
                            Category,
                            "Published sin {SinId} was forgotten before its post could be remembered",
                            request.Sin.Value
                        )
                    )
                );

    private const string Category = "Grimoire.Moderation";
}

public static class PublishSin
{
    /// <summary>
    ///     The public entry. A ban or kick shows the sin's date and newest reason; an unban the pardon's date and
    ///     newest reason. The user is shown by name and id, never as a mention.
    /// </summary>
    [Pure]
    public static DiscordEmbed Public(FoundSin found, PublishType what)
    {
        var (at, reason) =
            what is PublishType.Unban
                ? found.Sin.Pardon.Match(
                    pardon => (pardon.At, pardon.Reason),
                    () => (found.Sin.At, found.Sin.Reason)
                )
                : (found.Sin.At, found.Sin.Reason);
        return new DiscordEmbedBuilder()
            .WithTitle(what.ToString())
            .WithDescription(
                $"**Date:** {Formatter.Timestamp(at, TimestampFormat.ShortDateTime)}\n"
                    + $"**User:** {found.ShownName} ({found.Sin.User})\n"
                    + $"**Reason:** {ModerationEmbeds.ReasonText(reason)}"
            )
            .WithColor(GrimoireColor.Purple)
            .Build();
    }
}

/// <summary>What happened to the public post. Only Posted and Reposted are remembered; an edit keeps its id.</summary>
public closed record PublishPost
{
    private PublishPost(MessageId message)
    {
        this.Message = message;
    }

    public MessageId Message { get; }

    /// <summary>The <c>grimoire.publish.post</c> tag.</summary>
    public abstract string Tag { get; }

    public sealed record Posted(MessageId Id) : PublishPost(Id)
    {
        public override string Tag => "posted";
    }

    public sealed record Edited(MessageId Id) : PublishPost(Id)
    {
        public override string Tag => "edited";
    }

    /// <summary>The stored post was deleted, so a new one was posted.</summary>
    public sealed record Reposted(MessageId Id) : PublishPost(Id)
    {
        public override string Tag => "reposted";
    }

    /// <summary>This case as a <see cref="PublishPost" />.</summary>
    public PublishPost As() => this;
}
