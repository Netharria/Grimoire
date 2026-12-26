// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using Grimoire.Features.Moderation.Sins;
using Grimoire.Functional.Telemetry;
using LanguageExt;

namespace Grimoire.UnitTests.Functional.Telemetry;

/// <summary>Which command options become span tags, one test per row of the rule.</summary>
public sealed class CommandOptionsTests
{
    private static Seq<OptionTag> Tags(object? value) => CommandOptions.TagsOf(value);

    [Fact]
    public void AString_IsNeverATag() => Tags("spamming in #general").ShouldBeEmpty();

    [Fact]
    public void Null_IsNoTag() => Tags(null).ShouldBeEmpty();

    [Fact]
    public void AnEnum_IsItsName() =>
        Tags(Module.Moderation).ShouldBe([OptionTag.Of("Moderation")]);

    [Fact]
    public void ABool_IsItself() => Tags(true).ShouldBe([OptionTag.Of(true)]);

    [Theory]
    [InlineData(7)]
    [InlineData(7L)]
    [InlineData((short)7)]
    public void AnInteger_IsALong(object value) => Tags(value).ShouldBe([OptionTag.Of(7L)]);

    [Fact]
    public void AnUnsignedLong_IsText_SoItNeverOverflows() =>
        Tags(ulong.MaxValue)
            .ShouldBe([OptionTag.Of(ulong.MaxValue.ToString(CultureInfo.InvariantCulture))]);

    [Fact]
    public void ADouble_IsItself() => Tags(1.5).ShouldBe([OptionTag.Of(1.5)]);

    [Fact]
    public void ATimeSpan_IsItsSeconds() =>
        Tags(TimeSpan.FromMinutes(2)).ShouldBe([new OptionTag("seconds", 120.0)]);

    [Fact]
    public void ASinId_IsItsValue() => Tags(new SinId(42)).ShouldBe([OptionTag.Of(42L)]);

    [Fact]
    public void ChannelRoleAndMessageIds_AreTheirIds()
    {
        Tags(new ChannelId(20)).ShouldBe([OptionTag.Of("20")]);
        Tags(new RoleId(21)).ShouldBe([OptionTag.Of("21")]);
        Tags(new MessageId(22)).ShouldBe([OptionTag.Of("22")]);
    }

    [Fact]
    public void AUser_IsOnlyGiven_NeverTheirId()
    {
        var tags = Tags(new UserId(123456789));

        tags.ShouldBe([OptionTag.Of(CommandOptions.Given)]);
        tags.ShouldNotContain(tag => tag.Value.ToString()!.Contains("123456789"));
    }

    [Fact]
    public void ACollection_IsItsCount_NeverItsItems() =>
        Tags(new object[] { new UserId(1), new ChannelId(2), "text" })
            .ShouldBe([new OptionTag("count", 3L)]);

    [Fact]
    public void AnUnknownType_IsNoTag() => Tags(new Unknown("secret")).ShouldBeEmpty();

    [Fact]
    public void AnISpanOption_GivesItsOwnTags() =>
        Tags(new Chosen()).ShouldBe([new OptionTag("part", "safe")]);

    [Fact]
    public void Tags_AreNamedUnderTheOptionPrefix()
    {
        var options = CommandOptions.Of([
            ("show", SinQueryType.Mod),
            ("length", TimeSpan.FromSeconds(5)),
            ("reason", "text"),
        ]);

        CommandOptions
            .Tags(options)
            .Items.ShouldBe([
                ("grimoire.command.option.show", "Mod"),
                ("grimoire.command.option.length.seconds", 5.0),
            ]);
    }

    [Fact]
    public void TheLogText_KeepsEveryArgument_InTheFinishedLinesForm()
    {
        var options = CommandOptions.Of([("user", new UserId(5)), ("reason", "spamming")]);

        CommandOptions.LogText(options).ShouldBe(" user '5' reason 'spamming' ");
    }

    [Fact]
    public void NoArguments_HaveNoLogText() => CommandOptions.LogText([]).ShouldBe(string.Empty);

    [Fact]
    public void TheCommandsRootSpan_StartsWithItsOptionTags()
    {
        var invocation = Invocations.Slash with
        {
            Options = CommandOptions.Of([("sin_id", new SinId(9))]),
        };

        Operation
            .Command(invocation, TimeSpan.Zero)
            .StartTags.Find("grimoire.command.option.sin_id")
            .ShouldBe(Some((object)9L));
    }

    private sealed record Unknown(string Value);

    private sealed record Chosen : ISpanOption
    {
        public Seq<OptionTag> SpanTags => [new("part", "safe")];
    }
}
