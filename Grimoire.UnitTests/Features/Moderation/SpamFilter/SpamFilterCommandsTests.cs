// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Moderation.SpamFilter;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Moderation.SpamFilter;

/// <summary><c>/SpamFilter Override</c> (spec 3.7, section 2.4, OQ-4): SPAM-40 to SPAM-52.</summary>
public sealed class SetSpamFilterOverrideTests
{
    private static readonly ChannelSnapshot _general =
        new(new ChannelId(20), Guild, "general", DiscordChannelType.Text, None);

    private readonly TestEnv _env = new();

    private static Validation<Error, SpamFilterOverrideRequest> Request(SpamFilterOverrideSetting setting,
        ChannelSnapshot? channel = null) =>
        SpamFilterOverrideRequest.Validate(Slash("SpamFilter Override"),
            new SpamFilterOverrideInput(Call(), channel ?? _general, setting));

    private Task<Fin<Reply>> Run(SpamFilterOverrideSetting setting) =>
        this._env.Run(SetSpamFilterOverride<CommandRuntime>.Run(Request(setting).ShouldSucceed()));

    /// <summary>SPAM-52: a text command can name another server's channel.</summary>
    [Fact]
    public void AnotherServersChannel_IsRefused()
        => Request(SpamFilterOverrideSetting.Never, _general with { Guild = new GuildId(99) })
            .ShouldFail().ShouldBeOfType<Invalid>().Message.ShouldBe("That channel does not exist in this server.");

    [Fact]
    public void AnUnlistedSetting_IsRefused()
        => Request((SpamFilterOverrideSetting)7).ShouldFail().ShouldBeOfType<Invalid>().Message
            .ShouldBe("Choose Always, Inherit or Never.");

    [Theory]
    [InlineData(SpamFilterOverrideSetting.Always,
        "Will now always filter spam messages from <#20> and its sub channels/threads.")]
    [InlineData(SpamFilterOverrideSetting.Never,
        "Will now never filter spam messages from <#20> and its sub channels/threads.")]
    [InlineData(SpamFilterOverrideSetting.Inherit,
        "<#20> and its sub channels/threads will now follow the parent channel's spam filter setting.")]
    public async Task EachSetting_RepliesAsToday(SpamFilterOverrideSetting setting, string reply)
    {
        this._env.Settings.Has(Guild, SpamFilterOverrides.Empty.With(new ChannelId(20), SpamFilterOverrideOption.AlwaysFilter));

        (await this.Run(setting).ShouldSucceed()).Embed.Description.ShouldBe(reply);
    }

    [Fact]
    public async Task ASavedChange_IsStored_AndLogged()
    {
        var reply = await this.Run(SpamFilterOverrideSetting.Never).ShouldSucceed();

        this._env.Settings.Versions<SpamFilterOverrides>(Guild).Last().Document.For(new ChannelId(20))
            .ShouldBe(Some(SpamFilterOverrideOption.NeverFilter));
        reply.Log.ShouldBeSome().Message.Embeds.Single().Description
            .ShouldBe($"<@{Moderator.Value}> set the spam filter override of <#20> to Never.");
    }

    /// <summary>SPAM-46, SPAM-47, DD-10: an unchanged write replies the same, and isn't logged.</summary>
    [Fact]
    public async Task AnUnchangedWrite_RepliesTheSame_WithNoLog()
    {
        var reply = await this.Run(SpamFilterOverrideSetting.Inherit).ShouldSucceed();

        reply.Embed.Description.ShouldBe(
            "<#20> and its sub channels/threads will now follow the parent channel's spam filter setting.");
        reply.Log.IsNone.ShouldBeTrue();
    }
}

/// <summary><c>/SpamFilter View</c> (spec 3.7, section 2.4): SPAM-60 to SPAM-64.</summary>
public sealed class ViewSpamFilterOverridesTests
{
    private readonly TestEnv _env = new();

    private static ModeratorCall TheCall => ModeratorCall.Of(Slash("SpamFilter View"), Call()).ShouldSucceed();

    private Task<Fin<Reply>> View() => this._env.Run(ViewSpamFilterOverrides<CommandRuntime>.Run(TheCall));

    private ChannelId Channel(ulong id)
    {
        this._env.Discord.Has(new ChannelSnapshot(new ChannelId(id), Guild, $"c{id}", DiscordChannelType.Text, None));
        return new ChannelId(id);
    }

    [Fact]
    public async Task NoOverrides_SaysNone()
        => (await this.View().ShouldSucceed()).Embed.Description.ShouldBe("None");

    [Fact]
    public async Task EachOverride_IsListed_AndADeletedChannelLeftOut()
    {
        this._env.Settings.Has(Guild, SpamFilterOverrides.Empty
            .With(this.Channel(20), SpamFilterOverrideOption.NeverFilter)
            .With(this.Channel(21), SpamFilterOverrideOption.AlwaysFilter)
            .With(new ChannelId(22), SpamFilterOverrideOption.NeverFilter));

        var reply = await this.View().ShouldSucceed();

        reply.Embed.Author!.Name.ShouldBe("Spam Filter Override Settings");
        reply.Embed.Description.ShouldBe("<#20> - Never Filter\n<#21> - Always Filter\n");
    }

    [Fact]
    public async Task AFailedLookup_FailsTheCommand()
    {
        this._env.Settings.Has(Guild, SpamFilterOverrides.Empty.With(new ChannelId(20), SpamFilterOverrideOption.NeverFilter));
        this._env.Discord.Fails("Discord.GetChannel", new Unavailable("down"));

        (await this.View().ShouldFail()).ShouldBeOfType<Unavailable>();
    }

    [Fact]
    public async Task AFailedRead_FailsTheCommand()
    {
        this._env.Settings.Fails<SpamFilterOverrides>(new Unavailable("down"));

        (await this.View().ShouldFail()).ShouldBeOfType<Unavailable>();
    }

    /// <summary>SPAM-64: many overrides are paged, the first page the reply and the rest follow-ups.</summary>
    [Fact]
    public async Task ManyOverrides_ArePaged()
    {
        var overrides = Enumerable.Range(100, 150).Aggregate(SpamFilterOverrides.Empty,
            (document, id) => document.With(this.Channel((ulong)id), SpamFilterOverrideOption.NeverFilter));
        this._env.Settings.Has(Guild, overrides);

        var reply = await this.View().ShouldSucceed();

        reply.FollowUps.IsEmpty.ShouldBeFalse();
        reply.FollowUps.ShouldAllBe(page => page.Author!.Name == "Spam Filter Override Settings");
    }
}
