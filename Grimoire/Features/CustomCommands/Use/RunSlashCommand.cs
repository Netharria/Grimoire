// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ContextChecks;
using DSharpPlus.Commands.Processors.SlashCommands.ArgumentModifiers;
using Grimoire.Features.Moderation.Lock;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.CustomCommands.Use;

/// <summary><c>/Command</c>: posts a custom command as the reply, private where a lock stops the invoker posting.</summary>
[RequireGuild]
[ModuleGate(Module.Commands)]
internal sealed class CommandCommand(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("Command")]
    [Description("Call a custom command.")]
    public Task CallCommand(
        SlashCommandContext ctx,
        [SlashAutoCompleteProvider<CommandNameChoices>]
        [Parameter("command_name")]
        [Description("The name of the command to call.")]
            CustomCommandName name,
        [Parameter("mention")]
        [Description("The person to mention if the command has one.")]
            SnowflakeObject? mention = null,
        [Parameter("message")]
        [Description("The custom message to add if the command has one.")]
            string message = ""
    ) =>
        runner.Run(
            ctx,
            CustomCommandPrivacy<CommandRuntime>.Of,
            invocation =>
                SlashUse.Validate(
                    invocation,
                    Optional(ctx.Member).Map(MemberSnapshot.From),
                    name,
                    new CommandArguments(MentionOf(mention), message)
                ),
            RunSlashCommand<CommandRuntime>.Run
        );

    private static Option<MentionTarget> MentionOf(SnowflakeObject? mention) =>
        mention switch
        {
            DiscordUser user => new MentionTarget.User(user.GetUserId()),
            DiscordRole role => new MentionTarget.Role(role.GetRoleId()),
            _ => None,
        };
}

/// <summary>
///     Who sees <c>/Command</c>'s reply: only the invoker in a channel or thread whose lock is in force against them,
///     everyone otherwise.
/// </summary>
public static class CustomCommandPrivacy<RT>
    where RT : Has<Eff<RT>, IThreadLockIO>,
        Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, ILogIO>
{
    public static Eff<RT, Privacy> Of(Invocation invocation) =>
        invocation.Guild.Match(
            guild => In(guild, invocation),
            () => Eff<RT, Privacy>.Pure(Privacy.Public)
        );

    private static Eff<RT, Privacy> In(GuildId guild, Invocation invocation) =>
        from lockOn in LocksInForce<RT>.At(guild, invocation.Channel, invocation.CreatedAt)
        from privacy in Decided(guild, invocation, lockOn)
        select privacy;

    private static Eff<RT, Privacy> Decided(
        GuildId guild,
        Invocation invocation,
        ChannelLockKind lockOn
    ) =>
        lockOn is ChannelLockKind.None
            ? Eff<RT, Privacy>.Pure(Privacy.Public)
            : Discord<RT>
                .PermissionsIn(guild, invocation.Channel, invocation.User)
                .Map(permissions => CustomCommandPrivacy.Decide(lockOn, permissions));
}

/// <summary>The rule itself. Pure.</summary>
public static class CustomCommandPrivacy
{
    /// <summary>Private where the lock in force doesn't spare the invoker; public otherwise.</summary>
    [Pure]
    public static Privacy Decide(ChannelLockKind lockOn, DiscordPermissions inChannel) =>
        LocksInForce.Spares(lockOn, inChannel) ? Privacy.Public : Privacy.Private;
}

/// <summary>A member's <c>/Command</c>: the command's name and what fills it.</summary>
public sealed record SlashUse
{
    private SlashUse(
        GuildId guild,
        ChannelId channel,
        MemberSnapshot member,
        CustomCommandName name,
        CommandArguments arguments,
        DateTimeOffset at
    )
    {
        this.Guild = guild;
        this.Channel = channel;
        this.Member = member;
        this.Name = name;
        this.Arguments = arguments;
        this.At = at;
    }

    public GuildId Guild { get; }
    public ChannelId Channel { get; }
    public MemberSnapshot Member { get; }
    public CustomCommandName Name { get; }
    public CommandArguments Arguments { get; }
    public DateTimeOffset At { get; }

    [Pure]
    public static Validation<Error, SlashUse> Validate(
        Invocation invocation,
        Option<MemberSnapshot> member,
        CustomCommandName name,
        CommandArguments arguments
    ) =>
        (
            from guild in invocation.Guild
            from invoker in member
            select new SlashUse(
                guild,
                invocation.Channel,
                invoker,
                name,
                arguments,
                invocation.CreatedAt
            )
        ).ToValidation<Error>(new Invalid("This command only works in a server."));
}

/// <summary><c>/Command</c>: the command the member may use, built, as the reply; then the use is counted.</summary>
public static class RunSlashCommand<RT>
    where RT : Has<Eff<RT>, ICommandCatalogIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ILogIO>
{
    public static Eff<RT, Reply> Run(SlashUse use) =>
        from found in CommandCatalog<RT>.Find(use.Guild, use.Name)
        from command in Usable(found, use)
        from args in CommandPing<RT>.Checked(
            use.Guild,
            use.Channel,
            use.Member.User.Id,
            use.Arguments
        )
        from built in Built(command, args, use.Guild)
        from _ in CustomCommandTelemetry<RT>.Used(CommandTrigger.Slash, CommandUse.Ran)
        from __ in Boundary<RT>.Quietly(
            Db<RT>
                .Execute(
                    CustomCommandSql.RecordUse(
                        new UsageKey(use.Guild, use.Name, use.Member.User.Id),
                        use.At
                    )
                )
                .Map(_ => unit),
            Category,
            "Could not count a use of a custom command in guild {GuildId}",
            use.Guild.Value
        )
        select Reply.Message(CommandMessage.ToReply(built));

    private static Eff<RT, LearnedCommand> Usable(Option<LearnedCommand> found, SlashUse use) =>
        found
            .Filter(command => command.Access.Allows(use.Member.Roles))
            .Match(Eff<RT, LearnedCommand>.Pure, () =>
                CustomCommandTelemetry<RT>
                    .Used(
                        CommandTrigger.Slash,
                        found.IsSome ? CommandUse.NotAllowed : CommandUse.Unknown
                    )
                    .Bind(_ =>
                        Eff<RT, LearnedCommand>.Fail(
                            new NotFound($"No command named `{use.Name}` that you can use.")
                        )
                    )
            );

    private static Eff<RT, BuiltMessage> Built(
        LearnedCommand command,
        CommandArguments args,
        GuildId guild
    ) =>
        CommandMessage.Build(command, args, guild) switch
        {
            BuiltMessage.Empty => CustomCommandTelemetry<RT>
                .Used(CommandTrigger.Slash, CommandUse.Empty)
                .Bind(_ =>
                    Eff<RT, BuiltMessage>.Fail(
                        new Invalid("This command needs a mention or a message.")
                    )
                ),
            (BuiltMessage.Text or BuiltMessage.Embed) and var built => Eff<RT, BuiltMessage>.Pure(
                built
            ),
        };

    private const string Category = "Grimoire.CustomCommands";
}
