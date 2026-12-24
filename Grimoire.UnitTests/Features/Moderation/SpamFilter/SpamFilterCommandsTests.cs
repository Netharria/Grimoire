// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Moderation.SpamFilter;
using Grimoire.Features.Shared.ChannelRules;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Moderation.SpamFilter;

/// <summary><c>/SpamFilter View</c> and the channel rules' description.</summary>
public sealed class ViewSpamFilterOverridesTests
{
    private readonly TestEnv _env = new();

    public ViewSpamFilterOverridesTests()
    {
        Seed(this._env.Discord);
    }

    private static ModeratorCall TheCall =>
        ModeratorCall.Of(Slash("SpamFilter View"), Call()).ShouldSucceed();

    private Task<Fin<Reply>> View() =>
        this._env.Run(ViewSpamFilterOverrides<CommandRuntime>.Run(TheCall));

    private ChannelId Channel(ulong id)
    {
        this._env.Discord.Has(
            new ChannelSnapshot(new ChannelId(id), Guild, $"c{id}", DiscordChannelType.Text, None)
        );
        return new ChannelId(id);
    }

    [Fact]
    public async Task NoRules_SaysNone() =>
        (await this.View().ShouldSucceed()).Embed.Description.ShouldBe("None");

    [Fact]
    public async Task EachRule_IsListed_AndADeletedChannelMarked()
    {
        this._env.Settings.Has(
            Guild,
            SpamFilterOverrides
                .Empty.With(this.Channel(20), ChannelRule.Never)
                .With(this.Channel(21), ChannelRule.Always)
                .With(new ChannelId(22), ChannelRule.Never)
        );

        var reply = await this.View().ShouldSucceed();

        reply.Embed.Author!.Name.ShouldBe(ViewSpamFilterOverrides.Title);
        reply.Embed.Description.ShouldBe(
            "<#20> · ✖ Never filter\n"
                + "-# <#21> · ✔ Always filter *(same as the default)*\n"
                + "<#22> · ✖ Never filter *(a thread, or a deleted channel)*\n"
        );
    }

    [Fact]
    public async Task AFailedLayout_FailsTheCommand()
    {
        this._env.Discord.Fails("Discord.GetLayout", new Unavailable("down"));

        (await this.View().ShouldFail()).ShouldBeOfType<Unavailable>();
    }

    [Fact]
    public async Task AFailedRead_FailsTheCommand()
    {
        this._env.Settings.Fails<SpamFilterOverrides>(new Unavailable("down"));

        (await this.View().ShouldFail()).ShouldBeOfType<Unavailable>();
    }

    /// <summary>Many rules are paged, the first page the reply and the rest follow-ups.</summary>
    [Fact]
    public async Task ManyRules_ArePaged()
    {
        var overrides = Enumerable
            .Range(100, 150)
            .Aggregate(SpamFilterOverrides.Empty, (document, id) =>
                document.With(this.Channel((ulong)id), ChannelRule.Never)
            );
        this._env.Settings.Has(Guild, overrides);

        var reply = await this.View().ShouldSucceed();

        reply.FollowUps.IsEmpty.ShouldBeFalse();
        reply.FollowUps.ShouldAllBe(page => page.Author!.Name == ViewSpamFilterOverrides.Title);
    }

    [Fact]
    public void TheChannelRules_ReadAndWriteFilterOptions()
    {
        var set = SpamFilterChannels.Rules;
        var document = SpamFilterOverrides.Empty.With(new ChannelId(20), ChannelRule.Never);

        document.Channels.Find(new ChannelId(20)).ShouldBe(Some(ChannelRule.Never));
        document.For(new ChannelId(20)).ShouldBe(Some(ChannelRule.Never));
        (set.Module, set.Permission).ShouldBe((Module.AntiSpam, DiscordPermission.ManageChannels));
    }
}
