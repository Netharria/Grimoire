// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using System.Text.RegularExpressions;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Features.Shared.Messages;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.CustomCommands.Use;

public static class RunTextCommand<RT>
    where RT : Has<Eff<RT>, ICommandCatalogIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, IGuildIssueIO>
{
    /// <summary>
    ///     Runs the custom command a member's message names: posts it in the channel and counts the use. A name that
    ///     isn't a command, or one the member may not use, gets the ❓ reaction, the same for both. A post Discord
    ///     refuses is a guild issue, not a failure.
    /// </summary>
    public static Eff<RT, Unit> Run(
        MessageContext message,
        MemberSnapshot member,
        Func<string, bool> isBuiltIn
    ) =>
        Effect.ForSome(TextTrigger.Parse(message.Copy.Content, isBuiltIn), use =>
            Named(message, member, use)
        );

    private static Eff<RT, Unit> Named(
        MessageContext message,
        MemberSnapshot member,
        TextUse use
    ) =>
        CommandCatalog<RT>
            .Find(message.Guild, use.Name)
            .Bind(found =>
                found.Match(
                    command =>
                        command.Access.Allows(member.Roles)
                            ? Allowed(message, member, command, use)
                            : Unanswered(message, CommandUse.NotAllowed),
                    () => Unanswered(message, CommandUse.Unknown)
                )
            );

    private static Eff<RT, Unit> Allowed(
        MessageContext message,
        MemberSnapshot member,
        LearnedCommand command,
        TextUse use
    ) =>
        CommandPing<RT>
            .Checked(
                message.Guild,
                message.Channel,
                member.User.Id,
                TextTrigger.Arguments(command, use.Rest, message.Copy.Mentions)
            )
            .Bind(args => Built(message, member, command, args));

    private static Eff<RT, Unit> Built(
        MessageContext message,
        MemberSnapshot member,
        LearnedCommand command,
        CommandArguments args
    ) =>
        CommandMessage.Build(command, args, message.Guild) switch
        {
            BuiltMessage.Empty => CustomCommandTelemetry<RT>.Used(
                CommandTrigger.Text,
                CommandUse.Empty
            ),
            (BuiltMessage.Text or BuiltMessage.Embed) and var built => Post(
                message,
                member,
                command,
                built
            ),
        };

    private static Eff<RT, Unit> Post(
        MessageContext message,
        MemberSnapshot member,
        LearnedCommand command,
        BuiltMessage built
    ) =>
        Boundary<RT>
            .Attempt(Discord<RT>.SendMessage(message.Channel, CommandMessage.ToMessage(built)))
            .Bind(sent =>
                sent.Match(
                    _ => Counted(message, member, command),
                    error => Refused(message, built, error)
                )
            );

    private static Eff<RT, Unit> Counted(
        MessageContext message,
        MemberSnapshot member,
        LearnedCommand command
    ) =>
        from _ in CustomCommandTelemetry<RT>.Used(CommandTrigger.Text, CommandUse.Ran)
        from __ in Db<RT>.Execute(
            CustomCommandSql.RecordUse(
                new UsageKey(message.Guild, command.Name, member.User.Id),
                message.Copy.CreatedAt
            )
        )
        select unit;

    /// <summary>
    ///     The bot can't post in the channel, or (for an embed, which Discord refuses as an empty message) can't embed
    ///     there: a guild issue, and the use isn't counted. Any other failure fails the step.
    /// </summary>
    private static Eff<RT, Unit> Refused(MessageContext message, BuiltMessage built, Error error) =>
        (error, built) switch
        {
            (Forbidden, _) => Issue(
                GuildIssueCatalog.CannotSendInChannel(message.Guild, message.Channel)
            ),
            (Invalid, BuiltMessage.Embed) => Issue(
                GuildIssueCatalog.CannotEmbedInChannel(message.Guild, message.Channel)
            ),
            _ => Eff<RT, Unit>.Fail(error),
        };

    private static Eff<RT, Unit> Issue(GuildIssue issue) =>
        from _ in CustomCommandTelemetry<RT>.Used(CommandTrigger.Text, CommandUse.Refused)
        from __ in GuildIssues<RT>.Report(issue)
        select unit;

    /// <summary>The ❓ reaction; a refused reaction is only a debug line.</summary>
    private static Eff<RT, Unit> Unanswered(MessageContext message, CommandUse use) =>
        from _ in CustomCommandTelemetry<RT>.Used(CommandTrigger.Text, use)
        from __ in Boundary<RT>
            .Attempt(
                Discord<RT>.AddReaction(
                    message.Guild,
                    message.Channel,
                    message.Message,
                    TextTrigger.UnknownEmoji
                )
            )
            .Bind(reacted =>
                reacted.Match(
                    _ => Effect.Done<RT>(),
                    error =>
                        Log<RT>.Debug(
                            Category,
                            "Could not react to an unknown custom command in guild {GuildId}: {Reason}",
                            message.Guild.Value,
                            error.Message
                        )
                )
            )
        select unit;

    private const string Category = "Grimoire.CustomCommands";
}

