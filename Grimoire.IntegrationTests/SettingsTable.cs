// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.IntegrationTests;

/// <summary>A settings table that a failure test makes refuse writes or reads.</summary>
public sealed record SettingsTable(string Name)
{
    public static readonly SettingsTable Documents = new("GuildSettings");
    public static readonly SettingsTable Mutes = new("Mutes");
    public static readonly SettingsTable ChannelLocks = new("ChannelLocks");
    public static readonly SettingsTable ThreadLocks = new("ThreadLocks");

    public const string Schema = "Settings";

    public string Qualified => $"\"{Schema}\".\"{this.Name}\"";

    public override string ToString() => this.Qualified;
}
