// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json.Nodes;
using Grimoire.Settings.Enums;
using Grimoire.IntegrationTests.FakeDiscord;

namespace Grimoire.IntegrationTests.Moderation;

/// <summary>
///     <c>/Pardon</c>, <c>/Forget</c> and <c>/Reason</c>, cases SIN-20 to SIN-43 in <c>docs/testing/03-sins.md</c>.
///     These find a sin through the user's newest username, so each test seeds one. SIN-23's other guild is stood in
///     for by a sin with another guild id.
/// </summary>
[Collection("Test collection")]
public sealed class SinAdminTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private const string NotFound = "Could not find a sin with that ID.";

    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private GuildId GuildId => new(this.Guild.Id);

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    // ── /Pardon ───────────────────────────────────────────────────────────────

    /// <summary>SIN-20.</summary>
    [Fact]
    public async Task Pardon_RecordsIt_RepliesAndLogs()
    {
        var sin = await this.SeedWarnAsync(this.Guild.User1);

        var reply = await this.PardonAsync(sin.Id, "forgiven");

        reply.Embed!["author"]!["name"]!.GetValue<string>().ShouldBe("Pardoned");
        reply.Description.ShouldBe($"**ID:** {sin.Id} **User:** user1");
        await using var dbContext = database.CreateDbContext();
        var pardon = await dbContext.Pardons.SingleAsync(TestContext.Current.CancellationToken);
        pardon.SinId.ShouldBe(sin.Id);
        pardon.ModeratorId.ShouldBe(new ModeratorId(this.Guild.Moderator.Id));
        (await dbContext.PardonReasonHistory.SingleAsync(TestContext.Current.CancellationToken)).Reason.Value.ShouldBe("forgiven");
        var logged = await this._bot.WaitForModLogEmbedAsync(e => e["author"]?["name"]?.GetValue<string>() == "Pardon");
        Fields(logged).ShouldBe([("User", "user1"), ("Sin Id", sin.Id.ToString()), ("Moderator", this.Guild.Moderator.MemberMention), ("Reason", "forgiven")]);
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>SIN-21: a pardon always says why, so Discord requires the option.</summary>
    [Fact]
    public void Pardon_RequiresAReason()
        => this._bot.Rest.RegisteredCommands["pardon"]["options"]!.AsArray()
            .Single(option => option!["name"]!.GetValue<string>() == "reason")!["required"]!.GetValue<bool>().ShouldBeTrue();

    /// <summary>Discord's length limit accepts spaces, which a reason can't be made from.</summary>
    [Fact]
    public async Task Pardon_WithABlankReason_IsRefused()
    {
        var sin = await this.SeedWarnAsync(this.Guild.User1);

        (await this.PardonAsync(sin.Id, "   ")).Description.ShouldBe("The reason can't be empty.");
        await using var dbContext = database.CreateDbContext();
        (await dbContext.Pardons.AnyAsync(TestContext.Current.CancellationToken)).ShouldBeFalse();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>SIN-22 and SIN-23: an unknown id, or one from another guild.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pardon_OfASinNotInThisGuild_IsNotFound(bool otherGuild)
    {
        var id = otherGuild
            ? (await this.SeedWarnAsync(this.Guild.User1, new GuildId(1_100_000_000_000_000_999))).Id
            : new SinId(999_999);

        (await this.PardonAsync(id, "x")).Description.ShouldBe(NotFound);
        await using var dbContext = database.CreateDbContext();
        (await dbContext.Pardons.AnyAsync(TestContext.Current.CancellationToken)).ShouldBeFalse();
    }

    /// <summary>SIN-24.</summary>
    [Fact]
    public async Task Pardon_ForAUserWithNoUsernameHistory_StillPardons()
    {
        var stranger = new FakeUser(1_100_000_000_000_000_095, "stranger");
        var sin = await this.SeedWarnAsync(stranger, withUsername: false);

        (await this.PardonAsync(sin.Id, "x")).Description.ShouldBe($"**ID:** {sin.Id} **User:** {stranger.Mention}");
    }

    /// <summary>
    ///     SIN-25: a second pardon corrects the wording (Q8). The sin keeps one pardon, with its first moderator and
    ///     date, and gains a second reason.
    /// </summary>
    [Fact]
    public async Task Pardon_Twice_KeepsThePardonAndAddsAReason()
    {
        var sin = await this.SeedWarnAsync(this.Guild.User1);

        await this.PardonAsync(sin.Id, "first");
        // Mark the first pardon as the admin's, an hour ago, so the second (by the moderator, now) can't hide a change.
        var firstAt = DateTimeOffset.UtcNow.AddHours(-1).AddTicks(-(DateTimeOffset.UtcNow.UtcTicks % TimeSpan.TicksPerMicrosecond));
        await using (var first = database.CreateDbContext())
            await first.Pardons.Where(p => p.SinId == sin.Id)
                .ExecuteUpdateAsync(p => p.SetProperty(x => x.ModeratorId, new ModeratorId(this.Guild.Admin.Id))
                    .SetProperty(x => x.SetAt, firstAt), TestContext.Current.CancellationToken);

        await this.PardonAsync(sin.Id, "second");

        await using var dbContext = database.CreateDbContext();
        var pardon = await dbContext.Pardons.SingleAsync(TestContext.Current.CancellationToken);
        pardon.ModeratorId.ShouldBe(new ModeratorId(this.Guild.Admin.Id));
        pardon.SetAt.ShouldBe(firstAt, TimeSpan.FromMilliseconds(1));
        (await dbContext.PardonReasonHistory.OrderBy(r => r.SetAt).Select(r => r.Reason.Value)
            .ToListAsync(TestContext.Current.CancellationToken)).ShouldBe(["first", "second"]);
    }

    /// <summary>
    ///     Two first pardons of one sin at once both land (spec 2.3, section 2.3): the statement inserts the pardon only
    ///     if it is missing, so one wins and neither fails on the key.
    /// </summary>
    [Fact]
    public async Task TwoFirstPardonsAtOnce_LeaveOnePardonAndTwoReasons()
    {
        var sin = await this.SeedWarnAsync(this.Guild.User1);
        var now = DateTimeOffset.UtcNow;
        var rows = new[] { ("one", this.Guild.Moderator.Id, now), ("two", this.Guild.Admin.Id, now.AddMilliseconds(1)) }
            .Select(row => PardonReasonHistory.Create(sin.Id, ModerationReason.Create(row.Item1).ShouldSucceed(),
                new ModeratorId(row.Item2), row.Item3));

        await Task.WhenAll(rows.Select(async row =>
        {
            await using var dbContext = database.CreateDbContext();
            await dbContext.Database.ExecuteSqlAsync(Grimoire.Features.Moderation.SinAdmin.Commands.PardonSin.PardonStatement(row), TestContext.Current.CancellationToken);
        }));

        await using var read = database.CreateDbContext();
        (await read.Pardons.CountAsync(TestContext.Current.CancellationToken)).ShouldBe(1);
        (await read.PardonReasonHistory.CountAsync(TestContext.Current.CancellationToken)).ShouldBe(2);
    }

    /// <summary>SIN-26: an id that isn't a positive number is rejected before anything happens.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Pardon_WithAnInvalidId_IsRejected(long sinId)
    {
        var reply = await this._bot.RunSlashCommandAndWaitAsync("pardon", this.Guild.Moderator,
            SlashOption.Integer("sin_id", sinId), SlashOption.String("reason", "x"));

        reply.Embed!["author"]?["name"]?.GetValue<string>().ShouldNotBe("Pardoned");
        await using var dbContext = database.CreateDbContext();
        (await dbContext.Pardons.AnyAsync(TestContext.Current.CancellationToken)).ShouldBeFalse();
    }

    /// <summary>SIN-27 and SIN-28: each command needs Manage Messages and the Moderation module.</summary>
    [Theory]
    [InlineData("pardon", "permission")]
    [InlineData("forget", "permission")]
    [InlineData("reason", "permission")]
    [InlineData("pardon", "module")]
    [InlineData("forget", "module")]
    [InlineData("reason", "module")]
    public async Task SinCommands_NeedManageMessagesAndTheModule(string command, string missing)
    {
        var sin = await this.SeedWarnAsync(this.Guild.User1);
        if (missing == "module")
            await this._bot.SetModuleAsync(Module.Moderation, false);
        SlashOption[] options = command == "forget"
            ? [SlashOption.Integer("sin_id", sin.Id.Value)]
            : [SlashOption.Integer("sin_id", sin.Id.Value), SlashOption.String("reason", "x")];

        var reply = await this._bot.RunSlashCommandAndWaitAsync(command, missing == "module" ? this.Guild.Moderator : this.Guild.User1, options);

        reply.Description.ShouldBe(missing == "module"
            ? "This module is disabled in this server."
            : "You do not have the required permissions to use this command.");
        await using var dbContext = database.CreateDbContext();
        (await dbContext.Sins.CountAsync(TestContext.Current.CancellationToken)).ShouldBe(1);
        (await dbContext.Pardons.AnyAsync(TestContext.Current.CancellationToken)).ShouldBeFalse();
    }

    /// <summary>SIN-43: Discord's client enforces the reason length.</summary>
    [Theory]
    [InlineData("pardon")]
    [InlineData("reason")]
    public void Reasons_AreRegisteredWithAThousandCharacterLimit(string command)
        => this._bot.Rest.RegisteredCommands[command]["options"]!.AsArray()
            .Single(option => option!["name"]!.GetValue<string>() == "reason")!["max_length"]!.GetValue<int>().ShouldBe(1000);

    /// <summary>
    ///     M-2: sin ids register as integers with a minimum of 1. Discord documents min_value for numbers only, so on a
    ///     string option it could refuse the whole registration.
    /// </summary>
    [Theory]
    [InlineData("pardon")]
    [InlineData("reason")]
    [InlineData("forget")]
    [InlineData("publish")]
    public void SinIds_AreRegisteredAsIntegersFromOne(string command)
    {
        static IEnumerable<JsonNode> SinIdOptions(JsonNode node)
            => node["options"]?.AsArray().OfType<JsonNode>()
                   .SelectMany(option => option["name"]!.GetValue<string>() == "sin_id" ? [option] : SinIdOptions(option))
               ?? [];

        var sinIds = SinIdOptions(this._bot.Rest.RegisteredCommands[command]).ToList();
        sinIds.ShouldNotBeEmpty();
        sinIds.ShouldAllBe(option => option["type"]!.GetValue<int>() == 4 && option["min_value"]!.GetValue<long>() == 1);
    }

    // ── /Forget ───────────────────────────────────────────────────────────────

    /// <summary>SIN-30 and SIN-32: the sin goes, with its reasons and pardons, and the mod log is told.</summary>
    [Fact]
    public async Task Forget_DeletesTheSinWithItsReasonsAndPardons()
    {
        var sin = await this.SeedWarnAsync(this.Guild.User1);
        await this.PardonAsync(sin.Id, "forgiven");
        await this._bot.RunSlashCommandAndWaitAsync("reason", this.Guild.Moderator,
            SlashOption.Integer("sin_id", sin.Id.Value), SlashOption.String("reason", "changed"));

        var reply = await this._bot.RunSlashCommandAndWaitAsync("forget", this.Guild.Moderator, SlashOption.Integer("sin_id", sin.Id.Value));

        reply.Embed!["author"]!["name"]!.GetValue<string>().ShouldBe("Forgot");
        reply.Description.ShouldBe($"**ID:** {sin.Id} **User:** user1");
        await using var dbContext = database.CreateDbContext();
        (await dbContext.Sins.AnyAsync(TestContext.Current.CancellationToken)).ShouldBeFalse();
        (await dbContext.Pardons.AnyAsync(TestContext.Current.CancellationToken)).ShouldBeFalse();
        (await dbContext.SinReasonHistory.AnyAsync(TestContext.Current.CancellationToken)).ShouldBeFalse();
        var logged = await this._bot.WaitForModLogEmbedAsync(e =>
            e["author"]?["name"]?.GetValue<string>()?.EndsWith("has been commanded to forget.", StringComparison.Ordinal) == true);
        Fields(logged).ShouldBe([("User", "user1"), ("Sin Id", sin.Id.ToString()), ("Moderator", this.Guild.Moderator.MemberMention)]);
    }

    /// <summary>
    ///     M-3: with no username stored, the user is shown by mention. An empty name made the mod log fail, though it
    ///     is the only trace the sin ever existed.
    /// </summary>
    [Fact]
    public async Task Forget_ForAUserWithNoUsernameHistory_ShowsTheMention_AndLogsIt()
    {
        var stranger = new FakeUser(1_100_000_000_000_000_096, "stranger");
        var sin = await this.SeedWarnAsync(stranger, withUsername: false);

        var reply = await this._bot.RunSlashCommandAndWaitAsync("forget", this.Guild.Moderator, SlashOption.Integer("sin_id", sin.Id.Value));

        reply.Description.ShouldBe($"**ID:** {sin.Id} **User:** {stranger.Mention}");
        var logged = await this._bot.WaitForModLogEmbedAsync(e =>
            e["author"]?["name"]?.GetValue<string>()?.EndsWith("has been commanded to forget.", StringComparison.Ordinal) == true);
        Fields(logged)[0].ShouldBe(("User", stranger.Mention));
    }

    /// <summary>SIN-31.</summary>
    [Fact]
    public async Task Forget_OfAnUnknownSin_IsNotFound()
        => (await this._bot.RunSlashCommandAndWaitAsync("forget", this.Guild.Moderator, SlashOption.Integer("sin_id", 999999)))
            .Description.ShouldBe(NotFound);

    // ── /Reason ───────────────────────────────────────────────────────────────

    /// <summary>SIN-40: a new reason is recorded, shown, and is what /SinLog uses from then on.</summary>
    [Fact]
    public async Task Reason_RecordsTheNewReason_RepliesAndLogs()
    {
        var sin = await this.SeedWarnAsync(this.Guild.User1);

        var reply = await this._bot.RunSlashCommandAndWaitAsync("reason", this.Guild.Moderator,
            SlashOption.Integer("sin_id", sin.Id.Value), SlashOption.String("reason", "updated"));

        reply.Embed!["author"]!["name"]!.GetValue<string>().ShouldBe("Reason Updated");
        Fields(reply.Embed!).ShouldBe([("Id", sin.Id.ToString()), ("User", "user1"), ("Reason", "updated")]);
        await using var dbContext = database.CreateDbContext();
        var history = await dbContext.SinReasonHistory.SingleAsync(TestContext.Current.CancellationToken);
        history.Reason.Value.ShouldBe("updated");
        history.Actor.ShouldBe(new ModerationActor.Moderator(new ModeratorId(this.Guild.Moderator.Id)));
        await this._bot.WaitForModLogEmbedAsync(e => e["description"]?.GetValue<string>()
            == $"{this.Guild.Moderator.MemberMention} updated reason to updated for **ID:** {sin.Id} **User:** user1");
        (await this._bot.RunSlashCommandAndWaitAsync("sin_log", this.Guild.Moderator,
                SlashOption.Integer("type", 4), SlashOption.User("user", this.Guild.User1)))
            .Description.ShouldNotBeNull().ShouldContain("Reason: updated");
    }

    /// <summary>SIN-41.</summary>
    [Fact]
    public async Task Reason_ForAnUnknownSin_IsNotFound()
        => (await this._bot.RunSlashCommandAndWaitAsync("reason", this.Guild.Moderator,
                SlashOption.Integer("sin_id", 999999), SlashOption.String("reason", "x")))
            .Description.ShouldBe(NotFound);

    /// <summary>SIN-42.</summary>
    [Fact]
    public async Task Reason_ForAUserWithNoUsernameHistory_StillUpdates()
    {
        var sin = await this.SeedWarnAsync(new FakeUser(1_100_000_000_000_000_095, "stranger"), withUsername: false);

        (await this._bot.RunSlashCommandAndWaitAsync("reason", this.Guild.Moderator,
                SlashOption.Integer("sin_id", sin.Id.Value), SlashOption.String("reason", "x")))
            .Description.ShouldNotBe(NotFound);
    }

    private Task<FakeReply> PardonAsync(SinId sinId, string reason)
        => this._bot.RunSlashCommandAndWaitAsync("pardon", this.Guild.Moderator,
            SlashOption.Integer("sin_id", sinId.Value), SlashOption.String("reason", reason));

    /// <summary>Seeds a warn and, unless told not to, a username newer than the startup sync's.</summary>
    /// <summary>M-7: a blank reason is refused. It used to reach an UnreachableException.</summary>
    [Fact]
    public async Task Reason_WithABlankReason_IsRefused()
    {
        var sin = await this.SeedWarnAsync(this.Guild.User1);

        var reply = await this._bot.RunSlashCommandAndWaitAsync("reason", this.Guild.Moderator,
            SlashOption.Integer("sin_id", sin.Id.Value), SlashOption.String("reason", "   "));

        reply.Description.ShouldBe("The reason can't be empty.");
        await using var dbContext = database.CreateDbContext();
        (await dbContext.SinReasonHistory.AnyAsync(TestContext.Current.CancellationToken)).ShouldBeFalse();
    }

    private async Task<Sin> SeedWarnAsync(FakeUser user, GuildId? guildId = null, bool withUsername = true)
    {
        var sin = SinRows.Warn(new ModerationActor.Moderator(new ModeratorId(this.Guild.Admin.Id)), new UserId(user.Id),
            guildId ?? this.GuildId, DateTimeOffset.UtcNow.AddMinutes(-10));
        await using var seed = database.CreateDbContext();
        seed.Sins.Add(sin);
        if (withUsername)
            seed.UsernameHistory.Add(new UsernameHistory
            {
                UserId = new UserId(user.Id),
                Username = Username.Create(user.Username),
                Timestamp = DateTimeOffset.UtcNow.AddMinutes(1)
            });
        await seed.SaveChangesAsync(TestContext.Current.CancellationToken);
        return sin;
    }

    private static (string, string)[] Fields(JsonNode embed)
        => [.. embed["fields"]!.AsArray().Select(field => (field!["name"]!.GetValue<string>(), field["value"]!.GetValue<string>()))];
}
