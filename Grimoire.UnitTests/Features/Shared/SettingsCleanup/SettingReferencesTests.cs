// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Reflection;
using System.Runtime.CompilerServices;
using Grimoire.Features.Shared.SettingsCleanup;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;
using Module = Grimoire.Settings.Enums.Module;

namespace Grimoire.UnitTests.Features.Shared.SettingsCleanup;

/// <summary>
///     One document per setting that names a channel or role, each naming <see cref="Id" /> and nothing else. The
///     completeness tests compare this table with the documents' members, so a new setting can't be missed.
/// </summary>
internal static class SettingSamples
{
    public const ulong Id = 77;
    public static readonly ChannelId Channel = new(Id);
    public static readonly RoleId Role = new(Id);

    public static readonly IReadOnlyDictionary<string, object> All = new Dictionary<string, object>
    {
        ["GeneralConfig.ModerationLogChannel"] = new GeneralConfig
        {
            ModerationLogChannel = Channel,
        },
        ["GeneralConfig.UserCommandChannel"] = new GeneralConfig { UserCommandChannel = Channel },
        ["ModerationConfig.PublicModerationLogChannel"] = new ModerationConfig
        {
            PublicModerationLogChannel = Channel,
        },
        ["ModerationConfig.MuteRole"] = new ModerationConfig { MuteRole = Role },
        ["MessageLogConfig.DeleteLogChannel"] = new MessageLogConfig { DeleteLogChannel = Channel },
        ["MessageLogConfig.BulkDeleteLogChannel"] = new MessageLogConfig
        {
            BulkDeleteLogChannel = Channel,
        },
        ["MessageLogConfig.EditLogChannel"] = new MessageLogConfig { EditLogChannel = Channel },
        ["MessageLogConfig.ReactionLogChannel"] = new MessageLogConfig
        {
            ReactionLogChannel = Channel,
        },
        ["UserLogConfig.JoinLogChannel"] = new UserLogConfig { JoinLogChannel = Channel },
        ["UserLogConfig.LeaveLogChannel"] = new UserLogConfig { LeaveLogChannel = Channel },
        ["UserLogConfig.UsernameLogChannel"] = new UserLogConfig { UsernameLogChannel = Channel },
        ["UserLogConfig.NicknameLogChannel"] = new UserLogConfig { NicknameLogChannel = Channel },
        ["UserLogConfig.AvatarLogChannel"] = new UserLogConfig { AvatarLogChannel = Channel },
        ["LevelingConfig.LogChannel"] = new LevelingConfig { LogChannel = Channel },
        ["LevelingConfig.RewardLogChannel"] = new LevelingConfig { RewardLogChannel = Channel },
        ["MessageLogOverrides.Channels"] = MessageLogOverrides.Empty.With(
            Channel,
            ChannelRule.Never
        ),
        ["SpamFilterOverrides.Channels"] = SpamFilterOverrides.Empty.With(
            Channel,
            ChannelRule.Never
        ),
        ["XpExclusions.Channels"] = XpExclusions
            .Empty.Add([new XpTarget.Channel(Channel)])
            .Document,
        ["XpExclusions.Roles"] = XpExclusions.Empty.Add([new XpTarget.Role(Role)]).Document,
        ["LevelRewards.Roles"] = LevelRewards
            .Empty.Set(new RewardEntry(Role, Level.FromDatabase(20), None))
            .Document,
        ["DiagnosticsIgnoreList.Roles"] = DiagnosticsIgnoreList
            .Empty.Add([new DiagnosticsTarget.Role(Role)])
            .Document,
    };

    /// <summary>
    ///     Every settings document member that names channels or roles: a <c>ChannelId</c> or <c>RoleId</c>, or a
    ///     collection keyed by one.
    /// </summary>
    public static IEnumerable<string> Discovered() =>
        typeof(ISettingsDocument<>)
            .Assembly.GetTypes()
            .Where(type =>
                type is { IsClass: true, IsAbstract: false }
                && type.GetInterfaces()
                    .Any(contract =>
                        contract.IsGenericType
                        && contract.GetGenericTypeDefinition() == typeof(ISettingsDocument<>)
                    )
            )
            .SelectMany(type =>
                type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .Where(property => Names(property.PropertyType))
                    .Select(property => $"{type.Name}.{property.Name}")
            );

