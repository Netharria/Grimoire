// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using Grimoire.Features.Shared.Alerts;
using Grimoire.Functional.Capabilities;

namespace Grimoire.UnitTests.Features.Alerts;

public sealed class AlertKeyTests
{
    private static AlertKey Key(
        AlertType type,
        string? discriminator = null,
        Exception? exception = null
    ) => AlertKey.Of(type, Optional(discriminator), Optional(exception));

    [Fact]
    public void Same_inputs_produce_the_same_key() =>
        Key(AlertType.SlowCommand, "level").ShouldBe(Key(AlertType.SlowCommand, "level"));

    [Fact]
    public void Different_discriminator_produces_a_different_key() =>
        Key(AlertType.SlowCommand, "level").ShouldNotBe(Key(AlertType.SlowCommand, "mute"));

    [Fact]
    public void Different_type_produces_a_different_key() =>
        Key(AlertType.SlowCommand, "level").ShouldNotBe(Key(AlertType.GuildIssue, "level"));

    [Fact]
    public void Different_exception_type_produces_a_different_key()
    {
        var a = AlertTestHelpers.Thrown(() => new InvalidOperationException("x"));
        var b = AlertTestHelpers.Thrown(() => new ArgumentException("x"));

        Key(AlertType.UnhandledException, null, a)
            .ShouldNotBe(Key(AlertType.UnhandledException, null, b));
    }

    [Fact]
    public void Exception_message_does_not_affect_the_key() =>
        Key(AlertType.UnhandledException, null, Throw("first"))
            .ShouldBe(Key(AlertType.UnhandledException, null, Throw("second")));

    [Fact]
    public void Key_is_16_hex_characters() =>
        Key(AlertType.GatewayDisconnected).Value.ShouldMatch("^[0-9A-F]{16}$");

    /// <summary>Known keys, as stored in existing rows.</summary>
    [Theory]
    [InlineData(AlertType.SlowCommand, "level", "53D5AB54CEFC324B")]
    [InlineData(AlertType.GuildIssue, "audit-log.forbidden", "AACDE6AF4E91C523")]
    [InlineData(AlertType.GatewayDisconnected, null, "E4064BCD6666D389")]
    public void The_key_is_the_same_as_before_the_types(
        AlertType type,
        string? discriminator,
        string expected
    ) => Key(type, discriminator).Value.ShouldBe(expected);

    [Fact]
    public void An_alert_keys_itself_by_its_type_discriminator_and_exception() =>
        AlertTestHelpers.Warning().Key.ShouldBe(Key(AlertType.SlowCommand, "level"));

    [Fact]
    public void A_long_exception_type_name_is_cut_to_300_characters() =>
        ExceptionTypeName
            .FromDatabase(new string('x', 400))
            .Value.Length.ShouldBe(ExceptionTypeName.MaxLength);

    private static Exception Throw(string message) =>
        AlertTestHelpers.Thrown(() => new InvalidOperationException(message));

    [Fact]
    public void The_same_exception_from_another_method_is_another_key() =>
        Key(AlertType.UnhandledException, null, ParsedHere())
            .ShouldNotBe(Key(AlertType.UnhandledException, null, ParsedThere()));

    [Fact]
    public void The_same_method_on_another_line_is_the_same_key() =>
        Key(AlertType.UnhandledException, null, ThrownAt(true))
            .ShouldBe(Key(AlertType.UnhandledException, null, ThrownAt(false)));

    private static Exception ParsedHere()
    {
        try
        {
            _ = int.Parse("here", CultureInfo.InvariantCulture);
        }
        catch (Exception ex)
        {
            return ex;
        }

        throw new InvalidOperationException("The parse did not throw.");
    }

    private static Exception ParsedThere()
    {
        try
        {
            _ = int.Parse("there", CultureInfo.InvariantCulture);
        }
        catch (Exception ex)
        {
            return ex;
        }

        throw new InvalidOperationException("The parse did not throw.");
    }

    private static Exception ThrownAt(bool first)
    {
        try
        {
            if (first)
                throw new InvalidOperationException("first");
            throw new InvalidOperationException("second");
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    [Fact]
    public void A_short_exception_type_name_is_kept_whole() =>
        ExceptionTypeName.FromDatabase("System.Exception").Value.ShouldBe("System.Exception");
}

public sealed class OccurrenceCountTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void Below_one_is_invalid(int value) =>
        OccurrenceCount.From(value).IsFail.ShouldBeTrue();

    [Fact]
    public void One_and_more_are_counts() => AlertTestHelpers.Count(4).Value.ShouldBe(4);

    [Fact]
    public void Below_one_says_why() =>
        OccurrenceCount
            .From(0)
            .ShouldFail()
            .Message.ShouldBe("A warning happens at least once, not 0 times.");

    [Fact]
    public void A_stored_count_below_one_is_a_defect() =>
        Should
            .Throw<InvariantViolationException>(() => OccurrenceCount.FromDatabase(0))
            .Message.ShouldBe("A stored warning has a count of 0.");

    [Fact]
    public void Counts_add() => (OccurrenceCount.One + AlertTestHelpers.Count(2)).Value.ShouldBe(3);
}

public sealed class AlertSettingsTests
{
    [Fact]
    public void Set_values_are_read()
    {
        var (settings, problems) = AlertSettings.Parse(
            "10",
            "20",
            "07:30",
            "https://trace/{traceId}"
        );

        settings.ShouldBe(
            new AlertSettings(
                Some(new ChannelId(10)),
                Some(new ChannelId(20)),
                new TimeOnly(7, 30),
                Some("https://trace/{traceId}")
            )
        );
        problems.ShouldBeEmpty();
    }

    [Fact]
    public void Unset_channels_turn_alerts_off_and_say_so()
    {
        var (settings, problems) = AlertSettings.Parse(null, " ", null, null);

        settings.ShouldBe(AlertSettings.Off);
        problems.ShouldBe([
            "Urgent alerts are off: channelId is not set.",
            "The daily warning report is off: warningChannelId is not set.",
        ]);
    }

    [Fact]
    public void Values_that_are_not_ids_or_times_say_so_and_the_report_keeps_nine_oclock()
    {
        var (settings, problems) = AlertSettings.Parse("general", "20", "noon", null);

        settings.UrgentChannel.IsNone.ShouldBeTrue();
        settings.ReportTime.ShouldBe(AlertSettings.DefaultReportTime);
        problems.ShouldBe([
            "Urgent alerts are off: channelId is not a channel id.",
            "warningReportTimeUtc is not a time; the daily warning report posts at 09:00 UTC.",
        ]);
    }
}
