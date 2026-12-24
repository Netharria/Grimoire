// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Leveling.Settings;
using Grimoire.Features.Logging.Settings;
using Grimoire.Features.Moderation.ModSettings;
using Grimoire.Features.Shared.GeneralSettings;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Domain.Values;
using Grimoire.Structs;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Logging.Settings;

/// <summary>/Log Message and /Log User: what each log needs, and the views.</summary>
public sealed class LogSettingsTests
{
    private readonly TestEnv _env = new();

    public LogSettingsTests()
    {
        Seed(this._env.Discord);
    }

    private static ModeratorCall TheCall =>
        ModeratorCall.Of(Slash("Log Message View"), Call()).ShouldSucceed();

    [Theory]
    [InlineData(MessageLogSetting.DeleteLog, GuildLogType.MessageDeleted)]
    [InlineData(MessageLogSetting.BulkDeleteLog, GuildLogType.BulkMessageDeleted)]
    [InlineData(MessageLogSetting.EditLog, GuildLogType.MessageEdited)]
    public void EachMessageSetting_IsItsLog(MessageLogSetting setting, GuildLogType type) =>
        MessageLogs.Of(setting).Type.ShouldBe(type);

    [Theory]
    [InlineData(UserLogSetting.JoinLog, GuildLogType.UserJoined)]
    [InlineData(UserLogSetting.LeaveLog, GuildLogType.UserLeft)]
    [InlineData(UserLogSetting.UsernameLog, GuildLogType.UsernameUpdated)]
    [InlineData(UserLogSetting.NicknameLog, GuildLogType.NicknameUpdated)]
    [InlineData(UserLogSetting.AvatarLog, GuildLogType.AvatarUpdated)]
    public void EachUserSetting_IsItsLog(UserLogSetting setting, GuildLogType type) =>
        UserLogs.Of(setting).Type.ShouldBe(type);

    [Theory]
    [InlineData(MessageLogSetting.DeleteLog, "the delete log")]
    [InlineData(MessageLogSetting.BulkDeleteLog, "the bulk delete log")]
    [InlineData(MessageLogSetting.EditLog, "the edit log")]
    [InlineData(MessageLogSetting.ReactionLog, "the reaction removal log")]
    public void EachMessageLog_HasItsName(MessageLogSetting setting, string name) =>
        MessageLogs.Of(setting).Name.ShouldBe(name);

    [Theory]
    [InlineData(UserLogSetting.JoinLog, "the join log")]
    [InlineData(UserLogSetting.LeaveLog, "the leave log")]
    [InlineData(UserLogSetting.UsernameLog, "the username log")]
    [InlineData(UserLogSetting.NicknameLog, "the nickname log")]
    [InlineData(UserLogSetting.AvatarLog, "the avatar log")]
    public void EachUserLog_HasItsName(UserLogSetting setting, string name) =>
        UserLogs.Of(setting).Name.ShouldBe(name);

    [Fact]
    public void TheViews_LabelEachLog()
    {
        MessageLogs
            .All.Map(entry => entry.Label)
            .ShouldBe(["Delete log", "Bulk delete log", "Edit log", "Reaction removal log"]);
        UserLogs
            .All.Map(entry => entry.Label)
            .ShouldBe(["Join log", "Leave log", "Username log", "Nickname log", "Avatar log"]);
    }

    [Fact]
    public void TheOtherLogs_HaveTheirNames()
    {
        LevelLogs.LevelUp.Name.ShouldBe("the level-up log");
        GeneralLogs.Moderation.Name.ShouldBe("the moderation log");
        GeneralLogs.Moderation.Type.ShouldBe(GuildLogType.Moderation);
        ModerationLogs.PublicBan.Name.ShouldBe("the public ban log");
        ModerationLogs.PublicBan.Type.ShouldBe(GuildLogType.PublicModeration);
    }

    [Fact]
    public void ASettingOutsideTheEnum_IsADefect()
    {
        Should
            .Throw<InvariantViolationException>(() => MessageLogs.Of((MessageLogSetting)99))
            .Message.ShouldBe("Unknown message log setting 99.");
        Should
            .Throw<InvariantViolationException>(() => UserLogs.Of((UserLogSetting)99))
            .Message.ShouldBe("Unknown user log setting 99.");
    }