    private static bool Names(Type type)
    {
        var bare = Nullable.GetUnderlyingType(type) ?? type;
        return bare == typeof(ChannelId)
            || bare == typeof(RoleId)
            || (
                bare.IsGenericType
                && bare.GetGenericArguments()[0] is var key
                && (key == typeof(ChannelId) || key == typeof(RoleId))
            );
    }

    /// <summary>Every module on, every document empty but <paramref name="document" />.</summary>
    public static ConfiguredSettings With(object document) =>
        new(
            document as GeneralConfig ?? GeneralConfig.Empty,
            document as ModerationConfig ?? ModerationConfig.Empty,
            document as DiagnosticsIgnoreList ?? DiagnosticsIgnoreList.Empty,
            (
                document as MessageLogConfig ?? MessageLogConfig.Empty,
                document as MessageLogOverrides ?? MessageLogOverrides.Empty
            ),
            document as UserLogConfig ?? UserLogConfig.Empty,
            (
                document as LevelingConfig ?? LevelingConfig.Empty,
                document as LevelRewards ?? LevelRewards.Empty,
                document as XpExclusions ?? XpExclusions.Empty
            ),
            document as SpamFilterOverrides ?? SpamFilterOverrides.Empty
        );
}

public sealed class SettingReferencesTests
{
    private static readonly ChannelId _logs = new(1);
    private static readonly ChannelId _other = new(2);

    [Fact]
    public void The_samples_cover_every_setting_that_names_a_channel_or_role() =>
        SettingSamples.Discovered().Order().ShouldBe(SettingSamples.All.Keys.Order());

    [Fact]
    public void Every_setting_but_the_mute_role_is_a_reference()
    {
        foreach (
            var (key, document) in SettingSamples.All.Where(sample =>
                sample.Key != "ModerationConfig.MuteRole"
            )
        )
            SettingReferences.Of(SettingSamples.With(document)).ShouldHaveSingleItem(key);
    }

    [Fact]
    public void The_cleanup_removes_every_setting_and_leaves_the_empty_document()
    {
        foreach (var (key, document) in SettingSamples.All)
        {
            var type = document.GetType();
            var role =
                key
                is "ModerationConfig.MuteRole"
                    or "LevelRewards.Roles"
                    or "XpExclusions.Roles"
                    or "DiagnosticsIgnoreList.Roles";
            var name = role ? nameof(Cleanup.WithoutRole) : nameof(Cleanup.WithoutChannel);
            var method = (
                typeof(Cleanup).GetMethod(name, [type, role ? typeof(RoleId) : typeof(ChannelId)])
                ?? typeof(Cleanup)
                    .GetMethods()
                    .SingleOrDefault(candidate =>
                        candidate.Name == name && candidate.IsGenericMethodDefinition
                    )
                    ?.MakeGenericMethod(type)
            ).ShouldNotBeNull(key);

            var result = (ITuple)
                method.Invoke(
                    null,
                    [document, role ? SettingSamples.Role : SettingSamples.Channel]
                )!;

            result[0]
                .ShouldBe(
                    type.GetProperty("Empty", BindingFlags.Public | BindingFlags.Static)!
                        .GetValue(null),
                    key
                );
            ((Seq<RemovedSetting>)result[1]!).Count.ShouldBe(1, key);
        }
    }

