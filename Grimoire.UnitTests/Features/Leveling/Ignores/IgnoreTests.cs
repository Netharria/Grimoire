// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Leveling.Ignores;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using Grimoire.Features.Leveling;
using Grimoire.Structs;
using LanguageExt;
using static Grimoire.UnitTests.Features.Leveling.LevelingFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Leveling.Ignores;

/// <summary><c>/Ignore</c>: reading text, the request, the targets, the write and the view.</summary>
public sealed class IgnoreTests
{
    private const ulong ChannelIdValue = 123456789012345678;
    private const ulong RoleIdValue = 223456789012345678;
    private const ulong UserIdValue = 323456789012345678;

    private static readonly XpTarget _channel = new XpTarget.Channel(new ChannelId(ChannelIdValue));
    private static readonly XpTarget _role = new XpTarget.Role(new RoleId(RoleIdValue));
    private static readonly XpTarget _user = new XpTarget.Member(new UserId(UserIdValue));

    private readonly TestEnv _env = Seeded(new TestEnv());

    private static IgnoreWord Read(string word) => IgnoreText.Read(word, Guild);

    private static Validation<Error, IgnoreRequest> Request(IgnoreDirection direction, params IgnoreWord[] words) =>
        IgnoreRequest.Validate(Slash("Ignore Add"), new IgnoreInput(Call(), direction, toSeq(words)));

    private static IgnoreWord Known(XpTarget target) => new IgnoreWord.Known(target);

    private Task<Fin<Reply>> Run(IgnoreDirection direction, params IgnoreWord[] words) =>
        this._env.Run(ChangeIgnores<GrimoireRuntime>.Run(Request(direction, words).ShouldSucceed()));

    private XpExclusions Stored =>
        this._env.Settings.Versions<XpExclusions>(Guild).Last.Map(version => version.Document)
            .IfNone(XpExclusions.Empty);

    [Theory]
    [InlineData("<#123456789012345678>", "channel")]
    [InlineData("https://discord.com/channels/10/123456789012345678", "channel")]
    [InlineData("<@&223456789012345678>", "role")]
    [InlineData("<@323456789012345678>", "user")]
    [InlineData("<@!323456789012345678>", "user")]
    public void AMentionOrLink_IsKnownByItsShape(string word, string kind)
        => Read(word).ShouldBe(Known(kind switch
        {
            "channel" => _channel,
            "role" => _role,
            _ => _user
        }));

    [Fact]
    public void ABareId_IsLeftForTheLayout()
        => Read("123456789012345678").ShouldBe(new IgnoreWord.ById(ChannelIdValue));

    [Theory]
    [InlineData("general")]
    [InlineData("https://discord.com/channels/99/123456789012345678")]
    [InlineData("<#12>")]
    public void AnythingElse_IsUnreadable(string word)
        => Read(word).ShouldBe(new IgnoreWord.Unreadable(word));

    [Fact]
    public void NothingNamed_IsRefused()
        => Request(IgnoreDirection.Ignore).ShouldFail().Message.ShouldBe(IgnoreRequest.NothingNamed);

    [Fact]
    public void AnUnreadableWord_IsRefused_ByName()
        => Request(IgnoreDirection.Ignore, Known(_user), new IgnoreWord.Unreadable("general")).ShouldFail().Message
            .ShouldBe("I couldn't read `general`. Use channel, role or member mentions or ids.");

    [Fact]
    public void ABareId_IsAChannel_ThenARole_ThenAMember()
    {
        var layout = Layout() with
        {
            Channels = [new ChannelLayout(new ChannelSnapshot(new ChannelId(ChannelIdValue), Guild, "c",
                DiscordChannelType.Text, None), [])]
        };

        IgnoreTargets.Resolve(Guild, [new IgnoreWord.ById(ChannelIdValue), new IgnoreWord.ById(Bronze.Value),
                new IgnoreWord.ById(UserIdValue)], layout)
            .ShouldSucceed().ShouldBe([_channel, new XpTarget.Role(Bronze), _user]);
    }

    [Fact]
    public void Everyone_IsRefused()
        => IgnoreTargets.Resolve(Guild, [Known(new XpTarget.Role(Everyone))], None).ShouldFail().Message
            .ShouldBe(IgnoreTargets.Everyone);

    [Fact]
    public void ARepeatedTarget_CountsOnce()
        => IgnoreTargets.Resolve(Guild, [Known(_user), Known(_user)], None).ShouldSucceed().ShouldBe([_user]);

    [Fact]
    public async Task Adding_SavesTheTargets_AndLogsWhoAddedThem()
    {
        var reply = await Run(IgnoreDirection.Ignore, Known(_user), Known(_role)).ShouldSucceed();

        reply.Embed.Description.ShouldBe($"<@{UserIdValue}> <@&{RoleIdValue}> are now ignored for XP gain.");
        reply.Log.Map(log => log.Message.Embeds.Single().Description ?? "").ShouldBe(
            Some($"<@{Moderator}>: <@{UserIdValue}> <@&{RoleIdValue}> are now ignored for XP gain."));
        Stored.Targets.ShouldBe([_user, _role], true);
    }