    [Fact]
    public void TheLogsThatSendFiles_NeedAttachFiles() =>
        MessageLogs
            .All.Map(entry => entry.Kind)
            .Concat(UserLogs.All.Map(entry => entry.Kind))
            .Filter(kind => kind.Needs.Exists(need => need == DiscordPermission.AttachFiles))
            .Map(kind => kind.Type)
            .ShouldBe([
                GuildLogType.MessageDeleted,
                GuildLogType.BulkMessageDeleted,
                GuildLogType.AvatarUpdated,
            ]);

    [Fact]
    public async Task TheMessageView_RunsWithTheModuleOff_AndShowsEachLog()
    {
        var edits = new ChannelId(71);
        this._env.Discord.Has(
            new ChannelSnapshot(edits, Guild, "edits", DiscordChannelType.Text, None)
        );
        this._env.Settings.Has(
            Guild,
            new MessageLogConfig { DeleteLogChannel = new ChannelId(70), EditLogChannel = edits }
        );

        var reply = await this
            ._env.Run(ViewLogSettings<GrimoireRuntime>.Message(TheCall))
            .ShouldSucceed();

        reply.Embed.Description.ShouldBe(
            "**Module Enabled:** False\n**Delete log:** deleted channel (`70`)\n"
                + "**Bulk delete log:** Off\n**Edit log:** <#71>\n"
                + "**Reaction removal log:** Off\n**Reaction removal window:** 30 seconds"
        );
    }

    [Fact]
    public async Task TheMessageView_ShowsTheReactionLogAndASetWindow()
    {
        var reactions = new ChannelId(72);
        this._env.Discord.Has(
            new ChannelSnapshot(reactions, Guild, "reactions", DiscordChannelType.Text, None)
        );
        this._env.Settings.Has(
            Guild,
            new MessageLogConfig
            {
                ReactionLogChannel = reactions,
                QuickRemoval = QuickRemovalWindow.Create(90).ShouldSucceed(),
            }
        );

        var reply = await this
            ._env.Run(ViewLogSettings<GrimoireRuntime>.Message(TheCall))
            .ShouldSucceed();

        reply.Embed.Description.ShouldEndWith(
            "**Reaction removal log:** <#72>\n**Reaction removal window:** 90 seconds"
        );
    }

    [Fact]
    public async Task TheUserView_ListsEveryUserLog()
    {
        var reply = await this
            ._env.Run(ViewLogSettings<GrimoireRuntime>.User(TheCall))
            .ShouldSucceed();

        reply.Embed.Description.ShouldBe(
            "**Module Enabled:** False\n**Join log:** Off\n**Leave log:** Off\n"
                + "**Username log:** Off\n**Nickname log:** Off\n**Avatar log:** Off"
        );
    }

    private static Validation<Error, ReactionWindowRequest> WindowRequest(int seconds) =>
        ReactionWindowRequest.Validate(
            Slash("Log Message ReactionWindow"),
            new ReactionWindowInput(Call(), seconds)
        );

    [Fact]
    public async Task AReactionWindow_IsStored_AndLogged()
    {
        var reply = await this
            ._env.Run(SetReactionWindow<GrimoireRuntime>.Run(WindowRequest(45).ShouldSucceed()))
            .ShouldSucceed();

        reply.Embed.Description.ShouldBe(
            "Reactions removed within 45 seconds of being added are now logged."
        );
        reply
            .Log.Map(log => log.Message.Embeds.Single().Description ?? "")
            .ShouldBe(Some($"<@{Moderator}> set the reaction removal window to 45 seconds."));
        this._env.Settings.Versions<MessageLogConfig>(Guild)
            .Last.Map(version => version.Document.Window.Value)
            .ShouldBe(Some(TimeSpan.FromSeconds(45)));
    }

    [Fact]
    public async Task TheReactionWindowItIsAlready_SaysSo_InYellow()
    {
        this._env.Settings.Has(
            Guild,
            new MessageLogConfig { QuickRemoval = QuickRemovalWindow.Create(60).ShouldSucceed() }
        );

        var reply = await this
            ._env.Run(SetReactionWindow<GrimoireRuntime>.Run(WindowRequest(60).ShouldSucceed()))
            .ShouldSucceed();

        reply.Embed.Description.ShouldBe(
            "Reactions removed within 1 minute of being added were already logged."
        );
        reply.Embed.Color?.Value.ShouldBe(GrimoireColor.Yellow.Value);
        reply.Log.IsNone.ShouldBeTrue();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(301)]
    public void AReactionWindowOutsideItsRange_IsRefused(int seconds) =>
        WindowRequest(seconds)
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe("The reaction removal window must be between 1 and 300 seconds.");
}
