// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json.Nodes;
using Grimoire.Features.Logging.UserLogging;
using Grimoire.IntegrationTests.FakeDiscord;

namespace Grimoire.IntegrationTests.Moderation;

/// <summary>
///     <c>/Pardon</c>, <c>/Forget</c> and <c>/Reason</c>. These find a sin through the user's newest username, so each
///     test seeds one. Another guild is stood in for by a sin with another guild id.
/// </summary>
[Collection(TestCollections.Moderation)]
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

    [Fact]
    public async Task Pardon_RecordsIt_RepliesAndLogs()
    {
        var sin = await this.SeedWarnAsync(this.Guild.User1);

        var reply = await this.PardonAsync(sin.Id, "forgiven");

        reply.Embed!["author"]!["name"]!.GetValue<string>().ShouldBe("Pardoned");
        Fields(reply.Embed!)
            .ShouldBe([
                ("User", this.Guild.User1.Mention),
                ("Sin Id", $"**{sin.Id}**"),
                ("Moderator", this.Guild.Moderator.Mention),
                ("Reason", "forgiven"),
            ]);
        var pardon = (
            await database.Rows.Query<ModerationRows.StoredPardon>(ModerationRows.Pardons)
        ).ShouldHaveSingleItem();
        new SinId(pardon.SinId).ShouldBe(sin.Id);
        pardon.Moderator.ShouldBe(new ModeratorId(this.Guild.Moderator.Id));
        (await database.Rows.Query<ModerationRows.StoredReason>(ModerationRows.PardonReasons))
            .ShouldHaveSingleItem()
            .Reason.ShouldBe("forgiven");
        var logged = await this._bot.WaitForModLogEmbedAsync(e =>
            e["author"]?["name"]?.GetValue<string>() == "Pardoned"
        );
        Fields(logged).ShouldBe(Fields(reply.Embed!));
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>Discord requires the reason option.</summary>
    [Fact]
    public void Pardon_RequiresAReason() =>
        this._bot.Rest.RegisteredCommands["pardon"]["options"]!
            .AsArray()
            .Single(option => option!["name"]!.GetValue<string>() == "reason")!["required"]!
            .GetValue<bool>()
            .ShouldBeTrue();

    /// <summary>A reason of only spaces, which Discord's length limit accepts, is refused.</summary>
    [Fact]
    public async Task Pardon_WithABlankReason_IsRefused()
    {
        var sin = await this.SeedWarnAsync(this.Guild.User1);

        (await this.PardonAsync(sin.Id, "   ")).Description.ShouldBe("The reason can't be empty.");
        (await database.Rows.CountsAsync()).Pardons.ShouldBe(0);
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>An unknown id, or one from another guild.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pardon_OfASinNotInThisGuild_IsNotFound(bool otherGuild)
    {
        var id = otherGuild
            ? (
                await this.SeedWarnAsync(this.Guild.User1, new GuildId(1_100_000_000_000_000_999))
            ).Id
            : new SinId(999_999);

        (await this.PardonAsync(id, "x")).Description.ShouldBe(NotFound);
        (await database.Rows.CountsAsync()).Pardons.ShouldBe(0);
    }

    [Fact]
    public async Task Pardon_ForAUserWithNoUsernameHistory_StillPardons()
    {
        var stranger = new FakeUser(1_100_000_000_000_000_095, "stranger");
        var sin = await this.SeedWarnAsync(stranger, withUsername: false);

        Fields((await this.PardonAsync(sin.Id, "x")).Embed!)[0]
            .ShouldBe(("User", stranger.Mention));
    }

    /// <summary>
    ///     A second pardon corrects the wording. The sin keeps one pardon, with its first moderator and
    ///     date, and gains a second reason.
    /// </summary>
    [Fact]
    public async Task Pardon_Twice_KeepsThePardonAndAddsAReason()
    {
        var sin = await this.SeedWarnAsync(this.Guild.User1);

        await this.PardonAsync(sin.Id, "first");
        var firstAt = StoredTime.Of(DateTimeOffset.UtcNow.AddHours(-1));
        await database.Rows.Execute(
            ModerationRows.SetFirstPardon(sin.Id, new ModeratorId(this.Guild.Admin.Id), firstAt)
        );

        await this.PardonAsync(sin.Id, "second");

        var pardon = (
            await database.Rows.Query<ModerationRows.StoredPardon>(ModerationRows.Pardons)
        ).ShouldHaveSingleItem();
        pardon.Moderator.ShouldBe(new ModeratorId(this.Guild.Admin.Id));
        pardon.SetAt.ShouldBe(firstAt, TimeSpan.FromMilliseconds(1));
        (await database.Rows.Query<ModerationRows.StoredReason>(ModerationRows.PardonReasons))
            .Map(reason => reason.Reason)
            .ShouldBe(["first", "second"]);
    }

    /// <summary>An id that isn't a positive number is rejected before anything happens.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Pardon_WithAnInvalidId_IsRejected(long sinId)
    {
        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "pardon",
            this.Guild.Moderator,
            SlashOption.Integer("sin_id", sinId),
            SlashOption.String("reason", "x")
        );

        reply.Embed!["author"]?["name"]?.GetValue<string>().ShouldNotBe("Pardoned");
        (await database.Rows.CountsAsync()).Pardons.ShouldBe(0);
    }

    /// <summary>Each command needs Manage Messages and the Moderation module.</summary>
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
        SlashOption[] options =
            command == "forget"
                ? [SlashOption.Integer("sin_id", sin.Id.Value)]
                : [SlashOption.Integer("sin_id", sin.Id.Value), SlashOption.String("reason", "x")];

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            command,
            missing == "module" ? this.Guild.Moderator : this.Guild.User1,
            options
        );

        reply.Description.ShouldBe(
            missing == "module"
                ? "This module is disabled in this server."
                : "You do not have the required permissions to use this command."
        );
        var counts = await database.Rows.CountsAsync();
        (counts.Sins, counts.Pardons).ShouldBe((1, 0));
    }

    /// <summary>Discord's client enforces the reason length.</summary>
    [Theory]
    [InlineData("pardon")]
    [InlineData("reason")]
    public void Reasons_AreRegisteredWithAThousandCharacterLimit(string command) =>
        this._bot.Rest.RegisteredCommands[command]["options"]!
            .AsArray()
            .Single(option => option!["name"]!.GetValue<string>() == "reason")!["max_length"]!
            .GetValue<int>()
            .ShouldBe(1000);

    /// <summary>
    ///     Sin ids register as integers with a minimum of 1.
    /// </summary>
    [Theory]
    [InlineData("pardon")]
    [InlineData("reason")]
    [InlineData("forget")]
    [InlineData("publish")]
    public void SinIds_AreRegisteredAsIntegersFromOne(string command)
    {
        static IEnumerable<JsonNode> SinIdOptions(JsonNode node) =>
            node["options"]
                ?.AsArray()
                .OfType<JsonNode>()
                .SelectMany(option =>
                    option["name"]!.GetValue<string>() == "sin_id" ? [option] : SinIdOptions(option)
                )
            ?? [];

        var sinIds = SinIdOptions(this._bot.Rest.RegisteredCommands[command]).ToList();
        sinIds.ShouldNotBeEmpty();
        sinIds.ShouldAllBe(option =>
            option["type"]!.GetValue<int>() == 4 && option["min_value"]!.GetValue<long>() == 1
        );
    }

    /// <summary>The sin goes, with its reasons and pardons, and the mod log is told.</summary>
    [Fact]
    public async Task Forget_DeletesTheSinWithItsReasonsAndPardons()
    {
        var sin = await this.SeedWarnAsync(this.Guild.User1);
        await this.PardonAsync(sin.Id, "forgiven");
        await this._bot.RunSlashCommandAndWaitAsync(
            "reason",
            this.Guild.Moderator,
            SlashOption.Integer("sin_id", sin.Id.Value),
            SlashOption.String("reason", "changed")
        );

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "forget",
            this.Guild.Moderator,
            SlashOption.Integer("sin_id", sin.Id.Value)
        );

        reply.Embed!["author"]!["name"]!.GetValue<string>().ShouldBe("Sin forgotten");
        Fields(reply.Embed!)
            .ShouldBe([
                ("User", this.Guild.User1.Mention),
                ("Sin Id", $"**{sin.Id}**"),
                ("Moderator", this.Guild.Moderator.Mention),
            ]);
        var counts = await database.Rows.CountsAsync();
        (counts.Sins, counts.Pardons, counts.SinReasons).ShouldBe((0, 0, 0));
        var logged = await this._bot.WaitForModLogEmbedAsync(e =>
            e["author"]?["name"]?.GetValue<string>() == "Sin forgotten"
        );
        Fields(logged).ShouldBe(Fields(reply.Embed!));
    }

    /// <summary>
    ///     With no username stored, the user is shown by mention, and the mod log is still posted.
    /// </summary>
    [Fact]
    public async Task Forget_ForAUserWithNoUsernameHistory_ShowsTheMention_AndLogsIt()
    {
        var stranger = new FakeUser(1_100_000_000_000_000_096, "stranger");
        var sin = await this.SeedWarnAsync(stranger, withUsername: false);

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "forget",
            this.Guild.Moderator,
            SlashOption.Integer("sin_id", sin.Id.Value)
        );

        Fields(reply.Embed!)[0].ShouldBe(("User", stranger.Mention));
        var logged = await this._bot.WaitForModLogEmbedAsync(e =>
            e["author"]?["name"]?.GetValue<string>() == "Sin forgotten"
        );
        Fields(logged)[0].ShouldBe(("User", stranger.Mention));
    }

    [Fact]
    public async Task Forget_OfAnUnknownSin_IsNotFound() =>
        (
            await this._bot.RunSlashCommandAndWaitAsync(
                "forget",
                this.Guild.Moderator,
                SlashOption.Integer("sin_id", 999999)
            )
        ).Description.ShouldBe(NotFound);

    /// <summary>A new reason is recorded, shown, and is what /SinLog uses from then on.</summary>
    [Fact]
    public async Task Reason_RecordsTheNewReason_RepliesAndLogs()
    {
        var sin = await this.SeedWarnAsync(this.Guild.User1);

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "reason",
            this.Guild.Moderator,
            SlashOption.Integer("sin_id", sin.Id.Value),
            SlashOption.String("reason", "updated")
        );

        reply.Embed!["author"]!["name"]!.GetValue<string>().ShouldBe("Reason updated");
        Fields(reply.Embed!)
            .ShouldBe([
                ("User", this.Guild.User1.Mention),
                ("Sin Id", $"**{sin.Id}**"),
                ("Moderator", this.Guild.Moderator.Mention),
                ("Reason", "updated"),
                ("Previous reason", "No reason given"),
            ]);
        var history = (
            await database.Rows.Query<ModerationRows.StoredReason>(ModerationRows.SinReasons)
        ).ShouldHaveSingleItem();
        history.Reason.ShouldBe("updated");
        history.Actor.ShouldBe(
            new ModerationActor.Moderator(new ModeratorId(this.Guild.Moderator.Id))
        );
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["author"]?["name"]?.GetValue<string>() == "Reason updated"
        );
        (
            await this._bot.RunSlashCommandAndWaitAsync(
                "sin_log",
                this.Guild.Moderator,
                SlashOption.Integer("type", 4),
                SlashOption.User("user", this.Guild.User1)
            )
        )
            .Description.ShouldNotBeNull()
            .ShouldContain("Reason: updated");
    }

    [Fact]
    public async Task Reason_ForAnUnknownSin_IsNotFound() =>
        (
            await this._bot.RunSlashCommandAndWaitAsync(
                "reason",
                this.Guild.Moderator,
                SlashOption.Integer("sin_id", 999999),
                SlashOption.String("reason", "x")
            )
        ).Description.ShouldBe(NotFound);

    [Fact]
    public async Task Reason_ForAUserWithNoUsernameHistory_StillUpdates()
    {
        var sin = await this.SeedWarnAsync(
            new FakeUser(1_100_000_000_000_000_095, "stranger"),
            withUsername: false
        );

        (
            await this._bot.RunSlashCommandAndWaitAsync(
                "reason",
                this.Guild.Moderator,
                SlashOption.Integer("sin_id", sin.Id.Value),
                SlashOption.String("reason", "x")
            )
        ).Description.ShouldNotBe(NotFound);
    }

    /// <summary>As text, the reason is the whole rest of the message.</summary>
    [Theory]
    [InlineData("pardon", "Pardoned")]
    [InlineData("reason", "Reason updated")]
    public async Task AsText_KeepsTheWholeReason(string command, string title)
    {
        var sin = await this.SeedWarnAsync(this.Guild.User1);

        this._bot.SendMessage(
            this.Guild.Moderator,
            this.Guild.General,
            $"!{command} {sin.Id} they apologised in modmail"
        );

        var post = await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Post
            && request.Path == $"channels/{this.Guild.General.Id}/messages"
            && request.Json?["embeds"]?[0]?["author"]?["name"] is not null
        );
        var embed = post.Json!["embeds"]![0]!;
        embed["author"]!["name"]!.GetValue<string>().ShouldBe(title, post.Body);
        Fields(embed).ShouldContain(("Reason", "they apologised in modmail"));
    }

    private Task<FakeReply> PardonAsync(SinId sinId, string reason) =>
        this._bot.RunSlashCommandAndWaitAsync(
            "pardon",
            this.Guild.Moderator,
            SlashOption.Integer("sin_id", sinId.Value),
            SlashOption.String("reason", reason)
        );

    /// <summary>A blank reason is refused.</summary>
    [Fact]
    public async Task Reason_WithABlankReason_IsRefused()
    {
        var sin = await this.SeedWarnAsync(this.Guild.User1);

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "reason",
            this.Guild.Moderator,
            SlashOption.Integer("sin_id", sin.Id.Value),
            SlashOption.String("reason", "   ")
        );

        reply.Description.ShouldBe("The reason can't be empty.");
        (await database.Rows.CountsAsync()).SinReasons.ShouldBe(0);
    }

    /// <summary>Seeds a warn and, unless told not to, a username newer than the startup sync's.</summary>
    private async Task<ModerationRows.SeededSin> SeedWarnAsync(
        FakeUser user,
        GuildId? guildId = null,
        bool withUsername = true
    )
    {
        var sin = await database.Rows.SeedSinAsync(
            SinType.Warn,
            new ModerationActor.Moderator(new ModeratorId(this.Guild.Admin.Id)),
            new UserId(user.Id),
            guildId ?? this.GuildId,
            DateTimeOffset.UtcNow.AddMinutes(-10)
        );
        if (withUsername)
            await database.Rows.Execute(
                UserLogSql.RecordUsername(
                    new UserId(user.Id),
                    Username.FromDiscord(user.Username),
                    DateTimeOffset.UtcNow.AddMinutes(1)
                )
            );
        return sin;
    }

    private static (string, string)[] Fields(JsonNode embed) =>
        [
            .. embed["fields"]!
                .AsArray()
                .Select(field =>
                    (field!["name"]!.GetValue<string>(), field["value"]!.GetValue<string>())
                ),
        ];
}
