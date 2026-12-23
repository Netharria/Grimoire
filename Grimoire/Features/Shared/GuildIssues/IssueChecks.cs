// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Grimoire.Features.Shared.ChannelLocks;
using Grimoire.Features.Shared.GuildLog;
using Grimoire.Features.Shared.SettingsCleanup;
using Grimoire.Functional.Discord;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using LanguageExt;

namespace Grimoire.Features.Shared.GuildIssues;

/// <summary>Who most likely fixes an issue, by its kind. Check works out the exact answer from the server.</summary>
public enum IssueFix
{
    /// <summary>
    ///     <c>/Diagnostics Fix</c> repairs this kind, unless the bot lacks the bit in the server or can't edit the
    ///     channel.
    /// </summary>
    DiagnosticsFix,

    /// <summary>Only a person can fix it.</summary>
    ByHand,
}

/// <summary>Whether a recorded issue still holds. Pure.</summary>
public static class IssueChecks
{
    /// <summary>
    ///     Whether the issue still holds, over the layout and the documents of the modules that are on.
    ///     <c>Resolved</c> too when its module is off, or its log is off. <c>None</c>, and a channel the layout doesn't
    ///     hold (a thread, or one deleted or hidden), are <c>Unknown</c>.
    /// </summary>
    [Pure]
    public static IssueStatus StillHolds(
        IssueCheck check,
        GuildLayout layout,
        ConfiguredSettings settings
    ) =>
        check switch
        {
            IssueCheck.LogPostable(var type) => LogPostable(type, layout, settings),
            IssueCheck.PermissionsIn(var channel, var permissions) => layout
                .Channel(channel)
                .Match(
                    found =>
                        Status(HoldsAll(EffectivePermissions.OfBot(layout, found), permissions)),
                    () => IssueStatus.Unknown
                ),
            IssueCheck.PermissionInServer(var permission) => Status(
                HoldsAll(layout.Bot.Permissions, [permission])
            ),
            IssueCheck.CanLock(var channel) => settings.Moderation.IsNone
                ? IssueStatus.Resolved
                : layout
                    .Channel(channel)
                    .Match(found => Status(BotCanLock(layout, found)), () => IssueStatus.Unknown),
            IssueCheck.MuteRoleUsable => settings.Moderation.Match(
                moderation => Status(MuteRoleUsable(layout, moderation.MuteRole)),
                () => IssueStatus.Resolved
            ),
            IssueCheck.RewardsGiveable => settings.Leveling.Match(
                leveling => Status(RewardsGiveable(layout, leveling.Rewards)),
                () => IssueStatus.Resolved
            ),
            IssueCheck.SetAgain(var removed) => SetAgain(removed, settings),
            IssueCheck.None => IssueStatus.Unknown,
        };

    [Pure]
    private static IssueStatus LogPostable(
        GuildLogType type,
        GuildLayout layout,
        ConfiguredSettings settings
    ) =>
        LogChannel(settings, type)
            .Match(
                channel =>
                    layout
                        .Channel(channel)
                        .Match(
                            found =>
                                Status(
                                    LogChannelRules
                                        .Lacks(
                                            layout,
                                            found.Channel,
                                            LogChannelRules.Needs(type, found.Channel.Type)
                                        )
                                        .IsEmpty
                                ),
                            () => IssueStatus.Unknown
                        ),
                () => IssueStatus.Resolved
            );

    /// <summary>The log's channel, when its module is on and the log is set.</summary>
    [Pure]
    public static Option<ChannelId> LogChannel(ConfiguredSettings settings, GuildLogType type) =>
        SettingReferences
            .Of(settings)
            .Choose(reference =>
                reference is SettingReference.Log log && log.Type == type
                    ? Some(log.Channel)
                    : Option<ChannelId>.None
            )
            .Head;

    [Pure]
    private static IssueStatus Status(bool fine) => fine ? IssueStatus.Resolved : IssueStatus.Holds;

