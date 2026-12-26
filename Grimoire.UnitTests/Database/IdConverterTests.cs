// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Migrations;
using Grimoire.Migrations.Model;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Sin = Grimoire.Migrations.Model.Sin;

namespace Grimoire.UnitTests.Database;

/// <summary>
///     Ids are stored as bigint. Each converter is read from the model: the one EF uses for that kind of id.
/// </summary>
public sealed class IdConverterTests
{
    private const ulong Snowflake = 1_234_567_890_123_456_789;

    public static TheoryData<ulong> Values => [1UL, Snowflake, long.MaxValue];

    [Theory]
    [MemberData(nameof(Values))]
    public void EverySnowflakeId_RoundTripsThroughBigint(ulong value)
    {
        RoundTrip(Converter<Message>(nameof(Message.Id)), new MessageId(value))
            .ShouldBe(new MessageId(value));
        RoundTrip(Converter<Message>(nameof(Message.GuildId)), new GuildId(value))
            .ShouldBe(new GuildId(value));
        RoundTrip(Converter<Message>(nameof(Message.ChannelId)), new ChannelId(value))
            .ShouldBe(new ChannelId(value));
        RoundTrip(Converter<Message>(nameof(Message.UserId)), new UserId(value))
            .ShouldBe(new UserId(value));
        RoundTrip(Converter<Pardon>(nameof(Pardon.ModeratorId)), new ModeratorId(value))
            .ShouldBe(new ModeratorId(value));
        RoundTrip(Converter<CustomCommandRole>(nameof(CustomCommandRole.RoleId)), new RoleId(value))
            .ShouldBe(new RoleId(value));
        RoundTrip(Converter<Attachment>(nameof(Attachment.Id)), new AttachmentId(value))
            .ShouldBe(new AttachmentId(value));
    }

    [Fact]
    public void ASnowflake_IsStoredAsTheSameNumber_SoOrderIsKept()
    {
        var converter = Converter<Message>(nameof(Message.GuildId));

        converter.ProviderClrType.ShouldBe(typeof(long));
        converter.ConvertToProvider(new GuildId(Snowflake)).ShouldBe((long)Snowflake);
        ((long)converter.ConvertToProvider(new GuildId(Snowflake))!).ShouldBeLessThan(
            (long)converter.ConvertToProvider(new GuildId(Snowflake + 1))!
        );
    }

    [Fact]
    public void AnActor_IsAModeratorIdOrNull()
    {
        var converter = Converter<Sin>(nameof(Sin.Actor));

        converter.ProviderClrType.ShouldBe(typeof(long?));
        converter
            .ConvertToProvider(new ModerationActor.Moderator(new ModeratorId(Snowflake)))
            .ShouldBe((long)Snowflake);
        converter.ConvertToProvider(new ModerationActor.System()).ShouldBeNull();
        converter
            .ConvertFromProvider((long)Snowflake)
            .ShouldBe(new ModerationActor.Moderator(new ModeratorId(Snowflake)));
    }

    private static object? RoundTrip(ValueConverter converter, object value) =>
        converter.ConvertFromProvider(converter.ConvertToProvider(value));

    private static ValueConverter Converter<TEntity>(string property)
    {
        using var context = new GrimoireMigrationsDbContext(
            new DbContextOptionsBuilder<GrimoireMigrationsDbContext>()
                .UseNpgsql("Host=unused")
                .EnableServiceProviderCaching(false)
                .Options
        );
        return context
            .Model.FindEntityType(typeof(TEntity))!
            .FindProperty(property)!
            .GetValueConverter()!;
    }

    [Fact]
    public void ASinId_IsStoredAsItsOwnBigint() =>
        RoundTrip(Converter<Sin>(nameof(Sin.Id)), new SinId(42)).ShouldBe(new SinId(42));
}
