// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.CustomCommands.Use;
using Grimoire.Features.Moderation.SpamFilter;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Features.Shared.Messages;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Features.Moderation.Lock.LockFixture;
using static Grimoire.UnitTests.Features.Moderation.ModerationFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.CustomCommands;

/// <summary>The text trigger against the fake runtime.</summary>
public sealed class RunTextCommandTests
{
    private const string Use = "db " + CustomCommandSql.RecordUseName;
    private static readonly MessageId _message = new(900);
    private static readonly RoleId _blocked = new(77);

    private readonly TestEnv _env = Env();

    public RunTextCommandTests()
    {
        this._env.Database.Affects(CustomCommandSql.RecordUseName, 1);
    }

    private Seq<string> Outcomes =>
        this
            ._env.Telemetry.Counts.Filter(count => count.Counter == Counter.CustomCommandUses)
            .Choose(count =>
                count
                    .Tags.Find(CustomCommandTelemetry.CustomCommandOutcome)
                    .Map(value => (string)value!)
            );

    private static MemberSnapshot Poster(params RoleId[] roles) =>
        Member(Target, 5, false, [.. roles.Select(role => (role, 1))]);

    private static MessageContext Message(string content, MemberSnapshot member) =>
        new(
            Guild,
            GuildName,
            TextId,
            false,
            new Dictionary<ChannelId, ChannelId?> { [TextId] = CategoryId, [CategoryId] = null },
            _message,
            MessageKind.Regular,
            new Poster.Member(member, false),
            new MessageFacts(_message, At, 4, 0, 0, false, 0, 0),
            new MessageCopy(Target, At, content, None, [])
        );

    private static LearnedCommand Command(
        string name,
        string content,
        CommandAccess? access = null
    ) => CustomCommandFixture.Plain(name, content, access);

    private async Task Run(string content, MemberSnapshot? member = null)
    {
        var poster = member ?? Poster();
        (
            await this._env.Run(
                RunTextCommand<GrimoireRuntime>.Run(Message(content, poster), poster, _ => false)
            )
        ).ShouldSucceed();
    }

    [Fact]
    public async Task AKnownCommand_IsPosted_ThenCounted()
    {
        this._env.CommandCatalog.Has(Guild, Command("hello", "Hello!"));

        await this.Run("!Hello");

        this._env.Discord.Sent.ShouldHaveSingleItem().Message.Content.ShouldBe("Hello!");
        this._env.Journal.Entries.ShouldContain(Use);
        this.Outcomes.ShouldBe(["ran"]);
    }

    [Fact]
    public async Task AnUnknownName_GetsTheReaction_AndNothingElse()
    {
        await this.Run("!nothing here");

        this._env.Discord.Reactions.ShouldBe([(TextId, _message, TextTrigger.UnknownEmoji)]);
        this._env.Discord.Sent.ShouldBeEmpty();
        this._env.Journal.Entries.ShouldNotContain(Use);
        this.Outcomes.ShouldBe(["unknown"]);
    }

    [Fact]
    public async Task ACommandTheMemberMayNotUse_LooksTheSameAsUnknown()
    {
        this._env.CommandCatalog.Has(
            Guild,
            Command("secret", "shh", new CommandAccess([], [_blocked]))
        );

        await this.Run("!secret", Poster(_blocked));

        this._env.Discord.Reactions.ShouldBe([(TextId, _message, TextTrigger.UnknownEmoji)]);
        this._env.Discord.Sent.ShouldBeEmpty();
        this.Outcomes.ShouldBe(["not_allowed"]);
    }

    [Fact]
    public async Task ARefusedReaction_IsNotAFailure()
    {
        this._env.Discord.Fails("Discord.AddReaction", new Forbidden("no"));

        await this.Run("!nothing");

        this._env.Discord.Reactions.ShouldBeEmpty();
    }

    [Fact]
    public async Task NotACommand_DoesNothing()
    {
        await this.Run("hello there");

        this._env.Journal.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task AnEmptyCommand_PostsNothing_AndIsNotCounted()
    {
        this._env.CommandCatalog.Has(Guild, Command("x", "%Mention %Message"));

        await this.Run("!x");

        this._env.Discord.Sent.ShouldBeEmpty();
        this._env.Journal.Entries.ShouldNotContain(Use);
        this.Outcomes.ShouldBe(["empty"]);
    }

    [Fact]
    public async Task ASendTheBotCannotMake_IsAGuildIssue_AndNotCounted()
    {
        this._env.CommandCatalog.Has(Guild, Command("hello", "Hello!"));
        this._env.Discord.Fails("Discord.SendMessage", new Forbidden("Missing access"));

        await this.Run("!hello");

        this._env.GuildIssues.Reported.ShouldHaveSingleItem()
            .ShouldBe(GuildIssueCatalog.CannotSendInChannel(Guild, TextId));
        this._env.Journal.Entries.ShouldNotContain(Use);
        this.Outcomes.ShouldBe(["refused"]);
    }

    [Fact]
    public async Task AnEmbedDiscordRefuses_IsTheEmbedIssue()
    {
        this._env.CommandCatalog.Has(Guild, CustomCommandFixture.Embedded("hello", "Hello!"));
        this._env.Discord.Fails("Discord.SendMessage", new Invalid("Cannot send an empty message"));

        await this.Run("!hello");

        this._env.GuildIssues.Reported.ShouldHaveSingleItem()
            .ShouldBe(GuildIssueCatalog.CannotEmbedInChannel(Guild, TextId));
    }

    [Fact]
    public async Task AFailedCount_AfterThePost_FailsTheStep()
    {
        this._env.CommandCatalog.Has(Guild, Command("hello", "Hello!"));
        this._env.Database.Fails(CustomCommandSql.RecordUseName, new Unavailable("down"));
        var poster = Poster();

        var result = await this._env.Run(
            RunTextCommand<GrimoireRuntime>.Run(Message("!hello", poster), poster, _ => false)
        );

        result.ShouldFail().ShouldBeOfType<Unavailable>();
        this._env.Discord.Sent.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task ABuiltInName_IsLeftToItsCommand()
    {
        var poster = Poster();

        (
            await this._env.Run(
                RunTextCommand<GrimoireRuntime>.Run(Message("!leaderboard", poster), poster, name =>
                    name == "leaderboard"
                )
            )
        ).ShouldSucceed();

        this._env.Journal.Entries.ShouldBeEmpty();
    }
}