    /// <summary>What <c>/Lock</c>'s rule says the bot lacks to lock the channel, if anything.</summary>
    [Pure]
    public static Option<DiscordPermission> LockLacks(GuildLayout layout, ChannelLayout channel)
    {
        var bot = layout.Bot;
        var inParent = channel
            .Channel.Parent.Bind(layout.Channel)
            .Filter(parent => parent.Channel.Type is DiscordChannelType.Category)
            .Map(parent => EffectivePermissions.OfBot(layout, parent));
        var target = new LockTarget.Channel(
            channel.Channel,
            LockPermissions.SetFor(channel.Channel.Type)
        );
        return LockPermissions.BotLacks(
            target,
            EffectivePermissions.OfBot(layout, channel),
            bot.Permissions,
            inParent,
            Overwrites.BotAllows(channel.Overwrites, bot)
        );
    }

    [Pure]
    private static bool HoldsAll(DiscordPermissions held, Seq<DiscordPermission> permissions) =>
        held.HasPermission(DiscordPermission.Administrator)
        || permissions.ForAll(held.HasPermission);

    [Pure]
    private static bool BotCanLock(GuildLayout layout, ChannelLayout channel) =>
        LockLacks(layout, channel).IsNone;

    /// <summary>
    ///     Resolved once every removed setting that needs setting again is set, or its module is off; a notice with
    ///     none of those ages out.
    /// </summary>
    [Pure]
    private static IssueStatus SetAgain(Seq<RemovedSetting> removed, ConfiguredSettings settings)
    {
        var needed = removed.Filter(setting => setting.NeedsSettingAgain);
        return needed.IsEmpty
            ? IssueStatus.Unknown
            : Status(
                needed.ForAll(setting =>
                    setting switch
                    {
                        RemovedSetting.Log(var type) => LogChannel(settings, type).IsSome
                            || !IsOn(settings, type.GetLogTypeModule()),
                        RemovedSetting.UserCommandChannel => settings.General.UserCommandChannel
                            is not null,
                        RemovedSetting.MuteRole => settings.Moderation.ForAll(moderation =>
                            moderation.MuteRole is not null
                        ),
                        RemovedSetting.Reward or RemovedSetting.Entry => true,
                    }
                )
            );
    }

    [Pure]
    private static bool IsOn(ConfiguredSettings settings, Module module) =>
        module switch
        {
            Module.General => true,
            Module.Moderation => settings.Moderation.IsSome,
            Module.MessageLog => settings.MessageLog.IsSome,
            Module.UserLog => settings.UserLog.IsSome,
            Module.Leveling => settings.Leveling.IsSome,
            Module.AntiSpam => settings.SpamFilter.IsSome,
            _ => false,
        };

    [Pure]
    private static bool MuteRoleUsable(GuildLayout layout, RoleId? muteRole) =>
        muteRole is { } id
        && layout
            .Roles.Find(role => role.Id == id)
            .Exists(role => RewardRefusals.Of(layout.Bot, role) is RewardRefusal.Unknown);

    [Pure]
    private static bool RewardsGiveable(GuildLayout layout, LevelRewards rewards) =>
        toSeq(rewards.Roles.Keys)
            .Choose(id => layout.Roles.Find(role => role.Id == id))
            .ForAll(role => RewardRefusals.Of(layout.Bot, role) is RewardRefusal.Unknown);
}

/// <summary>How to tell whether an issue still holds, from the server as it is now. Data only.</summary>
public closed record IssueCheck
{
    /// <summary>The log is on and the bot can post in its channel (<c>LogChannelRules</c>).</summary>
    public sealed record LogPostable(GuildLogType Type) : IssueCheck;

    /// <summary>The bot holds these in the channel.</summary>
    public sealed record PermissionsIn(ChannelId Channel, Seq<DiscordPermission> Permissions)
        : IssueCheck;

    /// <summary>The bot holds it in the server.</summary>
    public sealed record PermissionInServer(DiscordPermission Permission) : IssueCheck;

    /// <summary><c>/Lock</c>'s rule passes for the channel (<c>LockPermissions.BotLacks</c>).</summary>
    public sealed record CanLock(ChannelId Channel) : IssueCheck;

    /// <summary>A mute role is set, exists, and the bot can give it (Manage Roles, below its role).</summary>
    public sealed record MuteRoleUsable : IssueCheck;

    /// <summary>Every reward role can be given (<c>RewardRefusals</c>).</summary>
    public sealed record RewardsGiveable : IssueCheck;

    /// <summary>A notice of what the cleanup removed: resolved once each of those settings is set again.</summary>
    public sealed record SetAgain(Seq<RemovedSetting> Removed) : IssueCheck;

    /// <summary>Can't be checked from the server's layout; it ages out.</summary>
    public sealed record None : IssueCheck;
}

