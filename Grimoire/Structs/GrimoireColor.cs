// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Structs;

public readonly struct GrimoireColor
{
    public static readonly DiscordColor DarkPurple = new(61, 0, 52);
    public static readonly DiscordColor Purple = new(108, 0, 209);
    public static readonly DiscordColor Red = new(163, 0, 0);
    public static readonly DiscordColor Yellow = new(255, 186, 8);
    public static readonly DiscordColor Orange = new(255, 120, 0);
    public static readonly DiscordColor Green = new(0, 128, 0);
    public static readonly DiscordColor Mint = new(34, 255, 194);
    public static readonly DiscordColor Grey = new(79, 84, 92);
    public static DiscordColor FromCustomCommandEmbedColor(CustomCommandEmbedColor color) => new(color.Value);
}
