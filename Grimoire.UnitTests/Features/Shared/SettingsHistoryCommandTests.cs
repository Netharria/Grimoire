// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Commands;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;

namespace Grimoire.UnitTests.Features.Shared;

public sealed class SettingsHistoryCommandTests
{
    private static readonly GuildId Guild = new(10);

    private static Invocation Slash { get; } = new("settings history", InvocationKind.Slash, Guild,
        new ChannelId(20), new UserId(30), DSharpPlus.Entities.DiscordPermissions.None, DateTimeOffset.UnixEpoch);

    [Fact]
    public void AChoice_InAGuild_IsValid()
        => SettingsHistory.Validate(Slash, SettingsHistoryChoice.Rewards)
            .ShouldBe(Success<Error, SettingsHistoryRequest>(new SettingsHistoryRequest(Guild, SettingsHistoryChoice.Rewards)));

    [Fact]
    public void OutsideAGuild_IsRefused()
        => SettingsHistory.Validate(Slash with { Guild = None }, SettingsHistoryChoice.Rewards).IsFail.ShouldBeTrue();

    [Fact]
    public void AnUnknownChoice_IsRefused()
        => SettingsHistory.Validate(Slash, (SettingsHistoryChoice)99).IsFail.ShouldBeTrue();

    public static TheoryData<SettingsHistoryChoice, string> Choices => new()
    {
        { SettingsHistoryChoice.Modules, "settings.history Modules" },
        { SettingsHistoryChoice.General, "settings.history General" },
        { SettingsHistoryChoice.Leveling, "settings.history Leveling" },
        { SettingsHistoryChoice.Rewards, "settings.history Rewards" },
        { SettingsHistoryChoice.XpIgnores, "settings.history XpExclusions" },
        { SettingsHistoryChoice.MessageLog, "settings.history MessageLog" },
        { SettingsHistoryChoice.MessageLogOverrides, "settings.history MessageLogOverrides" },
        { SettingsHistoryChoice.Moderation, "settings.history Moderation" },
        { SettingsHistoryChoice.SpamFilterOverrides, "settings.history SpamFilterOverrides" },
        { SettingsHistoryChoice.DiagnosticsIgnores, "settings.history DiagnosticsIgnores" },
        { SettingsHistoryChoice.UserLog, "settings.history UserLog" }
    };

    [Theory]
    [MemberData(nameof(Choices))]
    public async Task EachChoice_ReadsItsDocumentsHistory(SettingsHistoryChoice choice, string read)
    {
        var env = new TestEnv();

        await env.Run(SettingsHistory.Run<Grimoire.Functional.Runtime.CommandRuntime>(
            new SettingsHistoryRequest(Guild, choice)));

        env.Journal.Entries.ShouldBe([read]);
    }

    [Fact]
    public async Task TheHistory_ReadsOneMoreThanItShows()
    {
        var env = new TestEnv();
        for (var i = 0; i < 12; i++)
            env.Settings.Has(Guild, new ModuleStates { Leveling = i % 2 == 0 });

        var reply = (await env.Run(SettingsHistory.Run<Grimoire.Functional.Runtime.CommandRuntime>(
            new SettingsHistoryRequest(Guild, SettingsHistoryChoice.Modules)))).ShouldSucceed();

        reply.Embed.Author!.Name.ShouldBe("Module settings: 12 versions");
        reply.Embed.Description!.ShouldContain("**v3**");
        reply.Embed.Description!.ShouldNotContain("**v2**");
    }
}