    [Fact]
    public async Task AddingSomeAlreadyIgnored_NamesBoth()
    {
        this._env.Settings.Has(Guild, XpExclusions.Empty.Add([_user]).Document);

        var reply = await Run(IgnoreDirection.Ignore, Known(_user), Known(_role)).ShouldSucceed();

        reply.Embed.Description.ShouldBe(
            $"<@&{RoleIdValue}> are now ignored for XP gain.\n<@{UserIdValue}> were already ignored.");
    }

    [Fact]
    public async Task AddingOnlyWhatIsIgnored_SaysSo_AndWritesNothing()
    {
        this._env.Settings.Has(Guild, XpExclusions.Empty.Add([_user]).Document);

        var reply = await Run(IgnoreDirection.Ignore, Known(_user)).ShouldSucceed();

        reply.Embed.Description.ShouldBe($"<@{UserIdValue}> were already ignored.");
        reply.Embed.Color.ShouldBe(GrimoireColor.Yellow);
        reply.Log.IsNone.ShouldBeTrue();
        this._env.Settings.Versions<XpExclusions>(Guild).Count.ShouldBe(1);
    }

    [Fact]
    public async Task RemovingWhatIsNotIgnored_SaysSo()
        => (await Run(IgnoreDirection.Unignore, Known(_user)).ShouldSucceed()).Embed.Description
            .ShouldBe($"<@{UserIdValue}> weren't ignored.");

    [Fact]
    public async Task Removing_LetsThemEarnAgain()
    {
        this._env.Settings.Has(Guild, XpExclusions.Empty.Add([_user, _role]).Document);

        var reply = await Run(IgnoreDirection.Unignore, Known(_user)).ShouldSucceed();

        reply.Embed.Description.ShouldBe($"<@{UserIdValue}> are no longer ignored for XP gain.");
        Stored.Targets.ShouldBe([_role]);
    }

    [Fact]
    public async Task ACategory_IsNamedAsCoveringItsChannels()
    {
        this._env.Discord.Has(new ChannelSnapshot(Category, Guild, "Events", DiscordChannelType.Category, None));

        var reply = await Run(IgnoreDirection.Ignore, Known(new XpTarget.Channel(Category))).ShouldSucceed();

        reply.Embed.Description.ShouldBe($"<#{Category}> (and every channel in it) are now ignored for XP gain.");
    }

    [Fact]
    public async Task ABareIdOfARole_IsStoredAsTheRole()
    {
        await Run(IgnoreDirection.Ignore, new IgnoreWord.ById(Bronze.Value)).ShouldSucceed();

        Stored.Roles.ShouldBe([Bronze]);
    }

    [Fact]
    public void TheView_ListsEachKindById_AndLeavesOutEmptySections()
    {
        var exclusions = XpExclusions.Empty.Add([_user, new XpTarget.Member(new UserId(5)), _channel]).Document;

        var reply = LevelingEmbeds.Ignores(exclusions);

        reply.Embed.Author!.Name.ShouldBe(LevelingEmbeds.IgnoresTitle);
        reply.Embed.Description.ShouldBe($"**Channels**\n<#{ChannelIdValue}>\n\n**Users**\n<@5>\n<@{UserIdValue}>");
    }

    [Fact]
    public void TheView_WithNothingIgnored_SaysSo()
        => LevelingEmbeds.Ignores(XpExclusions.Empty).Embed.Description.ShouldBe(LevelingEmbeds.NoIgnores);

    [Fact]
    public void TheView_WithHundredsOfItems_IsPaged()
    {
        var many = XpExclusions.Empty.Add(Enumerable.Range(1, 400)
            .Select(XpTarget (id) => new XpTarget.Member(new UserId(100_000_000_000_000_000UL + (ulong)id)))).Document;

        LevelingEmbeds.Ignores(many).FollowUps.IsEmpty.ShouldBeFalse();
    }

    [Fact]
    public void TheTextLead_TagsOnlyHowManyWords()
        => new IgnoreLead([Known(_user), Known(_role)]).SpanTags.Single().Value.ShouldBe(2L);

    [Fact]
    public async Task APlainChannel_IsNamedAlone()
    {
        var reply = await Run(IgnoreDirection.Ignore, Known(new XpTarget.Channel(General))).ShouldSucceed();

        reply.Embed.Description.ShouldBe($"<#{General}> are now ignored for XP gain.");
    }

    [Fact]
    public async Task OnlyMembersAndRoles_NeedNoLayout()
    {
        await Run(IgnoreDirection.Ignore, Known(_user), Known(_role)).ShouldSucceed();

        this._env.Journal.Entries.ShouldNotContain("discord Discord.GetLayout");
    }

    [Fact]
    public void TheView_OrdersChannelsAndRolesById()
    {
        var exclusions = XpExclusions.Empty.Add([
            new XpTarget.Channel(new ChannelId(9)), new XpTarget.Channel(new ChannelId(8)),
            new XpTarget.Role(new RoleId(7)), new XpTarget.Role(new RoleId(6))
        ]).Document;

        LevelingEmbeds.Ignores(exclusions).Embed.Description
            .ShouldBe("**Channels**\n<#8>\n<#9>\n\n**Roles**\n<@&6>\n<@&7>");
    }

    [Fact]
    public void TheTextLead_TagsTheCountByName()
        => new IgnoreLead([Known(_user), Known(_role)]).SpanTags.Single().Suffix.ShouldBe("count");

    [Fact]
    public void NoLeadAndNoItems_AreNoWords()
        => IgnoreInput.WordsOf(null, null).IsEmpty.ShouldBeTrue();
}
