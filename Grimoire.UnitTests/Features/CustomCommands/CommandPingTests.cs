// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.CustomCommands.Use;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.CustomCommands;

/// <summary>Whether a custom command's role target pings, against the fake runtime.</summary>
public sealed class CommandPingTests
{
    private static readonly ChannelId _channel = new(20);
    private static readonly RoleId _staff = new(60);

    private readonly TestEnv _env = new();

    public CommandPingTests()
    {
        this._env.Discord.Has(
                new ChannelSnapshot(_channel, Some(Guild), "general", DiscordChannelType.Text, None)
            )
            .Has(TheModerator);
    }

    private static RoleSnapshot Staff(bool mentionable) =>
        new(_staff, Guild, "Staff", 5, DiscordPermissions.None, false)
        {
            IsMentionable = mentionable,
        };

    private static CommandArguments Pinging(MentionTarget target) => new(Some(target), "");

    private async Task<CommandArguments> Checked(CommandArguments args) =>
        (
            await this._env.Run(
                Telemetry<CommandRuntime>.Span(
                    Operation.Event("probe", None),
                    CommandPing<CommandRuntime>.Checked(Guild, _channel, Moderator, args)
                )
            )
        ).ShouldSucceed();

    private Option<object> Tag => this._env.Telemetry.Spans.Last().Tagged.Find(CommandPing.PingTag);

    [Fact]
    public void AMentionableRole_MayBePingedByAnyone() =>
        CommandPing.Allows(Staff(true), DiscordPermissions.None).ShouldBeTrue();

    [Fact]
    public void ARoleThatIsNotMentionable_NeedsMentionEveryone()
    {
        CommandPing.Allows(Staff(false), DiscordPermissions.None).ShouldBeFalse();
        CommandPing
            .Allows(Staff(false), new DiscordPermissions(DiscordPermission.MentionEveryone))
            .ShouldBeTrue();
        CommandPing
            .Allows(Staff(false), new DiscordPermissions(DiscordPermission.Administrator))
            .ShouldBeTrue();
    }

    [Fact]
    public async Task AMentionableRole_Pings()
    {
        this._env.Discord.Has(Staff(true));

        (
            await this.Checked(Pinging(new MentionTarget.Role(_staff)))
        ).RolePingAllowed.ShouldBeTrue();
        this.Tag.ShouldBe(Some((object)"role"));
    }

    [Fact]
    public async Task ARoleTheInvokerCannotPing_IsShownOnly()
    {
        this._env.Discord.Has(Staff(false));

        (
            await this.Checked(Pinging(new MentionTarget.Role(_staff)))
        ).RolePingAllowed.ShouldBeFalse();
        this.Tag.ShouldBe(Some((object)"role_shown_only"));
    }

    [Fact]
    public async Task AnInvokerWithMentionEveryoneInTheChannel_PingsARoleThatIsNotMentionable()
    {
        this._env.Discord.Has(Staff(false))
            .HasPermissions(
                _channel,
                Moderator,
                new DiscordPermissions(DiscordPermission.MentionEveryone)
            );

        (
            await this.Checked(Pinging(new MentionTarget.Role(_staff)))
        ).RolePingAllowed.ShouldBeTrue();
    }

    [Fact]
    public async Task ADeletedRole_IsUnchecked_AndDoesNotPing()
    {
        (
            await this.Checked(Pinging(new MentionTarget.Role(_staff)))
        ).RolePingAllowed.ShouldBeFalse();
        this.Tag.ShouldBe(Some((object)"role_unchecked"));
    }

    [Fact]
    public async Task AnOutage_IsUnchecked_AndDoesNotFailTheUse()
    {
        this._env.Discord.Has(Staff(true)).Fails("Discord.GetRole", FakeDiscord.Outage());

        (
            await this.Checked(Pinging(new MentionTarget.Role(_staff)))
        ).RolePingAllowed.ShouldBeFalse();
        this.Tag.ShouldBe(Some((object)"role_unchecked"));
    }

    [Fact]
    public async Task AUser_PingsWithoutALookup()
    {
        (
            await this.Checked(Pinging(new MentionTarget.User(Moderator)))
        ).RolePingAllowed.ShouldBeFalse();
        this.Tag.ShouldBe(Some((object)"user"));
        this._env.Journal.Entries.ShouldNotContain(entry => entry.Contains("Discord.GetRole"));
    }

    [Fact]
    public async Task TheEveryoneRole_MakesNoLookup()
    {
        (
            await this.Checked(Pinging(new MentionTarget.Role(new RoleId(Guild.Value))))
        ).RolePingAllowed.ShouldBeFalse();
        this.Tag.ShouldBe(Some((object)"none"));
        this._env.Journal.Entries.ShouldNotContain(entry => entry.Contains("Discord.GetRole"));
    }

    [Fact]
    public async Task NoMention_IsNone()
    {
        await this.Checked(new CommandArguments(None, "hi"));
        this.Tag.ShouldBe(Some((object)"none"));
    }
}