public static partial class TextTrigger
{
    /// <summary>The reaction for a name that isn't a command the member may use.</summary>
    public const string UnknownEmoji = "❓";

    /// <summary>
    ///     "!" and a valid command name with a letter or digit in it that isn't one of the bot's own commands,
    ///     then the rest of the text with the spaces after the name dropped. Pure.
    /// </summary>
    [Pure]
    public static Option<TextUse> Parse(string content, Func<string, bool> isBuiltIn)
    {
        if (content is not ['!', ..])
            return None;
        var afterPrefix = content.AsSpan(1);
        var end = afterPrefix.IndexOfAny(" \t\r\n");
        var word = (end < 0 ? afterPrefix : afterPrefix[..end]).ToString();
        if (word.Length == 0 || !word.Any(char.IsLetterOrDigit) || isBuiltIn(word))
            return None;
        var rest = end < 0 ? string.Empty : afterPrefix[end..].TrimStart().ToString();
        return CustomCommandName.Create(word).ToOption().Map(name => new TextUse(name, rest));
    }

    /// <summary>
    ///     What the use fills the command with. For a command with <c>%Mention</c>, a first word that is a user or
    ///     role mention the message resolved (<c>&lt;@id&gt;</c>, <c>&lt;@!id&gt;</c> or <c>&lt;@&amp;id&gt;</c>) is the
    ///     mention, and <c>%Message</c> is the text after it; otherwise <c>%Message</c> is the whole rest. Pure.
    /// </summary>
    [Pure]
    public static CommandArguments Arguments(
        LearnedCommand command,
        string rest,
        MessageMentions mentions
    )
    {
        if (!command.Content.Value.Contains("%Mention", StringComparison.OrdinalIgnoreCase))
            return new CommandArguments(None, rest);
        var span = rest.AsSpan();
        var end = span.IndexOfAny(" \t\r\n");
        var first = (end < 0 ? span : span[..end]).ToString();
        var after = end < 0 ? string.Empty : span[end..].TrimStart().ToString();
        return MentionOf(first, mentions)
            .Match(
                target => new CommandArguments(Some(target), after),
                () => new CommandArguments(None, rest)
            );
    }

    [GeneratedRegex(@"^<@(?<role>&)?!?(?<id>\d{1,20})>$", RegexOptions.None, 1000)]
    private static partial Regex Mention();

    private static Option<MentionTarget> MentionOf(string word, MessageMentions mentions)
    {
        var match = Mention().Match(word);
        if (
            !match.Success
            || !ulong.TryParse(
                match.Groups["id"].Value,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var id
            )
        )
            return None;
        return match.Groups["role"].Success
            ? mentions
                .Roles.Find(role => role.Value == id)
                .Map(role => new MentionTarget.Role(role).As())
            : mentions
                .Users.Find(user => user.Value == id)
                .Map(user => new MentionTarget.User(user).As());
    }
}

/// <summary>A message that names a custom command: the name, and the text after it as typed.</summary>
public sealed record TextUse(CustomCommandName Name, string Rest);
