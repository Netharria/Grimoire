// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Capabilities;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;

namespace Grimoire.UnitTests.Functional.Fakes;

/// <summary>
///     Guild settings in memory, seeded as records. Each document keeps its versions with who and when. A write
///     applies the same pure plan as the live store (<see cref="DocumentWrite.Plan{T,R}" />), so <c>Unchanged</c>
///     means the same thing here. Every call is in the <see cref="Journal" /> as <c>settings.read {Kind}</c>,
///     <c>settings.write {Kind}</c> or <c>settings.history {Kind}</c>. It has no cache.
/// </summary>
public sealed class FakeSettings(Journal journal) : ISettingsIO
{
    private readonly Atom<HashMap<(GuildId, SettingsDocument), Seq<StoredVersion>>> _documents =
        Atom(HashMap<(GuildId, SettingsDocument), Seq<StoredVersion>>());

    private readonly Atom<
        Seq<(Option<SettingsDocument> Kind, Error Error, int Remaining)>
    > _failures = Atom(Seq<(Option<SettingsDocument>, Error, int)>());

    /// <summary>When set, every write fails with this error; reads still answer.</summary>
    public Option<Error> WritesFail { get; set; }

    public IO<T> Read<T>(GuildId guild)
        where T : class, ISettingsDocument<T> =>
        this.Call($"settings.read {T.Kind}", T.Kind, () =>
            this.Latest<T>(guild).Map(stored => stored.Document).IfNone(T.Empty)
        );

    public IO<Write<R>> Update<T, R>(
        GuildId guild,
        ModeratorId by,
        DateTimeOffset at,
        Func<T, Fin<(T Document, R Result)>> change
    )
        where T : class, ISettingsDocument<T> =>
        this.WritesFail.Match(
            error =>
                IO.lift(() =>
                    {
                        journal.Add($"settings.write {T.Kind}");
                        return unit;
                    })
                    .Bind(_ => IO.fail<Write<R>>(error)),
            () => this.Write(guild, by, at, change)
        );

    public IO<SettingsHistory<T>> History<T>(GuildId guild, int limit)
        where T : class, ISettingsDocument<T> =>
        this.Call($"settings.history {T.Kind}", T.Kind, () =>
        {
            var versions = this.VersionsOf(guild, T.Kind);
            return new SettingsHistory<T>(
                versions
                    .Rev()
                    .Take(limit)
                    .Map(stored => new SettingsVersion<T>(
                        stored.Version,
                        (T)stored.Document,
                        stored.Provenance
                    ))
                    .ToSeq(),
                versions.Count
            );
        });

    private IO<Write<R>> Write<T, R>(
        GuildId guild,
        ModeratorId by,
        DateTimeOffset at,
        Func<T, Fin<(T Document, R Result)>> change
    )
        where T : class, ISettingsDocument<T> =>
        this.Call($"settings.write {T.Kind}", T.Kind, () =>
                DocumentWrite
                    .Plan(this.Latest<T>(guild), change)
                    .Map(plan =>
                        plan switch
                        {
                            WritePlan<T, R>.Insert(var version, var document, var result) =>
                                this.Store(
                                    guild,
                                    version,
                                    document,
                                    new Provenance.SetBy(by, at),
                                    result
                                ),
                            _ => new Write<R>.Unchanged(),
                        }
                    )
            )
            .Bind(result => result.Match(IO.pure, IO.fail<Write<R>>));

    /// <summary>Seeds a document as one more version, by a test moderator.</summary>
    public FakeSettings Has<T>(GuildId guild, T document)
        where T : class, ISettingsDocument<T> =>
        this.Has(
            guild,
            document,
            new Provenance.SetBy(new ModeratorId(1), DateTimeOffset.UnixEpoch)
        );

    /// <summary>Seeds a document as one more version, made by <paramref name="provenance" />.</summary>
    public FakeSettings Has<T>(GuildId guild, T document, Provenance provenance)
        where T : class, ISettingsDocument<T>
    {
        var next = this.VersionsOf(guild, T.Kind).Count + 1;
        this.Store(guild, next, document, provenance, unit);
        return this;
    }

    /// <summary>The next <paramref name="times" /> calls for this kind fail with <paramref name="error" />.</summary>
    public FakeSettings Fails<T>(Error error, int times = int.MaxValue)
        where T : class, ISettingsDocument<T>
    {
        this._failures.Swap(failures => failures.Add((Some(T.Kind), error, times)));
        return this;
    }

    /// <summary>The next <paramref name="times" /> calls of any kind fail with <paramref name="error" />.</summary>
    public FakeSettings Fails(Error error, int times = int.MaxValue)
    {
        this._failures.Swap(failures => failures.Add((None, error, times)));
        return this;
    }

    /// <summary>What was stored for the document, oldest first.</summary>
    public Seq<SettingsVersion<T>> Versions<T>(GuildId guild)
        where T : class, ISettingsDocument<T> =>
        this.VersionsOf(guild, T.Kind)
            .Map(stored => new SettingsVersion<T>(
                stored.Version,
                (T)stored.Document,
                stored.Provenance
            ));

    private Option<StoredDocument<T>> Latest<T>(GuildId guild)
        where T : class, ISettingsDocument<T> =>
        this.VersionsOf(guild, T.Kind)
            .Last.Map(stored => new StoredDocument<T>(stored.Version, (T)stored.Document));

    private Seq<StoredVersion> VersionsOf(GuildId guild, SettingsDocument kind) =>
        this._documents.Value.Find((guild, kind)).IfNone(Seq<StoredVersion>());

    private Write<R> Store<T, R>(
        GuildId guild,
        int version,
        T document,
        Provenance provenance,
        R result
    )
        where T : class, ISettingsDocument<T>
    {
        this._documents.Swap(documents =>
            documents.AddOrUpdate(
                (guild, T.Kind),
                this.VersionsOf(guild, T.Kind).Add(new StoredVersion(version, document, provenance))
            )
        );
        return new Write<R>.Saved(result);
    }

    private IO<A> Call<A>(string entry, SettingsDocument kind, Func<A> answer) =>
        IO.lift<Fin<A>>(() =>
            {
                journal.Add(entry);
                return this.TakeFailure(kind).Match(Fin.Fail<A>, () => Fin.Succ(answer()));
            })
            .Bind(result => result.Match(IO.pure, IO.fail<A>));

    /// <summary>Takes one use of the first failure that applies to <paramref name="kind" />.</summary>
    private Option<Error> TakeFailure(SettingsDocument kind)
    {
        var taken = Option<Error>.None;
        this._failures.Swap(failures =>
        {
            taken = None;
            var index = failures
                .Select((failure, at) => (failure, at))
                .Where(pair => pair.failure.Kind.Match(k => k == kind, () => true))
                .Select(pair => pair.at)
                .DefaultIfEmpty(-1)
                .First();
            if (index < 0)
                return failures;
            taken = failures[index].Error;
            return toSeq(
                failures
                    .Select(
                        (failure, at) =>
                            at == index
                                ? failure with
                                {
                                    Remaining = failure.Remaining - 1,
                                }
                                : failure
                    )
                    .Where(failure => failure.Remaining > 0)
            );
        });
        return taken;
    }

    private sealed record StoredVersion(int Version, object Document, Provenance Provenance);
}