    [Fact]
    public void They_come_module_by_module_in_the_reports_order()
    {
        var settings = new ConfiguredSettings(
            new GeneralConfig { ModerationLogChannel = _logs, UserCommandChannel = _other },
            new ModerationConfig { PublicModerationLogChannel = _logs },
            DiagnosticsIgnoreList.Empty.Add([new DiagnosticsTarget.Role(new RoleId(9))]).Document,
            (
                new MessageLogConfig { EditLogChannel = _logs, DeleteLogChannel = _logs },
                MessageLogOverrides.Empty.With(_other, ChannelRule.Always)
            ),
            new UserLogConfig { LeaveLogChannel = _logs },
            (
                new LevelingConfig { LogChannel = _logs },
                LevelRewards
                    .Empty.Set(new RewardEntry(new RoleId(5), Level.FromDatabase(30), None))
                    .Document.Set(new RewardEntry(new RoleId(6), Level.FromDatabase(10), None))
                    .Document,
                XpExclusions
                    .Empty.Add([new XpTarget.Role(new RoleId(7)), new XpTarget.Channel(_other)])
                    .Document
            ),
            SpamFilterOverrides.Empty.With(_other, ChannelRule.Always)
        );

        SettingReferences
            .Of(settings)
            .ShouldBe([
                new SettingReference.Log(GuildLogType.PublicModeration, _logs),
                new SettingReference.Entry(
                    SettingsCollection.DiagnosticsIgnores,
                    new EntryTarget.Role(new RoleId(9))
                ),
                new SettingReference.Log(GuildLogType.Moderation, _logs),
                new SettingReference.UserCommandChannel(_other),
                new SettingReference.Entry(
                    SettingsCollection.SpamFilterOverrides,
                    new EntryTarget.Channel(_other)
                ),
                new SettingReference.Log(GuildLogType.MessageDeleted, _logs),
                new SettingReference.Log(GuildLogType.MessageEdited, _logs),
                new SettingReference.Entry(
                    SettingsCollection.MessageLogOverrides,
                    new EntryTarget.Channel(_other)
                ),
                new SettingReference.Log(GuildLogType.UserLeft, _logs),
                new SettingReference.Log(GuildLogType.Leveling, _logs),
                new SettingReference.Reward(new RoleId(6), 10),
                new SettingReference.Reward(new RoleId(5), 30),
                new SettingReference.Entry(
                    SettingsCollection.XpExclusions,
                    new EntryTarget.Channel(_other)
                ),
                new SettingReference.Entry(
                    SettingsCollection.XpExclusions,
                    new EntryTarget.Role(new RoleId(7))
                ),
            ]);
    }

    [Fact]
    public void Within_a_collection_entries_come_by_id_and_rewards_by_level_then_role()
    {
        var settings = new ConfiguredSettings(
            new GeneralConfig(),
            None,
            None,
            None,
            None,
            (
                new LevelingConfig(),
                LevelRewards
                    .Empty.Set(new RewardEntry(new RoleId(8), Level.FromDatabase(10), None))
                    .Document.Set(new RewardEntry(new RoleId(4), Level.FromDatabase(10), None))
                    .Document,
                XpExclusions
                    .Empty.Add([new XpTarget.Role(new RoleId(9)), new XpTarget.Role(new RoleId(3))])
                    .Document
            ),
            SpamFilterOverrides
                .Empty.With(new ChannelId(30), ChannelRule.Always)
                .With(new ChannelId(20), ChannelRule.Never)
        );

        SettingReferences
            .Of(settings)
            .ShouldBe([
                new SettingReference.Entry(
                    SettingsCollection.SpamFilterOverrides,
                    new EntryTarget.Channel(new ChannelId(20))
                ),
                new SettingReference.Entry(
                    SettingsCollection.SpamFilterOverrides,
                    new EntryTarget.Channel(new ChannelId(30))
                ),
                new SettingReference.Reward(new RoleId(4), 10),
                new SettingReference.Reward(new RoleId(8), 10),
                new SettingReference.Entry(
                    SettingsCollection.XpExclusions,
                    new EntryTarget.Role(new RoleId(3))
                ),
                new SettingReference.Entry(
                    SettingsCollection.XpExclusions,
                    new EntryTarget.Role(new RoleId(9))
                ),
            ]);
    }

    [Fact]
    public void A_module_that_is_off_gives_none_and_a_log_that_is_off_is_not_one()
    {
        var settings = new ConfiguredSettings(
            GeneralConfig.Empty,
            None,
            None,
            None,
            None,
            None,
            None
        );

        SettingReferences.Of(settings).ShouldBeEmpty();
    }

    [Fact]
    public void Each_reference_belongs_to_its_module()
    {
        new SettingReference.Log(GuildLogType.Moderation, _logs).Module.ShouldBe(Module.General);
        new SettingReference.Log(GuildLogType.PublicModeration, _logs).Module.ShouldBe(
            Module.Moderation
        );
        new SettingReference.UserCommandChannel(_logs).Module.ShouldBe(Module.General);
        new SettingReference.Reward(new RoleId(1), 1).Module.ShouldBe(Module.Leveling);
        Enum.GetValues<SettingsCollection>()
            .Select(collection =>
                new SettingReference.Entry(collection, new EntryTarget.Channel(_logs)).Module
            )
            .ShouldBe([Module.MessageLog, Module.AntiSpam, Module.Leveling, Module.Moderation]);
    }
}
