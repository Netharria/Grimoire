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
        /// <summary>
        ///     The emoji as a <see cref="ReactionEmoji" />: an emoji with id 0 is a standard Unicode emoji, any other a
        ///     custom one.
        /// </summary>
        [Pure]
        public Validation<Error, ReactionEmoji> ToReactionEmoji() =>
            emoji.Id == 0
                ? ReactionEmoji
                    .Standard.Create(emoji.Name)
                    .Map(ReactionEmoji (standard) => standard)
                : (
                    emoji.Name is null
                        ? Success<Error, Option<EmojiName>>(None)
                        : EmojiName.Create(emoji.Name).Map(Some)
                )
                    .Bind(name =>
                        ReactionEmoji.Custom.Create(new EmojiId(emoji.Id), name, emoji.IsAnimated)
                    )
                    .Map(ReactionEmoji (custom) => custom);
    }
}
