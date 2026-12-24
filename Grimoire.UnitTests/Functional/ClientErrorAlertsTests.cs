// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Runtime.CompilerServices;
using DSharpPlus.Exceptions;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;

namespace Grimoire.UnitTests.Functional;

/// <summary>The alerts for unhandled exceptions.</summary>
public sealed class ClientErrorAlertsTests
{
    public static TheoryData<Exception, AlertSeverity> Severities =>
        new()
        {
#pragma warning disable CA2201
            { new NullReferenceException(), AlertSeverity.Warning },
#pragma warning restore CA2201
            {
                (NotFoundException)RuntimeHelpers.GetUninitializedObject(typeof(NotFoundException)),
                AlertSeverity.Warning
            },
            { new InvalidOperationException(), AlertSeverity.Urgent },
        };

    [Theory]
    [MemberData(nameof(Severities))]
    public void AnUnhandledException_IsAWarning_OnlyForAMissingThing(
        Exception exception,
        AlertSeverity severity
    ) => ClientErrorAlerts.Unhandled("mute", exception, None, None).Severity.ShouldBe(severity);

    [Fact]
    public void AnUnhandledException_NamesTheActionAndErrorId()
    {
        var exception = new InvalidOperationException("boom");

        var alert = ClientErrorAlerts.Unhandled(
            "mute",
            exception,
            Some("abc"),
            Some(new GuildId(7))
        );

        alert.Type.ShouldBe(AlertType.UnhandledException);
        alert.Discriminator.ShouldBe(Some("mute"));
        alert.Message.ShouldBe("Encountered exception while executing mute [Id `abc`]");
        alert.Exception.ShouldBe(Some<Exception>(exception));
        alert.Guild.ShouldBe(Some(new GuildId(7)));
    }

    [Fact]
    public void AnUnhandledException_WithoutAnErrorId_NamesTheAction() =>
        ClientErrorAlerts
            .Unhandled("MessageCreated", new InvalidOperationException(), None, None)
            .Message.ShouldBe("Encountered exception while executing MessageCreated");

    [Fact]
    public void AGatewayError_IsAWarning_WithItsMessage()
    {
        var exception = new IOException("socket closed");

        var alert = ClientErrorAlerts.Gateway(exception);

        alert.Severity.ShouldBe(AlertSeverity.Warning);
        alert.Type.ShouldBe(AlertType.GatewayError);
        alert.Message.ShouldBe("socket closed");
        alert.Exception.ShouldBe(Some<Exception>(exception));
    }
}
