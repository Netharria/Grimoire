// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using Grimoire.Features.CustomCommands;
using Grimoire.Functional.Effects;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using NSubstitute;
using ZiggyCreatures.Caching.Fusion;

namespace Grimoire.UnitTests.Features.CustomCommands;

/// <summary>The live catalog over an in-memory FusionCache and the fake database.</summary>
public sealed class LiveCommandCatalogTests : IDisposable
{
    private static readonly GuildId _guild = CustomCommandFixture.Guild;

    private readonly FusionCache _cache = new(
        new FusionCacheOptions { CacheName = CommandCatalogCache.Name }
    );
    private readonly LiveCommandCatalogIO _catalog;
    private readonly TestEnv _env = new();
    private readonly Atom<string> _content = Atom("one");

    public LiveCommandCatalogTests()
    {
        var caches = Substitute.For<IFusionCacheProvider>();
        caches.GetCache(CommandCatalogCache.Name).Returns(this._cache);
        this._catalog = new LiveCommandCatalogIO(this._env.Database, this._env.Telemetry, caches);
        this._env.Database.Returns(CustomCommandSql.CurrentName, _ => Seq(this.Row()));
    }

    public void Dispose() => this._cache.Dispose();

    private int Loads =>
        this._env.Database.Calls.Count(sql => sql.Name == CustomCommandSql.CurrentName);

    private CustomCommandSql.CommandRow Row() =>
        new()
        {
            Name = CustomCommandFixture.Name("hello"),
            Content = CustomCommandContent
                .Create(this._content.Value, ContentLimit.Plain)
                .ShouldSucceed(),
            CreatedAt = CustomCommandFixture.Created,
        };

    private async Task<string> Content()
    {
        using var linked = LinkedEnvIO.To(TestContext.Current.CancellationToken);
        var catalog = await this._catalog.Get(_guild).RunAsync(linked.Env);
        return catalog.Find(CustomCommandFixture.Name("hello")).ShouldBeSome().Content.Value;
    }

    private async Task Forget()
    {
        using var linked = LinkedEnvIO.To(TestContext.Current.CancellationToken);
        await this._catalog.Forget(_guild).RunAsync(linked.Env);
    }

    [Fact]
    public async Task A_catalog_is_read_once_and_then_cached()
    {
        (await this.Content()).ShouldBe("one");
        this._content.Swap(_ => "two");

        (await this.Content()).ShouldBe("one");
        this.Loads.ShouldBe(1);
    }

    [Fact]
    public async Task Forget_drops_the_cached_catalog()
    {
        await this.Content();
        this._content.Swap(_ => "two");

        await this.Forget();

        (await this.Content()).ShouldBe("two");
        this.Loads.ShouldBe(2);
    }

    [Fact]
    public async Task A_load_overtaken_by_a_write_is_read_again()
    {
        var forgotten = false;
        this._env.Database.Returns(CustomCommandSql.CurrentName, _ =>
        {
            if (!forgotten)
            {
                forgotten = true;
                this._catalog.Forget(_guild).Run();
            }

            return Seq(this.Row());
        });

        await this.Content();

        this.Loads.ShouldBe(2);
    }

    [Fact]
    public async Task Writes_that_keep_overtaking_it_stop_after_the_last_attempt()
    {
        this._env.Database.Returns(CustomCommandSql.CurrentName, _ =>
        {
            this._catalog.Forget(_guild).Run();
            return Seq(this.Row());
        });

        await this.Content();

        this.Loads.ShouldBe(LiveCommandCatalogIO.ReadAttempts);
    }

    [Fact]
    public void Each_server_has_its_own_key() =>
        CommandCatalogCache.Key(new GuildId(10)).ShouldBe("CustomCommands_10");
}
