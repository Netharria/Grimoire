// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using DSharpPlus.Entities;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;

namespace Grimoire.UnitTests.Features.Moderation;

/// <summary>
///     The ported moderation actions' values (spec 3.3), on <see cref="CallFixture" />'s guild: a target, and the mute
///     role at 40.
/// </summary>
internal static class ModerationFixture
{
    public static readonly UserId Target = new(40);
    public static readonly RoleId MuteRole = new(400);
    public static readonly SinId SinNumber = new(7);

    public static string Field(DiscordEmbed embed, string name) => embed.Fields!.Single(field => field.Name == name).Value!;

    public static Seq<string> FieldNames(DiscordEmbed embed) => toSeq(embed.Fields!.Select(field => field.Name!));

    public static object? Value(object parameters, string name) =>
        parameters.GetType().GetProperty(name)!.GetValue(parameters);
}
