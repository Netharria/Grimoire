// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.IntegrationTests.FakeDiscord;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>
///     The one <c>MessageCreated</c> handler through the real host: an ordinary message reaches every step, and a
///     message in a locked thread is logged and deleted and reaches no other. Each step's own behaviour is in its
///     feature's tests.
/// </summary>
[Collection(TestCollections.Shared)]
public sealed class MessagePipelineTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
        await this._bot.ConfigureMessageLogAsync();
        await this._bot.SetModuleAsync(Module.Leveling, true);
        await this._bot.SetModuleAsync(Module.Commands, true);
        await this._bot.RunSlashCommandAndWaitAsync("commands", Guild.Admin,
            SlashOption.Subcommand("learn", SlashOption.String("name", "hello"),
                SlashOption.String("content", "Hello there!")));
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    [Fact]
    public async Task AnOrdinaryMessage_IsLogged_EarnsXp_AndRunsACustomCommand()
    {
        var messageId = this._bot.SendMessage(Guild.User1, Guild.General, "!hello");

        (await this._bot.Rest.WaitForRequestAsync(IsPostIn(Guild.General))).Json!["content"]!
            .GetValue<string>().ShouldBe("Hello there!");
        (await GrimoireTestBot.EventuallyAsync(() => EarnedAsync(), earned => earned > 0)).ShouldBe(1);
        (await IsSavedAsync(messageId)).ShouldBeTrue();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>
    ///     The message is saved before the lock's delete is sent, so the delete log always finds it; the custom command
    ///     isn't answered and no XP is earned.
    /// </summary>
    [Fact]
    public async Task ACustomCommandInALockedThread_IsSavedThenDeleted_AndEarnsNothing()
    {
        var thread = Guild.PublicThread;
        await this._bot.LockThreadAsync(thread, TimeSpan.FromMinutes(2));

        var messageId = this._bot.SendMessage(Guild.User1, thread, "!hello");

        await this._bot.Rest.WaitForRequestAsync(request => request.Method == HttpMethod.Delete
                                                            && request.Path ==
                                                            $"channels/{thread.Id}/messages/{FakeUser.Snowflake(messageId)}");
        (await IsSavedAsync(messageId)).ShouldBeTrue("the log's step runs before the delete");
        (await this._bot.SentAfterSettlingAsync(IsPostIn(thread))).ShouldBeFalse();
        (await EarnedAsync()).ShouldBe(0);
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    private Func<RecordedRequest, bool> IsPostIn(FakeChannel channel)
        => request => request.Method == HttpMethod.Post && request.Path == $"channels/{channel.Id}/messages";

    private async Task<bool> IsSavedAsync(ulong messageId)
    {
        await using var dbContext = database.CreateDbContext();
        return await dbContext.Messages.AnyAsync(message => message.Id == new MessageId(messageId), Token);
    }

    private async Task<int> EarnedAsync()
    {
        await using var dbContext = database.CreateDbContext();
        return await dbContext.XpHistory.OfType<EarnedXp>()
            .CountAsync(xp => xp.UserId == new UserId(Guild.User1.Id), Token);
    }
}
