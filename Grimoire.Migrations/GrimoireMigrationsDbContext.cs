// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Migrations.Conventions;
using Grimoire.Migrations.Model;
using ProxiedMessageLink = Grimoire.Migrations.Model.ProxiedMessageLink;
using Sin = Grimoire.Migrations.Model.Sin;

namespace Grimoire.Migrations;

/// <summary>
///     The one EF context: it migrates the database, the <c>public</c> and <c>Settings</c> schemas as one ordered
///     chain, and is never queried. Each <c>public</c> table is named after its set; each <c>Settings</c> table names
///     itself and its schema in its configuration.
/// </summary>
public sealed class GrimoireMigrationsDbContext(
    DbContextOptions<GrimoireMigrationsDbContext> options
) : DbContext(options)
{
    internal DbSet<AlertOccurrence> AlertOccurrences { get; init; }

    internal DbSet<Attachment> Attachments { get; init; }

    internal DbSet<Avatar> Avatars { get; init; }

    internal DbSet<CustomCommand> CustomCommands { get; init; }

    internal DbSet<CustomCommandRole> CustomCommandsRole { get; init; }

    internal DbSet<CustomCommandUsage> CustomCommandUsages { get; init; }

    internal DbSet<GuildIssueRow> GuildIssues { get; init; }

    internal DbSet<LeaderboardRefresh> LeaderboardRefresh { get; init; }

    internal DbSet<Message> Messages { get; init; }

    internal DbSet<MessageHistoryEntry> MessageHistory { get; init; }

    internal DbSet<ServerDisplayNameHistory> ServerDisplayNameHistory { get; init; }

    internal DbSet<Pardon> Pardons { get; init; }

    internal DbSet<PardonReasonHistory> PardonReasonHistory { get; init; }

    internal DbSet<ProxiedMessageLink> ProxiedMessages { get; init; }

    internal DbSet<Reaction> Reactions { get; init; }

    internal DbSet<PublishedMessage> PublishedMessages { get; init; }

    internal DbSet<Sin> Sins { get; init; }

    internal DbSet<SinReasonHistory> SinReasonHistory { get; init; }

    internal DbSet<UsernameHistory> UsernameHistory { get; init; }

    internal DbSet<XpHistoryEntry> XpHistory { get; init; }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
        configurationBuilder.ConfigureStronglyTypedIds();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(GrimoireMigrationsDbContext).Assembly);
}
