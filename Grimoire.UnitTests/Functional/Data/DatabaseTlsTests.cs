// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Grimoire.Functional.Data;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Grimoire.UnitTests.Functional.Data;

/// <summary>The database CA setting and the connection string built from <c>ConnectionProperties</c>.</summary>
public sealed class DatabaseTlsTests
{
    private static IConfiguration Config(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(pair => KeyValuePair.Create(pair.Key, pair.Value)))
            .Build();

    private static string Pem(string name)
    {
        using var key = ECDsa.Create();
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256);
        using var certificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(1)
        );
        return certificate.ExportCertificatePem();
    }

    private static IConfiguration Properties(string? ca, string password = "secret") =>
        Config(
            ("ConnectionProperties:Hostname", "db.example"),
            ("ConnectionProperties:Port", "25060"),
            ("ConnectionProperties:DbName", "grimoire"),
            ("ConnectionProperties:Username", "bot"),
            ("ConnectionProperties:Password", password),
            (DatabaseTls.Setting, ca)
        );

    [Fact]
    public void AnEmptySetting_IsUnverified()
    {
        DatabaseTls.Of(Config()).ShouldBeOfType<DatabaseTls.Unverified>();
        DatabaseTls
            .Of(Config((DatabaseTls.Setting, "  ")))
            .ShouldBeOfType<DatabaseTls.Unverified>();
    }

    [Fact]
    public void OnePem_IsVerifiedAgainstIt()
    {
        DatabaseTls
            .Of(Config((DatabaseTls.Setting, Pem("ca"))))
            .ShouldBeOfType<DatabaseTls.Verified>()
            .Authorities.Count.ShouldBe(1);
    }

    [Fact]
    public void ABundle_IsVerifiedAgainstEach()
    {
        DatabaseTls
            .Of(Config((DatabaseTls.Setting, Pem("one") + "\n" + Pem("two"))))
            .ShouldBeOfType<DatabaseTls.Verified>()
            .Authorities.Count.ShouldBe(2);
    }

    [Theory]
    [InlineData("not a certificate")]
    [InlineData("-----BEGIN CERTIFICATE-----\nnope\n-----END CERTIFICATE-----")]
    public void ASettingWithoutACertificate_StopsTheHost(string value)
    {
        Should
            .Throw<InvalidOperationException>(() =>
                DatabaseTls.Of(Config((DatabaseTls.Setting, value)))
            )
            .Message.ShouldContain(DatabaseTls.Setting);
    }

    [Fact]
    public void Properties_WithACa_VerifyFull()
    {
        var settings = DatabaseSettings.Of(Properties(Pem("ca")));

        new NpgsqlConnectionStringBuilder(settings.ConnectionString).SslMode.ShouldBe(
            SslMode.VerifyFull
        );
        settings.WarnUnverified.ShouldBeFalse();
    }

    [Fact]
    public void Properties_WithoutACa_RequireAndWarn()
    {
        var settings = DatabaseSettings.Of(Properties(null));

        var built = new NpgsqlConnectionStringBuilder(settings.ConnectionString);
        built.SslMode.ShouldBe(SslMode.Require);
        built.Host.ShouldBe("db.example");
        built.Port.ShouldBe(25060);
        settings.WarnUnverified.ShouldBeTrue();
        settings.ConnectionString.ShouldNotContain("Trust", Case.Insensitive);
    }

    [Fact]
    public void APasswordWithSeparators_SurvivesTheConnectionString()
    {
        var settings = DatabaseSettings.Of(Properties(null, "a;b=c'd"));

        new NpgsqlConnectionStringBuilder(settings.ConnectionString).Password.ShouldBe("a;b=c'd");
    }

    [Fact]
    public void AGivenConnectionString_IsKept_AndNeverWarns()
    {
        var settings = DatabaseSettings.Of(
            Config(("ConnectionStrings:Grimoire", "Host=local;SSL Mode=Disable"))
        );

        settings.ConnectionString.ShouldBe("Host=local;SSL Mode=Disable");
        settings.WarnUnverified.ShouldBeFalse();
    }

    [Fact]
    public void TheSettings_NeverPrintThePassword()
    {
        DatabaseSettings.Of(Properties(null)).ToString().ShouldNotContain("secret");
    }
}
