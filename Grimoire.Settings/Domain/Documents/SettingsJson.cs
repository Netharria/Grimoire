// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json;
using System.Text.Json.Serialization;
using Grimoire.Settings.Domain.Values;

namespace Grimoire.Settings.Domain.Documents;

/// <summary>
///     The one JSON encoding of the settings documents. Snowflakes are written as strings, as in Discord's API, and
///     read from a string or a number. Durations are whole seconds. A default (null, or a false flag) is left out, so
///     a document holds only what a guild chose. Unknown fields are ignored on read.
/// </summary>
public static class SettingsJson
{
    public static JsonSerializerOptions Options { get; } =
        new()
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
            Converters =
            {
                JsonConverters.Snowflake<ChannelId>(id => id.Value, value => new ChannelId(value)),
                JsonConverters.Snowflake<RoleId>(id => id.Value, value => new RoleId(value)),
                JsonConverters.Snowflake<UserId>(id => id.Value, value => new UserId(value)),
                new RewardMessageConverter(),
                new JsonStringEnumConverter<ChannelRule>(),
                JsonConverters.Maps(),
                JsonConverters.Options(),
                JsonConverters.Sets(),
                new NumberConverter<Level>(value => value.Value, Level.FromDatabase),
                new NumberConverter<XpGainAmount>(value => value.Value, XpGainAmount.FromDatabase),
                new NumberConverter<LevelScalingBase>(
                    value => value.Value,
                    LevelScalingBase.FromDatabase
                ),
                new NumberConverter<LevelScalingModifier>(
                    value => value.Value,
                    LevelScalingModifier.FromDatabase
                ),
                new SecondsConverter<XpTimeoutPeriod>(
                    value => value.TotalSeconds,
                    XpTimeoutPeriod.FromDatabase
                ),
                new SecondsConverter<QuickRemovalWindow>(
                    value => value.TotalSeconds,
                    QuickRemovalWindow.FromDatabase
                ),
                new AutoPardonConverter(),
            },
        };

    public static string Serialize<T>(T document)
        where T : class, ISettingsDocument<T> => JsonSerializer.Serialize(document, Options);

    /// <summary>
    ///     Parses a stored document. One that doesn't parse, or is <c>null</c>, throws: it's a defect.
    /// </summary>
    public static T Parse<T>(string json)
        where T : class, ISettingsDocument<T> =>
        JsonSerializer.Deserialize<T>(json, Options)
        ?? throw new InvariantViolationException($"A stored {T.Kind} settings document is null.");

    internal sealed class RewardMessageConverter : JsonConverter<RewardMessage>
    {
        public override RewardMessage Read(
            ref Utf8JsonReader reader,
            Type typeToConvert,
            JsonSerializerOptions options
        ) =>
            RewardMessage.FromDatabase(
                reader.GetString() ?? throw new JsonException("A reward message is null.")
            );

        public override void Write(
            Utf8JsonWriter writer,
            RewardMessage value,
            JsonSerializerOptions options
        ) => writer.WriteStringValue(value.Value);
    }

    /// <summary>The auto-pardon window in whole seconds. A stored 0 or less is no setting.</summary>
    internal sealed class AutoPardonConverter : JsonConverter<AutoPardonWindow?>
    {
        public override bool HandleNull => true;

        public override AutoPardonWindow? Read(
            ref Utf8JsonReader reader,
            Type typeToConvert,
            JsonSerializerOptions options
        ) =>
            reader.TokenType != JsonTokenType.Null && reader.GetInt64() is var seconds and > 0
                ? AutoPardonWindow.FromDatabase(TimeSpan.FromSeconds(seconds))
                : null;

        public override void Write(
            Utf8JsonWriter writer,
            AutoPardonWindow? value,
            JsonSerializerOptions options
        )
        {
            if (value is { } window)
                writer.WriteNumberValue((long)window.Length.TotalSeconds);
            else
                writer.WriteNullValue();
        }
    }

    private sealed class NumberConverter<T>(Func<T, int> unwrap, Func<int, T> wrap)
        : JsonConverter<T>
        where T : struct
    {
        public override T Read(
            ref Utf8JsonReader reader,
            Type typeToConvert,
            JsonSerializerOptions options
        ) => wrap(reader.GetInt32());

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            writer.WriteNumberValue(unwrap(value));
    }

    private sealed class SecondsConverter<T>(Func<T, long> unwrap, Func<long, T> wrap)
        : JsonConverter<T>
        where T : struct
    {
        public override T Read(
            ref Utf8JsonReader reader,
            Type typeToConvert,
            JsonSerializerOptions options
        ) => wrap(reader.GetInt64());

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            writer.WriteNumberValue(unwrap(value));
    }
}
