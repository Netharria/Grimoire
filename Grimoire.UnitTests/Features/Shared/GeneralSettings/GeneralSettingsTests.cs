// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Shared.Commands;
using Grimoire.Features.Shared.GeneralSettings;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Shared.GeneralSettings;

/// <summary>/GeneralSettings: the user command channel, and the view.</summary>
public sealed class GeneralSettingsTests
{
    private static readonly ChannelId _bots = new(70);
    private readonly TestEnv _env = new();

    public GeneralSettingsTests()
    {
        Seed(this._env.Discord);
    }

    private ChannelId? Stored =>
        this
            ._env.Settings.Versions<GeneralConfig>(Guild)
            .Last.Map(version => version.Document.UserCommandChannel)
            .IfNone((ChannelId?)null);

    private Task<Fin<Reply>> Set(ChannelOption option, ChannelSnapshot? picked = null) =>
        this._env.Run(
            SetUserCommandChannel<GrimoireRuntime>.Run(
                UserCommandChannelRequest
                    .Validate(
                        Slash("GeneralSettings UserCommands"),
                        new LogChannelInput(Call(), new ChannelPick(option, None), Optional(picked))
                    )
                    .ShouldSucceed()
            )
        );

    private static ChannelSnapshot Channel(DiscordChannelType type = DiscordChannelType.Text) =>
        new(_bots, Guild, "bots", type, None);

    [Fact]
    public async Task AChannel_IsStored_WithoutCheckingTheBotsPermissions()
    {
        this._env.Discord.Fails("Discord.PermissionsIn", FakeDiscord.Outage());

        var reply = await this.Set(ChannelOption.SelectChannel, Channel()).ShouldSucceed();

        reply.Embed.Description.ShouldBe($"Updated the user command channel to <#{_bots}>");
        reply.Log.IsSome.ShouldBeTrue();
        this.Stored.ShouldBe(_bots);
    }

    [Fact]
    public async Task ACategory_IsRefused() =>
        (await this.Set(ChannelOption.SelectChannel, Channel(DiscordChannelType.Category)))
            .ShouldFail()
            .Message.ShouldBe($"<#{_bots}> can't hold messages. Pick a text channel.");

    [Fact]
    public async Task Off_WhenAlreadyOff_SaysSo() =>
        (await this.Set(ChannelOption.Off).ShouldSucceed()).Embed.Description.ShouldBe(
            "The user command channel is already off."
        );

    [Fact]
    public async Task TheView_ShowsBothChannels()
    {
        this._env.Discord.Has(Channel());
        this._env.Settings.Has(Guild, new GeneralConfig { UserCommandChannel = _bots });

        var reply = await this
            ._env.Run(
                ViewGeneralSettings<GrimoireRuntime>.Run(
                    ModeratorCall.Of(Slash("GeneralSettings View"), Call()).ShouldSucceed()
                )
            )
            .ShouldSucceed();

        reply.Embed.Description.ShouldBe(
            $"**Moderation log:** Off\n**User command channel:** <#{_bots}>"
        );
    }
}
