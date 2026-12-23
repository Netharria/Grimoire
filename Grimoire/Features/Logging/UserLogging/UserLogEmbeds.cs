// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Features.Logging.UserLogging;

/// <summary>The user log's embeds. Pure.</summary>
public static class UserLogEmbeds
{
    public static string Mention(UserId user) => $"<@{user.Value}>";
}
