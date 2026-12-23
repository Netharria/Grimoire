// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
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
                new SnowflakeConverter<ChannelId>(id => id.Value, value => new ChannelId(value)),
                new SnowflakeConverter<RoleId>(id => id.Value, value => new RoleId(value)),
                new SnowflakeConverter<UserId>(id => id.Value, value => new UserId(value)),
                new RewardMessageConverter(),
                new JsonStringEnumConverter<ChannelRule>(),
                new MapConverterFactory(),
                new OptionConverterFactory(),
                new SetConverterFactory(),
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

    private sealed class SnowflakeConverter<T>(Func<T, ulong> unwrap, Func<ulong, T> wrap)
        : JsonConverter<T>
        where T : struct
    {
        public override T Read(
            ref Utf8JsonReader reader,
            Type typeToConvert,
            JsonSerializerOptions options
        ) =>
            wrap(
                reader.TokenType == JsonTokenType.String
                    ? ulong.Parse(
                        reader.GetString()!,
                        NumberStyles.None,
                        CultureInfo.InvariantCulture
                    )
                    : reader.GetUInt64()
            );

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            writer.WriteStringValue(unwrap(value).ToString(CultureInfo.InvariantCulture));

        public override T ReadAsPropertyName(
            ref Utf8JsonReader reader,
            Type typeToConvert,
            JsonSerializerOptions options
        ) =>
            wrap(ulong.Parse(reader.GetString()!, NumberStyles.None, CultureInfo.InvariantCulture));

        public override void WriteAsPropertyName(
            Utf8JsonWriter writer,
            T value,
            JsonSerializerOptions options
        ) => writer.WritePropertyName(unwrap(value).ToString(CultureInfo.InvariantCulture));
    }

    private sealed class RewardMessageConverter : JsonConverter<RewardMessage>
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

    /// <summary>
    ///     LanguageExt's <c>Map</c> as a JSON object. The key's converter writes it as a property name. Keys are
    ///     written in <c>Map</c>'s sorted order, so the same content always writes the same JSON.
    /// </summary>
    private sealed class MapConverterFactory : JsonConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) =>
            typeToConvert.IsGenericType
            && typeToConvert.GetGenericTypeDefinition() == typeof(Map<,>);

        public override JsonConverter CreateConverter(
            Type typeToConvert,
            JsonSerializerOptions options
        ) =>
            (JsonConverter)
                Activator.CreateInstance(
                    typeof(MapConverter<,>).MakeGenericType(typeToConvert.GetGenericArguments())
                )!;
    }

    private sealed class MapConverter<TKey, TValue> : JsonConverter<Map<TKey, TValue>>
        where TKey : notnull
    {
        public override Map<TKey, TValue> Read(
            ref Utf8JsonReader reader,
            Type typeToConvert,
            JsonSerializerOptions options
        )
        {
            if (reader.TokenType != JsonTokenType.StartObject)
                throw new JsonException($"Expected an object for a map, found {reader.TokenType}.");
            var keys = (JsonConverter<TKey>)options.GetConverter(typeof(TKey));
            var map = LanguageExt.Map<TKey, TValue>.Empty;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                var key = keys.ReadAsPropertyName(ref reader, typeof(TKey), options);
                reader.Read();
                var value = JsonSerializer.Deserialize<TValue>(ref reader, options)
                    ?? throw new JsonException("A map holds a null value.");
                map = map.AddOrUpdate(key, value);
            }

            return map;
        }

        public override void Write(
            Utf8JsonWriter writer,
            Map<TKey, TValue> value,
            JsonSerializerOptions options
        )
        {
            var keys = (JsonConverter<TKey>)options.GetConverter(typeof(TKey));
            writer.WriteStartObject();
            foreach (var (key, item) in value)
            {
                keys.WriteAsPropertyName(writer, key, options);
                JsonSerializer.Serialize(writer, item, options);
            }

            writer.WriteEndObject();
        }
    }

    /// <summary>
    ///     LanguageExt's <c>Option</c> as its value, or <c>null</c> for None. A None property is left out on write, being
    ///     the default, and a missing or <c>null</c> one reads as None.
    /// </summary>
    private sealed class OptionConverterFactory : JsonConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) =>
            typeToConvert.IsGenericType
            && typeToConvert.GetGenericTypeDefinition() == typeof(Option<>);

        public override JsonConverter CreateConverter(
            Type typeToConvert,
            JsonSerializerOptions options
        ) =>
            (JsonConverter)
                Activator.CreateInstance(
                    typeof(OptionConverter<>).MakeGenericType(typeToConvert.GetGenericArguments())
                )!;
    }

    private sealed class OptionConverter<T> : JsonConverter<Option<T>>
    {
        public override bool HandleNull => true;

        public override Option<T> Read(
            ref Utf8JsonReader reader,
            Type typeToConvert,
            JsonSerializerOptions options
        ) =>
            reader.TokenType == JsonTokenType.Null
                ? None
                : Optional(JsonSerializer.Deserialize<T>(ref reader, options));

        public override void Write(
            Utf8JsonWriter writer,
            Option<T> value,
            JsonSerializerOptions options
        ) =>
            value.Match(
                Some: item => JsonSerializer.Serialize(writer, item, options),
                None: writer.WriteNullValue
            );
    }

    /// <summary>LanguageExt's <c>Set</c> as a JSON array, in its sorted order.</summary>
    private sealed class SetConverterFactory : JsonConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) =>
            typeToConvert.IsGenericType
            && typeToConvert.GetGenericTypeDefinition() == typeof(Set<>);

        public override JsonConverter CreateConverter(
            Type typeToConvert,
            JsonSerializerOptions options
        ) =>
            (JsonConverter)
                Activator.CreateInstance(
                    typeof(SetConverter<>).MakeGenericType(typeToConvert.GetGenericArguments())
                )!;
    }

    private sealed class SetConverter<T> : JsonConverter<Set<T>>
    {
        public override Set<T> Read(
            ref Utf8JsonReader reader,
            Type typeToConvert,
            JsonSerializerOptions options
        ) =>
            toSet(
                JsonSerializer.Deserialize<T[]>(ref reader, options)
                    ?? throw new JsonException("A set is null.")
            );

        public override void Write(
            Utf8JsonWriter writer,
            Set<T> value,
            JsonSerializerOptions options
        ) => JsonSerializer.Serialize(writer, value.ToArray(), options);
    }

    /// <summary>The auto-pardon window in whole seconds. A stored 0 or less is no setting.</summary>
    private sealed class AutoPardonConverter : JsonConverter<AutoPardonWindow?>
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
