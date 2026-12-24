// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.CustomCommands;

/// <summary>
///     A command being edited. <see cref="Text" /> and <see cref="Colour" /> are kept as typed, valid or not;
///     <see cref="Problems" /> lists what's wrong, and <see cref="Validate" /> turns the draft into a version.
/// </summary>
/// <param name="OpenedAt">
///     The newest version when the editor opened, which Save must still find newest; None for a new
///     name.
/// </param>
/// <param name="Current">The command as it was when the editor opened, to tell whether the draft changed it.</param>
/// <param name="Conflict">The newest version a refused Save found; the editor then offers "Save anyway".</param>
public sealed record CommandDraft(
    DraftToken Token,
    GuildId Guild,
    UserId Editor,
    CustomCommandName Name,
    Option<DateTimeOffset> OpenedAt,
    Option<LearnedCommand> Current,
    string Text,
    DraftFormat Format,
    string Colour,
    CommandAccess Access,
    Option<SaveConflict> Conflict,
    DateTimeOffset TouchedAt
)
{
    /// <summary>What's wrong with the draft, one sentence each; empty when Save may write it.</summary>
    public Seq<string> Problems =>
        this.Parts.Match(
            Succ: _ => Seq<string>(),
            Fail: errors => toSeq(errors.AsIterable().Select(error => error.Message).Distinct())
        );

    private Validation<
        Error,
        (CustomCommandContent Content, CommandFormat Format, CommandAccess Access)
    > Parts =>
        (CustomCommandContent.Create(this.Text, this.Limit), this.ValidFormat, this.ValidAccess)
            .Apply((content, format, access) => (content, format, access))
            .As();

    private ContentLimit Limit =>
        this.Format is DraftFormat.Embed ? ContentLimit.Embed : ContentLimit.Plain;

    private Validation<Error, CommandFormat> ValidFormat =>
        (this.Format, string.IsNullOrWhiteSpace(this.Colour)) switch
        {
            (DraftFormat.Plain, _) => Success<Error, CommandFormat>(CommandFormat.PlainText),
            (_, true) => Success<Error, CommandFormat>(new CommandFormat.Embed(None)),
            _ => CustomCommandEmbedColor
                .Create(this.Colour)
                .Match(
                    Succ: colour =>
                        Success<Error, CommandFormat>(new CommandFormat.Embed(Some(colour))),
                    Fail: _ => Fail<Error, CommandFormat>(new Invalid(BadColour))
                ),
        };

    public const string BadColour =
        "An embed colour is a hex colour code: 6 digits from 0–9 and A–F, such as #9B59B6.";

    private Validation<Error, CommandAccess> ValidAccess =>
        toSeq(
            this.Access.Allow.Filter(this.Access.Deny.Contains)
                .AsEnumerable()
                .OrderBy(role => role.Value)
        ) switch
        {
            { IsEmpty: true } => Success<Error, CommandAccess>(this.Access),
            var both => Fail<Error, CommandAccess>(
                Error.Many(
                    both.Map(role =>
                        (Error)new Invalid($"<@&{role.Value}> can't be both allowed and denied.")
                    )
                )
            ),
        };

    /// <summary>Whether saving would make a version that differs from <see cref="Current" />.</summary>
    public bool Changed =>
        this.Current.Match(
            current =>
                this.Parts.Match(
                    Succ: parts =>
                        parts.Content != current.Content
                        || parts.Format != current.Format
                        || !SameAccess(parts.Access, current.Access),
                    Fail: _ => true
                ),
            () => true
        );

    private static bool SameAccess(CommandAccess left, CommandAccess right) =>
        Same(left.Allow, right.Allow) && Same(left.Deny, right.Deny);

    private static bool Same(LanguageExt.HashSet<RoleId> left, LanguageExt.HashSet<RoleId> right) =>
        left.Count == right.Count && left.ForAll(right.Contains);

    /// <summary>The format the text would be posted in, with the colour when it's valid.</summary>
    public CommandFormat Shown =>
        this.Format is DraftFormat.Embed
            ? new CommandFormat.Embed(CustomCommandEmbedColor.Create(this.Colour).ToOption())
            : CommandFormat.PlainText;

    /// <summary>
    ///     A draft of <paramref name="name" />: a copy of <paramref name="current" />, or a blank plain message for a
    ///     new name. Roles not in <paramref name="roles" /> (deleted ones) are dropped. Pure.
    /// </summary>
    [Pure]
    public static CommandDraft New(
        DraftToken token,
        ModeratorCall call,
        CustomCommandName name,
        Option<LearnedCommand> current,
        Func<RoleId, bool> roles
    ) =>
        current.Match(
            command => Of(token, call, name, current, command.CreatedAt, command, roles),
            () =>
                new CommandDraft(
                    token,
                    call.Guild,
                    call.Acting.Invoker.User.Id,
                    name,
                    None,
                    None,
                    string.Empty,
                    DraftFormat.Plain,
                    string.Empty,
                    CommandAccess.Everyone,
                    None,
                    call.At
                )
        );

    private static CommandDraft Of(
        DraftToken token,
        ModeratorCall call,
        CustomCommandName name,
        Option<LearnedCommand> current,
        DateTimeOffset openedAt,
        LearnedCommand start,
        Func<RoleId, bool> roles
    ) =>
        Of(
            token,
            call.Guild,
            call.Acting.Invoker.User.Id,
            name,
            current,
            openedAt,
            start,
            roles,
            call.At
        );

    private static CommandDraft Of(
        DraftToken token,
        GuildId guild,
        UserId editor,
        CustomCommandName name,
        Option<LearnedCommand> current,
        DateTimeOffset openedAt,
        LearnedCommand start,
        Func<RoleId, bool> roles,
        DateTimeOffset at
    ) =>
        new(
            token,
            guild,
            editor,
            name,
            openedAt,
            current,
            start.Content.Value,
            start.Format is CommandFormat.Embed ? DraftFormat.Embed : DraftFormat.Plain,
            start.Format is CommandFormat.Embed(var colour)
                ? colour.Match(value => value.Value, () => string.Empty)
                : string.Empty,
            new CommandAccess(start.Access.Allow.Filter(roles), start.Access.Deny.Filter(roles)),
            None,
            at
        );

    /// <summary>
    ///     A draft that starts as the picked version, compared with <paramref name="current" /> and saved only if
    ///     the version newest when the picker opened still is. Pure.
    /// </summary>
    [Pure]
    public static CommandDraft From(
        VersionPick pick,
        Option<LearnedCommand> current,
        Func<RoleId, bool> roles,
        DateTimeOffset at
    ) =>
        Of(
            pick.Token,
            pick.Guild,
            pick.Editor,
            pick.Name,
            current,
            pick.OpenedAt,
            pick.Picked.Command,
            roles,
            at
        );

    /// <summary>The draft with <paramref name="change" /> made; a change clears a refused Save's offer. Pure.</summary>
    [Pure]
    public CommandDraft Apply(DraftChange change, DateTimeOffset at) =>
        (
            change switch
            {
                DraftChange.Text(var content) => this with { Text = content },
                DraftChange.Colour(var colour) => this with { Colour = colour.Trim() },
                DraftChange.Format(var to) => this with { Format = to },
                DraftChange.Allow(var roles) => this with
                {
                    Access = this.Access with { Allow = toHashSet(roles) },
                },
                DraftChange.Deny(var roles) => this with
                {
                    Access = this.Access with { Deny = toHashSet(roles) },
                },
            }
        ) with
        {
            Conflict = None,
            TouchedAt = at,
        };

    [Pure]
    public CommandDraft WithConflict(SaveConflict newest, DateTimeOffset at) =>
        this with
        {
            Conflict = newest,
            TouchedAt = at,
        };

    /// <summary>The version Save would write, by <paramref name="call" />'s moderator at its time. Pure.</summary>
    [Pure]
    public Validation<Error, LearnedCommand> Validate(ModeratorCall call) =>
        this.Parts.Map(parts => new LearnedCommand(
            this.Name,
            parts.Format,
            parts.Content,
            parts.Access,
            call.Acting.Actor,
            call.At
        ));
}

