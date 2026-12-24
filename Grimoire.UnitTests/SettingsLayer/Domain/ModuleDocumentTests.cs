// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Reflection;
using Grimoire.Functional.Settings;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Domain.Values;
using Module = Grimoire.Settings.Enums.Module;

namespace Grimoire.UnitTests.SettingsLayer.Domain;

/// <summary>Rules every settings document follows.</summary>
public sealed class ModuleDocumentTests
{
    private static readonly Type[] _allDocuments = typeof(ModuleStates)
        .Assembly.GetTypes()
        .Where(type => type is { IsClass: true, IsAbstract: false })
        .Where(type =>
            type.GetInterfaces()
                .Any(i =>
                    i.IsGenericType && i.GetGenericTypeDefinition() == typeof(ISettingsDocument<>)
                )
        )
        .ToArray();

    private static readonly ChannelId _channel = new(long.MaxValue);
    private static readonly RoleId _role = new(42);
    private static readonly UserId _user = new(7);

    public static TheoryData<string> Kinds => new(Enum.GetNames<SettingsDocument>());

    [Fact]
    public void EveryDocumentButModulesAndGeneral_BelongsToAModule() =>
        _allDocuments
            .Where(type =>
                !type.GetInterfaces()
                    .Any(i =>
                        i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IModuleDocument<>)
                    )
            )
            .ShouldBe([typeof(ModuleStates), typeof(GeneralConfig)], true);

    [Fact]
    public void EachDocument_BelongsToTheModuleItsCommandsAreGatedOn()
    {
        ModuleOf<LevelingConfig>().ShouldBe(Module.Leveling);
        ModuleOf<LevelRewards>().ShouldBe(Module.Leveling);
        ModuleOf<XpExclusions>().ShouldBe(Module.Leveling);
        ModuleOf<MessageLogConfig>().ShouldBe(Module.MessageLog);
        ModuleOf<MessageLogOverrides>().ShouldBe(Module.MessageLog);
        ModuleOf<ModerationConfig>().ShouldBe(Module.Moderation);
        ModuleOf<DiagnosticsIgnoreList>().ShouldBe(Module.Moderation);
        ModuleOf<SpamFilterOverrides>().ShouldBe(Module.AntiSpam);
        ModuleOf<UserLogConfig>().ShouldBe(Module.UserLog);
    }

    [Fact]
    public void EveryDocument_IsRegisteredWithDapper() =>
        SettingsSql._documentTypes.ShouldBe(_allDocuments, true);

    [Fact]
    public void EveryKind_HasOneDocumentType() =>
        _allDocuments
            .Select(type =>
                (SettingsDocument)
                    type.GetProperty(
                                nameof(ISettingsDocument<ModuleStates>.Kind),
                                BindingFlags.Public | BindingFlags.Static
                            )!
                        .GetValue(null)!
            )
            .ShouldBe(Enum.GetValues<SettingsDocument>(), true);

    /// <summary>What a write caches equals what a re-read would return.</summary>
    [Theory]
    [MemberData(nameof(Kinds))]
    public void EveryKind_RoundTripsThroughJson_PopulatedAndEmpty(string kind)
    {
        foreach (var document in Samples(Enum.Parse<SettingsDocument>(kind)))
        {
            var type = document.GetType();
            var roundTripped = typeof(ModuleDocumentTests)
                .GetMethod(nameof(RoundTrip), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(type)
                .Invoke(null, [document]);
            roundTripped.ShouldBe(document);
        }
    }

    private static T RoundTrip<T>(T document)
        where T : class, ISettingsDocument<T> =>
        SettingsJson.Parse<T>(SettingsJson.Serialize(document));

    private static Module ModuleOf<T>()
        where T : class, IModuleDocument<T> => T.Module;

    private static object[] Samples(SettingsDocument kind) =>
        kind switch
        {
            SettingsDocument.Modules =>
            [
                ModuleStates.Empty,
                new ModuleStates
                {
                    Leveling = true,
                    UserLog = true,
                    Moderation = true,
                    MessageLog = true,
                    Commands = true,
                    AntiSpam = true,
                },
            ],
            SettingsDocument.General =>
            [
                GeneralConfig.Empty,
                new GeneralConfig
                {
                    ModerationLogChannel = _channel,
                    UserCommandChannel = new ChannelId(2),
                },
            ],
            SettingsDocument.Leveling =>
            [
                LevelingConfig.Empty,
                new LevelingConfig
                {
                    XpGainAmount = XpGainAmount.FromDatabase(9),
                    LevelScalingBase = LevelScalingBase.FromDatabase(20),
                    LevelScalingModifier = LevelScalingModifier.FromDatabase(40),
                    XpTimeout = XpTimeoutPeriod.FromDatabase(300),
                    LogChannel = _channel,
                },
            ],
            SettingsDocument.MessageLog =>
            [
                MessageLogConfig.Empty,
                new MessageLogConfig
                {
                    DeleteLogChannel = _channel,
                    BulkDeleteLogChannel = new ChannelId(3),
                    EditLogChannel = new ChannelId(4),
                },
            ],
            SettingsDocument.Moderation =>
            [
                ModerationConfig.Empty,
                new ModerationConfig
                {
                    PublicModerationLogChannel = _channel,
                    AutoPardonAfter = AutoPardonWindow.FromDatabase(TimeSpan.FromDays(30)),
                    MuteRole = _role,
                },
            ],
            SettingsDocument.UserLog =>
            [
                UserLogConfig.Empty,
                new UserLogConfig
                {
                    JoinLogChannel = _channel,
                    LeaveLogChannel = new ChannelId(5),
                    UsernameLogChannel = new ChannelId(6),
                    NicknameLogChannel = new ChannelId(7),
                    AvatarLogChannel = new ChannelId(8),
                },
            ],
            SettingsDocument.Rewards =>
            [
                LevelRewards.Empty,
                new LevelRewards
                {
                    Roles = Map(
                        (
                            _role,
                            new Reward(
                                Level.FromDatabase(5),
                                RewardMessage.FromDatabase("Well done")
                            )
                        ),
                        (new RoleId(43), new Reward(Level.FromDatabase(10)))
                    ),
                },
            ],
            SettingsDocument.XpExclusions =>
            [
                XpExclusions.Empty,
                new XpExclusions
                {
                    Channels = Map(
                        (_channel, ChannelRule.Never),
                        (new ChannelId(44), ChannelRule.Always)
                    ),
                    Members = Set(_user),
                    Roles = Set(_role),
                },
            ],
            SettingsDocument.MessageLogOverrides =>
            [
                MessageLogOverrides.Empty,
                new MessageLogOverrides
                {
                    Channels = Map(
                        (_channel, ChannelRule.Never),
                        (new ChannelId(9), ChannelRule.Always)
                    ),
                },
            ],
            SettingsDocument.SpamFilterOverrides =>
            [
                SpamFilterOverrides.Empty,
                new SpamFilterOverrides { Channels = Map((_channel, ChannelRule.Never)) },
            ],
            SettingsDocument.DiagnosticsIgnores =>
            [
                DiagnosticsIgnoreList.Empty,
                new DiagnosticsIgnoreList { Roles = Set(_role), Members = Set(_user) },
            ],
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
}
