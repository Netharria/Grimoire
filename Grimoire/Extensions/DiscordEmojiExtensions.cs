// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;

namespace Grimoire.Extensions;

public static class DiscordEmojiExtensions
{
    extension(DiscordEmoji emoji)
    {
        /// <summary>The emoji as a <see cref="ReactionEmoji" />, through <see cref="ReactionEmoji.Of" />.</summary>
        [Pure]
        public Validation<Error, ReactionEmoji> ToReactionEmoji() =>
            ReactionEmoji.Of(emoji.Id, emoji.Name, emoji.IsAnimated);
    }
}