/// <summary>How a draft is to be posted; the colour stays in the draft while it's plain.</summary>
public enum DraftFormat
{
    Plain,
    Embed,
}

/// <summary>One change the editor makes to a draft.</summary>
public closed record DraftChange
{
    /// <summary>The text modal's submit: the text as typed.</summary>
    public sealed record Text(string Content) : DraftChange;

    /// <summary>The colour modal's submit: the embed colour as typed; empty is the default colour.</summary>
    public sealed record Colour(string Value) : DraftChange;

    public sealed record Format(DraftFormat To) : DraftChange;

    /// <summary>The roles that may use it, as chosen; none means everyone.</summary>
    public sealed record Allow(Seq<RoleId> Roles) : DraftChange;

    /// <summary>The roles that may never use it, as chosen.</summary>
    public sealed record Deny(Seq<RoleId> Roles) : DraftChange;

    /// <summary>This case as a <see cref="DraftChange" />.</summary>
    public DraftChange As() => this;
}

/// <summary>What a refused save found: the newest version now, or None when the command was forgotten.</summary>
public sealed record SaveConflict(Option<DateTimeOffset> Newest)
{
    /// <summary>"Someone else changed !x 2 minutes ago." or "Someone else forgot !x."</summary>
    [Pure]
    public string Sentence(CustomCommandName name) =>
        this.Newest.Match(
            at => $"Someone else changed !{name} <t:{at.ToUnixTimeSeconds()}:R>.",
            () => $"Someone else forgot !{name}."
        );
}

/// <summary>Which of a command's roles still exist in the server.</summary>
public static class ExistingRoles<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>
    ///     A test for "this role is in the server". With no roles to check (<paramref name="access" /> None or empty),
    ///     every role passes and Discord isn't asked.
    /// </summary>
    public static Eff<RT, Func<RoleId, bool>> Of(GuildId guild, Option<CommandAccess> access) =>
        access.Exists(roles => !roles.Allow.IsEmpty || !roles.Deny.IsEmpty)
            ? Discord<RT>
                .GetLayout(guild)
                .Map(
                    Func<RoleId, bool> (layout) =>
                        toHashSet(layout.Roles.Map(role => role.Id)).Contains
                )
            : Eff<RT, Func<RoleId, bool>>.Pure(_ => true);
}
