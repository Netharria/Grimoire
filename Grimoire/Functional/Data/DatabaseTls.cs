// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Grimoire.Functional.Data;

/// <summary>How the database connection checks the server: against a CA, or not at all.</summary>
public closed record DatabaseTls
{
    /// <summary>The server's certificate must chain to one of <paramref name="Authorities" />.</summary>
    public sealed record Verified(X509Certificate2Collection Authorities) : DatabaseTls;

    /// <summary>The connection may be encrypted, but the server's certificate isn't checked.</summary>
    public sealed record Unverified : DatabaseTls;

    public DatabaseTls As() => this;

    /// <summary>The setting that holds the CA's PEM.</summary>
    public const string Setting = "ConnectionProperties:CaCertificate";

    /// <summary>
    ///     The CA from <see cref="Setting" />, or <see cref="Unverified" /> when it's empty. Throws when it is set but
    ///     holds no certificate.
    /// </summary>
    public static DatabaseTls Of(IConfiguration configuration) =>
        configuration[Setting] is { } pem && !string.IsNullOrWhiteSpace(pem)
            ? Read(pem)
            : new Unverified().As();

    private static DatabaseTls Read(string pem)
    {
        var authorities = new X509Certificate2Collection();
        try
        {
            authorities.ImportFromPem(pem);
        }
        catch (CryptographicException exception)
        {
            throw new InvalidOperationException(
                $"{Setting} isn't a readable PEM certificate.",
                exception
            );
        }

        return authorities.Count > 0
            ? new Verified(authorities).As()
            : throw new InvalidOperationException($"{Setting} holds no certificate.");
    }
}

/// <summary>Where the bot connects and how it checks the server.</summary>
/// <param name="BuiltFromProperties">The string was built from the <c>ConnectionProperties</c> section.</param>
public sealed record DatabaseSettings(
    string ConnectionString,
    DatabaseTls Tls,
    bool BuiltFromProperties
)
{
    /// <summary>
    ///     <c>ConnectionStrings:Grimoire</c> as given, or one built from <c>ConnectionProperties</c> when that is
    ///     empty: <c>VerifyFull</c> with a CA, <c>Require</c> without.
    /// </summary>
    public static DatabaseSettings Of(IConfiguration configuration)
    {
        var tls = DatabaseTls.Of(configuration);
        return
            configuration.GetConnectionString("Grimoire") is { } given
            && !string.IsNullOrWhiteSpace(given)
            ? new DatabaseSettings(given, tls, false)
            : new DatabaseSettings(
                FromProperties(configuration.GetSection("ConnectionProperties"), tls),
                tls,
                true
            );
    }

    /// <summary>The connection string the <c>ConnectionProperties</c> section describes.</summary>
    [Pure]
    public static string FromProperties(IConfigurationSection section, DatabaseTls tls) =>
        new NpgsqlConnectionStringBuilder
        {
            Host = section["Hostname"],
            Port = Port(section["Port"]),
            Database = section["DbName"],
            Username = section["Username"],
            Password = section["Password"],
            SslMode = tls is DatabaseTls.Verified ? SslMode.VerifyFull : SslMode.Require,
        }.ConnectionString;

    private static int Port(string? port) =>
        string.IsNullOrWhiteSpace(port)
            ? NpgsqlConnection.DefaultPort
            : int.Parse(port, CultureInfo.InvariantCulture);

    /// <summary>Whether the host should warn that the server isn't verified.</summary>
    public bool WarnUnverified => this.BuiltFromProperties && this.Tls is DatabaseTls.Unverified;

    /// <summary>The settings without the connection string, which holds the password.</summary>
    public override string ToString() =>
        $"DatabaseSettings {{ Tls = {this.Tls.GetType().Name}, BuiltFromProperties = {this.BuiltFromProperties} }}";
}
