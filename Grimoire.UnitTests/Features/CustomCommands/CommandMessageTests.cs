// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using LanguageExt;
using static Grimoire.UnitTests.Features.CustomCommands.CustomCommandFixture;

namespace Grimoire.UnitTests.Features.CustomCommands;

public sealed class CommandMessageTests
{
    private static readonly UserId _user = new(40UL);
    private static readonly RoleId _role = new(50UL);

    private static BuiltMessage Build(
        LearnedCommand command,
        Option<MentionTarget> mention = default,
        string message = ""
    ) => CommandMessage.Build(command, new CommandArguments(mention, message), Guild);

    [Fact]
    public void PlainText_IsSentAsText_WithNoPing() =>
        Build(Plain("hi", "hello world")).ShouldBe(new BuiltMessage.Text("hello world", None));

    [Fact]
    public void Placeholders_IgnoreCase_AndAreFilled() =>
        Build(
                Plain("hug", "%mention gets a hug: %MESSAGE"),
                Some<MentionTarget>(new MentionTarget.User(_user)),
                "there"
            )
            .ShouldBe(
                new BuiltMessage.Text(
                    "<@40> gets a hug: there",
                    Some<MentionTarget>(new MentionTarget.User(_user))
                )
            );

    [Fact]
    public void NoMentionGiven_FillsNothing() =>
        Build(Plain("hug", "ping %Mention please"))
            .ShouldBe(new BuiltMessage.Text("ping  please", None));

    [Fact]
    public void AMentionWithoutThePlaceholder_NeverPings() =>
        Build(Plain("hi", "hello"), Some<MentionTarget>(new MentionTarget.User(_user)))
            .ShouldBe(new BuiltMessage.Text("hello", None));

    [Fact]
    public void AnAllowedRole_IsMentionedAndPings() =>
        CommandMessage
            .Build(
                Plain("hi", "%Mention"),
                new CommandArguments(Some<MentionTarget>(new MentionTarget.Role(_role)), "")
                {
                    RolePingAllowed = true,
                },
                Guild
            )
            .ShouldBe(
                new BuiltMessage.Text("<@&50>", Some<MentionTarget>(new MentionTarget.Role(_role)))
            );

    [Fact]
    public void ARoleNotAllowed_IsWritten_ButDoesNotPing() =>
        Build(Plain("hi", "%Mention"), Some<MentionTarget>(new MentionTarget.Role(_role)))
            .ShouldBe(new BuiltMessage.Text("<@&50>", None));

    [Fact]
    public void ARoleNotAllowed_AddsNoMention_ToTheMessage() =>
        CommandMessage
            .ToMessage(
                Build(Plain("hi", "%Mention"), Some<MentionTarget>(new MentionTarget.Role(_role)))
            )
            .Mentions.ShouldBeEmpty();

    [Fact]
    public void TheEveryoneRole_IsWrittenApart_AndNeverPings() =>
        Build(
                Plain("hi", "hey %Mention"),
                Some<MentionTarget>(new MentionTarget.Role(new RoleId(Guild.Value)))
            )
            .ShouldBe(new BuiltMessage.Text("hey @ everyone", None));

    [Fact]
    public void TheMessage_IsKeptAsTyped() =>
        Build(Plain("say", "say: %Message"), message: "@everyone  twice")
            .ShouldBe(new BuiltMessage.Text("say: @everyone  twice", None));

    [Fact]
    public void OnlyPlaceholders_UsedBare_IsEmpty() =>
        Build(Plain("x", "%Mention %Message")).ShouldBeOfType<BuiltMessage.Empty>();

    [Fact]
    public void APlainMessage_IsCutAt2000() =>
        Build(Plain("x", "%Message"), message: new string('a', 3000))
            .ShouldBeOfType<BuiltMessage.Text>()
            .Content.Length.ShouldBe(CommandMessage.MaxMessageLength);

    [Fact]
    public void AnEmbed_IsCutAt4096() =>
        Build(Embedded("x", "%Message"), message: new string('a', 5000))
            .ShouldBeOfType<BuiltMessage.Embed>()
            .Description.Length.ShouldBe(CommandMessage.MaxEmbedDescriptionLength);

    [Fact]
    public void AnEmbed_KeepsItsColour()
    {
        var embed = Build(Embedded("x", "hello", "9B59B6")).ShouldBeOfType<BuiltMessage.Embed>();

        embed.Description.ShouldBe("hello");
        embed.Colour.IsSome.ShouldBeTrue();
    }

    [Fact]
    public void ToReply_AText_HasTheContentAndOnePing()
    {
        var reply = CommandMessage.ToReply(
            new BuiltMessage.Text("hi", Some<MentionTarget>(new MentionTarget.User(_user)))
        );

        reply.Content.ShouldBe("hi");
        reply.Embed.IsNone.ShouldBeTrue();
        reply.Mentions.ShouldHaveSingleItem().ShouldBe(new UserMention(_user.Value));
    }

    [Fact]
    public void ToReply_AnEmbed_HasNoContent()
    {
        var reply = CommandMessage.ToReply(new BuiltMessage.Embed("hi", None, None));

        reply.Content.ShouldBeEmpty();
        reply.Embed.Map(embed => embed.Description ?? "").ShouldBe(Some("hi"));
        reply.Mentions.ShouldBeEmpty();
    }
}
