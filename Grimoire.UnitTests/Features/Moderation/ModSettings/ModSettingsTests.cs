// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.ModSettings;
using Grimoire.Features.Shared.Commands;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Structs;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Moderation.ModSettings;

/// <summary>/ModSettings: auto pardon, its wording, and the view.</summary>
public sealed class ModSettingsTests
{
    private readonly TestEnv _env = new();

    private TimeSpan? Stored =>
        this
            ._env.Settings.Versions<ModerationConfig>(Guild)
            .Last.Map(version => version.Document.AutoPardonAfter?.Length)
            .IfNone((TimeSpan?)null);

    private static Validation<Error, AutoPardonRequest> Request(PardonUnit unit, int amount) =>
        AutoPardonRequest.Validate(
            Slash("ModSettings AutoPardon"),
            new AutoPardonInput(Call(), unit, amount)
        );

    private Task<Fin<Reply>> Set(PardonUnit unit, int amount) =>
        this._env.Run(SetAutoPardon<GrimoireRuntime>.Run(Request(unit, amount).ShouldSucceed()));

    [Fact]
    public async Task AWindow_IsStored_AndLogged()
    {
        var reply = await this.Set(PardonUnit.Months, 6).ShouldSucceed();

        reply.Embed.Description.ShouldBe("Sins are now pardoned automatically after 6 months.");
        reply
            .Log.Map(log => log.Message.Embeds.Single().Description ?? "")
            .ShouldBe(Some($"<@{Moderator}> set auto pardon to 6 months."));
        this.Stored.ShouldBe(TimeSpan.FromDays(180));
    }

    [Fact]
    public async Task Zero_ResetsToTheDefault()
    {
        this._env.Settings.Has(
            Guild,
            new ModerationConfig
            {
                AutoPardonAfter = AutoPardonWindow.FromDatabase(TimeSpan.FromDays(10)),
            }
        );

        var reply = await this.Set(PardonUnit.Days, 0).ShouldSucceed();

        reply.Embed.Description.ShouldBe("Auto pardon is back to its default, 30 years.");
        this.Stored.ShouldBeNull();
    }

    [Fact]
    public async Task TheWindowItIsAlready_SaysSo_InYellow()
    {
        this._env.Settings.Has(
            Guild,
            new ModerationConfig
            {
                AutoPardonAfter = AutoPardonWindow.FromDatabase(TimeSpan.FromDays(365)),
            }
        );

        var reply = await this.Set(PardonUnit.Years, 1).ShouldSucceed();

        reply.Embed.Description.ShouldBe("Auto pardon is already 1 year.");
        reply.Embed.Color?.Value.ShouldBe(GrimoireColor.Yellow.Value);
        reply.Log.IsNone.ShouldBeTrue();
    }

    [Fact]
    public void OverAHundredYears_IsRefused_WithoutOverflowing() =>
        Request(PardonUnit.Years, int.MaxValue)
            .ShouldFail()
            .Message.ShouldBe(AutoPardonWindow.TooLong);

    [Fact]
    public void ANegativeAmount_IsRefused() =>
        Request(PardonUnit.Days, -1)
            .ShouldFail()
            .Message.ShouldBe("Auto pardon must be at least a day.");

    [Theory]
    [InlineData(1, "1 day")]
    [InlineData(2, "2 days")]
    [InlineData(30, "1 month")]
    [InlineData(90, "3 months")]
    [InlineData(365, "1 year")]
    [InlineData(10_950, "30 years")]
    [InlineData(45, "45 days")]
    public void AWindow_IsWrittenInItsLargestWholeUnit(int days, string text) =>
        AutoPardonText.Of(TimeSpan.FromDays(days)).ShouldBe(text);

    [Fact]
    public void TheView_ShowsEachSetting() =>
        ViewModSettings
            .Render(
                true,
                AutoPardonWindow.Default,
                new ChannelLine.Deleted(new ChannelId(70)),
                new MuteRoleState.NotConfigured()
            )
            .Embed.Description.ShouldBe(
                "**Module Enabled:** True\n**Auto pardon after:** 30 years\n"
                    + "**Public ban log:** deleted channel (`70`)\n**Mute role:** Off"
            );
}
