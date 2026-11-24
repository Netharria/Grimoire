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
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Shared;

public sealed class SettingsHistoryCommandTests
{
    private static Invocation Slash { get; } = new("settings history", InvocationKind.Slash, Guild,
        new ChannelId(20), new UserId(30), DSharpPlus.Entities.DiscordPermissions.None, DateTimeOffset.UnixEpoch);

    private static Validation<Error, SettingsHistoryRequest> Validate(SettingsHistoryChoice choice,
        Invocation? invocation = null) =>
        SettingsHistoryRequest.Validate(invocation ?? Slash, Call(), choice);

    private static SettingsHistoryRequest Request(SettingsHistoryChoice choice) => Validate(choice).ShouldSucceed();

    [Fact]
    public void AChoice_InAGuild_IsValid()
    {
        var request = Request(SettingsHistoryChoice.Rewards);

        (request.Call.Guild, request.Setting).ShouldBe((Guild, SettingsHistoryChoice.Rewards));
    }

    [Fact]
    public void OutsideAGuild_IsRefused()
        => Validate(SettingsHistoryChoice.Rewards, Slash with { Guild = None }).ShouldFail().ShouldBeOfType<Invalid>()
            .Message.ShouldBe(ModeratorCall.NotInAGuild);

    [Fact]
    public void AnUnknownChoice_IsRefused()
        => Validate((SettingsHistoryChoice)99).ShouldFail().ShouldBeOfType<Invalid>()
            .Message.ShouldBe("Choose one of the listed settings.");

    /// <summary>Q2a (spec 3.5b): both failures are reported, not only the guild's.</summary>
    [Fact]
    public void AnUnknownChoice_OutsideAGuild_GetsBothMessages()
        => Validate((SettingsHistoryChoice)99, Slash with { Guild = None }).ShouldFail().AsIterable()
            .Select(error => error.Message)
            .ShouldBe([ModeratorCall.NotInAGuild, "Choose one of the listed settings."]);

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
            Request(choice)));

        env.Journal.Entries.ShouldBe([read]);
    }

    [Fact]
    public async Task TheHistory_ReadsOneMoreThanItShows()
    {
        var env = new TestEnv();
        for (var i = 0; i < 12; i++)
            env.Settings.Has(Guild, new ModuleStates { Leveling = i % 2 == 0 });

        var reply = (await env.Run(SettingsHistory.Run<Grimoire.Functional.Runtime.CommandRuntime>(
            Request(SettingsHistoryChoice.Modules)))).ShouldSucceed();

        reply.Embed.Author!.Name.ShouldBe("Module settings: 12 versions");
        reply.Embed.Description!.ShouldContain("**v3**");
        reply.Embed.Description!.ShouldNotContain("**v2**");
    }
}
