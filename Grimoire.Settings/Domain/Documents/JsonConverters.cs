// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Grimoire.Settings.Domain.Documents;

/// <summary>
///     The JSON converters the stored documents share: snowflake ids written as strings (read from a string or a
///     number, and usable as property names), and language-ext's <c>Map</c>, <c>Option</c>, <c>Set</c> and
///     <c>Seq</c>.
/// </summary>
public static class JsonConverters
{
    /// <summary>A snowflake id as a string, read from a string or a number.</summary>
    public static JsonConverter<T> Snowflake<T>(Func<T, ulong> unwrap, Func<ulong, T> wrap)
        where T : struct => new SnowflakeConverter<T>(unwrap, wrap);

    /// <summary>A <c>Map</c> as an object, its keys as property names in sorted order.</summary>
    public static JsonConverterFactory Maps() => new MapConverterFactory();

    /// <summary>An <c>Option</c> as its value, or <c>null</c> for None.</summary>
    public static JsonConverterFactory Options() => new OptionConverterFactory();

    /// <summary>A <c>Set</c> as an array, in sorted order.</summary>
    public static JsonConverterFactory Sets() => new SetConverterFactory();

    /// <summary>A <c>Seq</c> as an array.</summary>
    public static JsonConverterFactory Seqs() => new SeqConverterFactory();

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

    /// <summary>LanguageExt's <c>Seq</c> as a JSON array.</summary>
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
