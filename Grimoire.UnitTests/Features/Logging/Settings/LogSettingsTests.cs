// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using DSharpPlus.Entities;
using Grimoire.Features.Logging.Settings;
using Grimoire.Features.Shared.Commands;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Logging.Settings;

/// <summary>/Log Message and /Log User: what each log needs, and the views.</summary>
public sealed class LogSettingsTests
{
    private readonly TestEnv _env = new();

    public LogSettingsTests() => Seed(this._env.Discord);

    private static ModeratorCall TheCall => ModeratorCall.Of(Slash("Log Message View"), Call()).ShouldSucceed();

    [Theory]
    [InlineData(MessageLogSetting.DeleteLog, GuildLogType.MessageDeleted)]
    [InlineData(MessageLogSetting.BulkDeleteLog, GuildLogType.BulkMessageDeleted)]
    [InlineData(MessageLogSetting.EditLog, GuildLogType.MessageEdited)]
    public void EachMessageSetting_IsItsLog(MessageLogSetting setting, GuildLogType type)
        => MessageLogs.Of(setting).Type.ShouldBe(type);

    [Theory]
    [InlineData(UserLogSetting.JoinLog, GuildLogType.UserJoined)]
    [InlineData(UserLogSetting.LeaveLog, GuildLogType.UserLeft)]
    [InlineData(UserLogSetting.UsernameLog, GuildLogType.UsernameUpdated)]
    [InlineData(UserLogSetting.NicknameLog, GuildLogType.NicknameUpdated)]
    [InlineData(UserLogSetting.AvatarLog, GuildLogType.AvatarUpdated)]
    public void EachUserSetting_IsItsLog(UserLogSetting setting, GuildLogType type)
        => UserLogs.Of(setting).Type.ShouldBe(type);

    [Fact]
    public void TheLogsThatSendFiles_NeedAttachFiles()
        => MessageLogs.All.Map(entry => entry.Kind).Concat(UserLogs.All.Map(entry => entry.Kind))
            .Filter(kind => kind.Needs.Exists(need => need == DiscordPermission.AttachFiles))
            .Map(kind => kind.Type)
            .ShouldBe([GuildLogType.MessageDeleted, GuildLogType.BulkMessageDeleted, GuildLogType.AvatarUpdated]);

    [Fact]
    public async Task TheMessageView_RunsWithTheModuleOff_AndShowsEachLog()
    {
        var edits = new ChannelId(71);
        this._env.Discord.Has(new ChannelSnapshot(edits, Guild, "edits", DiscordChannelType.Text, None));
        this._env.Settings.Has(Guild, new MessageLogConfig { DeleteLogChannel = new ChannelId(70), EditLogChannel = edits });

        var reply = await this._env.Run(ViewLogSettings<GrimoireRuntime>.Message(TheCall)).ShouldSucceed();

        reply.Embed.Description.ShouldBe("**Module Enabled:** False\n**Delete log:** deleted channel (`70`)\n"
                                         + "**Bulk delete log:** Off\n**Edit log:** <#71>");
    }

    [Fact]
    public async Task TheUserView_ListsEveryUserLog()
    {
        var reply = await this._env.Run(ViewLogSettings<GrimoireRuntime>.User(TheCall)).ShouldSucceed();

        reply.Embed.Description.ShouldBe("**Module Enabled:** False\n**Join log:** Off\n**Leave log:** Off\n"
                                         + "**Username log:** Off\n**Nickname log:** Off\n**Avatar log:** Off");
    }
}