/// <summary>Whether a recorded issue still holds.</summary>
public enum IssueStatus
{
    Holds,
    Resolved,
    Unknown,
}

/// <summary>
///     The stored form of an <see cref="IssueCheck" />: JSON with a <c>kind</c> discriminator, ids as strings, enums
///     by name. The discriminator may come anywhere in an object, as <c>jsonb</c> reorders keys.
/// </summary>
public static class IssueCheckJson
{
    private static readonly JsonSerializerOptions _options = new()
    {
        AllowOutOfOrderMetadataProperties = true,
        Converters =
        {
            new JsonStringEnumConverter(),
            new ChannelIdConverter(),
            new SeqConverterFactory(),
        },
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { Polymorphism } },
    };

    [Pure]
    public static string Serialize(IssueCheck check) => JsonSerializer.Serialize(check, _options);

    /// <summary>Parses a stored check. One that doesn't parse is a defect, and throws.</summary>
    [Pure]
    public static IssueCheck Parse(string json) =>
        JsonSerializer.Deserialize<IssueCheck>(json, _options)
        ?? throw new InvariantViolationException("A stored issue check is null.");

    private static void Polymorphism(JsonTypeInfo info)
    {
        if (info.Type == typeof(IssueCheck))
            info.PolymorphismOptions = Derived(
                typeof(IssueCheck.LogPostable),
                typeof(IssueCheck.PermissionsIn),
                typeof(IssueCheck.PermissionInServer),
                typeof(IssueCheck.CanLock),
                typeof(IssueCheck.MuteRoleUsable),
                typeof(IssueCheck.RewardsGiveable),
                typeof(IssueCheck.SetAgain),
                typeof(IssueCheck.None)
            );
        else if (info.Type == typeof(RemovedSetting))
            info.PolymorphismOptions = Derived(
                typeof(RemovedSetting.Log),
                typeof(RemovedSetting.UserCommandChannel),
                typeof(RemovedSetting.MuteRole),
                typeof(RemovedSetting.Reward),
                typeof(RemovedSetting.Entry)
            );

        if (info.Type.IsAssignableTo(typeof(RemovedSetting)))
            foreach (
                var derived in info
                    .Properties.Where(property =>
                        property.Name == nameof(RemovedSetting.NeedsSettingAgain)
                    )
                    .ToList()
            )
                info.Properties.Remove(derived);
    }

    private static JsonPolymorphismOptions Derived(params Type[] types)
    {
        var options = new JsonPolymorphismOptions { TypeDiscriminatorPropertyName = "kind" };
        foreach (var type in types)
            options.DerivedTypes.Add(new JsonDerivedType(type, type.Name));
        return options;
    }

    private sealed class ChannelIdConverter : JsonConverter<ChannelId>
    {
        public override ChannelId Read(
            ref Utf8JsonReader reader,
            Type typeToConvert,
            JsonSerializerOptions options
        ) => new(ulong.Parse(reader.GetString()!, NumberStyles.None, CultureInfo.InvariantCulture));

        public override void Write(
            Utf8JsonWriter writer,
            ChannelId value,
            JsonSerializerOptions options
        ) => writer.WriteStringValue(value.Value.ToString(CultureInfo.InvariantCulture));
    }

    private sealed class SeqConverterFactory : JsonConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) =>
            typeToConvert.IsGenericType
            && typeToConvert.GetGenericTypeDefinition() == typeof(Seq<>);

        public override JsonConverter CreateConverter(
            Type typeToConvert,
            JsonSerializerOptions options
        ) =>
            (JsonConverter)
                Activator.CreateInstance(
                    typeof(SeqConverter<>).MakeGenericType(typeToConvert.GetGenericArguments())
                )!;
    }

    private sealed class SeqConverter<T> : JsonConverter<Seq<T>>
    {
        public override Seq<T> Read(
            ref Utf8JsonReader reader,
            Type typeToConvert,
            JsonSerializerOptions options
        ) =>
            toSeq(
                JsonSerializer.Deserialize<T[]>(ref reader, options)
                    ?? throw new JsonException("A list is null.")
            );

        public override void Write(
            Utf8JsonWriter writer,
            Seq<T> value,
            JsonSerializerOptions options
        ) => JsonSerializer.Serialize(writer, value.ToArray(), options);
    }
}
