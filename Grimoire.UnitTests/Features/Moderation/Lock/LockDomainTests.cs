// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using DSharpPlus.Entities;
using Grimoire.Features.Moderation.Lock;
using Grimoire.Features.Shared;
using Grimoire.Features.Shared.ChannelLocks;
using Grimoire.Features.Shared.Diagnostics;
using Grimoire.Features.Shared.Messages;
using Grimoire.Functional.Discord;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Features.Moderation.Lock.LockFixture;
using static Grimoire.UnitTests.Features.Moderation.ModerationFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Moderation.Lock;

/// <summary>
///     Locking rewrites @everyone's overwrite and unlocking puts it back exactly, whatever the channel had before.
/// </summary>
public sealed class LockPermissionsTests
{
    private static readonly DiscordPermissions _other = new(
        DiscordPermission.ViewChannel,
        DiscordPermission.AttachFiles
    );

    private static readonly TheoryData<string, DiscordPermissions, DiscordPermissions> _shapes =
        new()
        {
            { "no overwrite", DiscordPermissions.None, DiscordPermissions.None },
            {
                "explicit send allowed",
                new DiscordPermissions(DiscordPermission.SendMessages),
                DiscordPermissions.None
            },
            { "all lock bits allowed", TextSet, DiscordPermissions.None },
            {
                "send denied",
                DiscordPermissions.None,
                new DiscordPermissions(DiscordPermission.SendMessages)
            },
            { "other bits allowed", _other, DiscordPermissions.None },
            { "other bits denied (private channel)", DiscordPermissions.None, _other },
            { "everything mixed", TextSet | _other, DiscordPermissions.None },
            {
                "allow and deny mixed",
                new DiscordPermissions(
                    DiscordPermission.SendMessages,
                    DiscordPermission.ViewChannel
                ),
                new DiscordPermissions(
                    DiscordPermission.AddReactions,
                    DiscordPermission.AttachFiles
                )
            },
            {
                "voice bits allowed",
                new DiscordPermissions(DiscordPermission.Connect, DiscordPermission.Speak),
                DiscordPermissions.None
            },
            {
                "voice bits mixed",
                new DiscordPermissions(DiscordPermission.Connect),
                new DiscordPermissions(DiscordPermission.Speak, DiscordPermission.AttachFiles)
            },
        };

    /// <summary>Every overwrite, locked with the text set, the voice set and a category's both.</summary>
    public static TheoryData<
        string,
        DiscordPermissions,
        DiscordPermissions,
        DiscordPermissions
    > Overwrites()
    {
        var data =
            new TheoryData<string, DiscordPermissions, DiscordPermissions, DiscordPermissions>();
        foreach (
            var (setName, lockSet) in new[]
            {
                ("text", TextSet),
                ("voice", VoiceSet),
                ("category", TextSet | VoiceSet),
            }
        )
        foreach (var row in _shapes)
        {
            var (name, allowed, denied) = row.Data;
            data.Add($"{setName}: {name}", allowed, denied, lockSet);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Overwrites))]
    public void Restoring_PutsTheOverwriteBack_FromTheCapturedLockBits(
        string _,
        DiscordPermissions allowed,
        DiscordPermissions denied,
        DiscordPermissions lockSet
    )
    {
        var before = new Overwrite(allowed, denied);
        var captured = LockRules.Capture(before, lockSet);
        var locked = LockPermissions.Locked(before, lockSet);

        LockRules.IsLocked(locked, lockSet).ShouldBeTrue();
        LockRules.Restored(locked, captured, lockSet).ShouldBe(before);
        LockRules.IsRestored(before, captured, lockSet).ShouldBeTrue();
    }

    /// <summary>A lock that stored every bit, not only the lock bits, restores the same.</summary>
    [Theory]
    [MemberData(nameof(Overwrites))]
    public void Restoring_FromEveryStoredBit_IsTheSame(
        string _,
        DiscordPermissions allowed,
        DiscordPermissions denied,
        DiscordPermissions lockSet
    )
    {
        var before = new Overwrite(allowed, denied);
        var everyBit = new CapturedOverwrite(
            new PreviouslyAllowedPermissions(LockRules.ToBits(allowed)),
            new PreviouslyDeniedPermissions(LockRules.ToBits(denied))
        );

        LockRules
            .Restored(LockPermissions.Locked(before, lockSet), everyBit, lockSet)
            .ShouldBe(before);
    }

    /// <summary>A bit changed while locked stays; only the lock bits go back.</summary>
    [Fact]
    public void BitsChangedWhileLocked_AreKept()
    {
        var before = new Overwrite(
            new DiscordPermissions(DiscordPermission.SendMessages),
            DiscordPermissions.None
        );
        var locked = LockPermissions.Locked(before, TextSet);
        var changed = locked with { Allowed = locked.Allowed | DiscordPermission.AttachFiles };

        LockRules
            .Restored(changed, LockRules.Capture(before, TextSet), TextSet)
            .ShouldBe(
                new Overwrite(
                    new DiscordPermissions(
                        DiscordPermission.SendMessages,
                        DiscordPermission.AttachFiles
                    ),
                    DiscordPermissions.None
                )
            );
    }

    /// <summary>An overwrite deleted by hand during the lock: the captured bits come back on a new one.</summary>
    [Fact]
    public void ADeletedOverwrite_GetsTheCapturedBitsBack()
    {
        var captured = LockRules.Capture(
            new Overwrite(
                new DiscordPermissions(DiscordPermission.SendMessages),
                DiscordPermissions.None
            ),
            TextSet
        );

        LockRules
            .Restored(Overwrite.None, captured, TextSet)
            .ShouldBe(
                new Overwrite(
                    new DiscordPermissions(DiscordPermission.SendMessages),
                    DiscordPermissions.None
                )
            );
    }

    [Fact]
    public void Capture_KeepsOnlyTheLockBits()
    {
        var captured = LockRules.Capture(new Overwrite(TextSet | _other, _other), TextSet);

        captured.AllowedPermissions.ShouldBe(TextSet);
        captured.DeniedPermissions.ShouldBe(DiscordPermissions.None);
    }

    /// <summary>Each channel type locks with its set; a category's reaches both kinds of synced channel.</summary>
    [Theory]
    [InlineData(DiscordChannelType.Text, true, false)]
    [InlineData(DiscordChannelType.GuildForum, true, false)]
    [InlineData(DiscordChannelType.Voice, false, true)]
    [InlineData(DiscordChannelType.Stage, false, true)]
    [InlineData(DiscordChannelType.Category, true, true)]
    public void EachChannelType_LocksWithItsSet(DiscordChannelType type, bool text, bool voice) =>
        LockPermissions
            .SetFor(type)
            .ShouldBe(
                (text ? TextSet : DiscordPermissions.None)
                    | (voice ? VoiceSet : DiscordPermissions.None)
            );

    /// <summary>The stored form is built from the flags, not parsed from ToString().</summary>
    [Fact]
    public void ToBits_IsTheFlagsAsALong()
    {
        LockRules.ToBits(DiscordPermissions.None).ShouldBe(0L);
        LockRules.ToBits(new DiscordPermissions(DiscordPermission.SendMessages)).ShouldBe(1L << 11);
        LockRules.ToBits(TextSet).ShouldBe((1L << 11) | (1L << 12) | (1L << 6) | (1L << 38));
        LockRules
            .ToBits(TextSet)
            .ShouldBe(long.Parse(TextSet.ToString(), CultureInfo.InvariantCulture));
    }

    [Fact]
    public void TheModerator_NeedsManageMessagesInTheTarget()
    {
        LockRules
            .ModeratorCan(new DiscordPermissions(DiscordPermission.ManageMessages))
            .ShouldBeTrue();
        LockRules
            .ModeratorCan(new DiscordPermissions(DiscordPermission.Administrator))
            .ShouldBeTrue();
        LockRules
            .ModeratorCan(new DiscordPermissions(DiscordPermission.SendMessages))
            .ShouldBeFalse();
    }

    [Theory]
    [InlineData(DiscordPermission.ViewChannel, "View Channel")]
    [InlineData(DiscordPermission.SendThreadMessages, "Send Messages in Threads")]
    [InlineData(DiscordPermission.SendTtsMessages, "Send Text-to-Speech Messages")]
    [InlineData(DiscordPermission.Connect, "Connect")]
    [InlineData(DiscordPermission.ManageRoles, "Manage Roles")]
    [InlineData(DiscordPermission.ManageMessages, "Manage Messages")]
    [InlineData(DiscordPermission.AddReactions, "Add Reactions")]
    [InlineData(DiscordPermission.SendMessages, "Send Messages")]
    [InlineData(DiscordPermission.Speak, "Speak")]
    [InlineData(DiscordPermission.EmbedLinks, "Embed Links")]
    public void APermission_IsNamedAsDiscordShowsIt(DiscordPermission permission, string name) =>
        PermissionNames.Of(permission).ShouldBe(name);
}

/// <summary>The bot's check before anything is recorded.</summary>
public sealed class BotLacksTests
{
    private static readonly LockTarget _voiceTarget = LockTarget.Of(Voice).ShouldSucceed();
    private static readonly LockTarget _threadTarget = LockTarget.Of(ThreadChannel).ShouldSucceed();

    private static readonly DiscordPermissions _seeing = new(
        DiscordPermission.ViewChannel,
        DiscordPermission.ManageRoles,
        DiscordPermission.Connect
    );

    private static readonly DiscordPermissions _noConnect = TextSet | DiscordPermission.Speak;

    [Fact]
    public void AnAdministrator_NeedsNothing() =>
        LockPermissions
            .BotLacks(
                _voiceTarget,
                DiscordPermissions.None,
                new DiscordPermissions(DiscordPermission.Administrator),
                None,
                DiscordPermissions.None
            )
            .ShouldBe(None);

    [Fact]
    public void AChannelTheBotCantSee_IsViewChannel() =>
        LockPermissions
            .BotLacks(
                _voiceTarget,
                new DiscordPermissions(DiscordPermission.ManageRoles),
                VoiceSet,
                None,
                DiscordPermissions.None
            )
            .ShouldBe(DiscordPermission.ViewChannel);

    [Fact]
    public void WithoutManageRolesThere_IsManageRoles() =>
        LockPermissions
            .BotLacks(
                _voiceTarget,
                new DiscordPermissions(DiscordPermission.ViewChannel, DiscordPermission.Connect),
                VoiceSet,
                None,
                DiscordPermissions.None
            )
            .ShouldBe(DiscordPermission.ManageRoles);

    /// <summary>Discord answers 50001 for any edit of a voice channel without Connect there.</summary>
    [Fact]
    public void AVoiceChannelWithoutConnectThere_IsConnect_BeforeManageRoles() =>
        LockPermissions
            .BotLacks(
                _voiceTarget,
                new DiscordPermissions(DiscordPermission.ViewChannel),
                VoiceSet,
                None,
                new DiscordPermissions(DiscordPermission.ManageRoles)
            )
            .ShouldBe(DiscordPermission.Connect);

    [Fact]
    public void ALockBitIsAServerGrant_ButConnectMissingThereIsTheChannels()
    {
        LockRules
            .RemedyFor(_voiceTarget, DiscordPermission.Speak, _seeing)
            .ShouldBe(new Remedy.GrantInServer(VoiceId, DiscordPermission.Speak));
        LockRules
            .RemedyFor(_voiceTarget, DiscordPermission.Connect, _seeing)
            .ShouldBe(new Remedy.GrantInServer(VoiceId, DiscordPermission.Connect));
        LockRules
            .RemedyFor(
                _voiceTarget,
                DiscordPermission.Connect,
                new DiscordPermissions(DiscordPermission.ViewChannel)
            )
            .ShouldBe(new Remedy.GrantIn(VoiceId, [DiscordPermission.Connect]));
        LockRules
            .RemedyFor(
                _voiceTarget,
                DiscordPermission.ManageRoles,
                new DiscordPermissions(DiscordPermission.ViewChannel, DiscordPermission.Connect)
            )
            .ShouldBe(new Remedy.GrantIn(VoiceId, [DiscordPermission.ManageRoles]));
    }

    /// <summary>Discord: only permissions the bot has in the guild can be denied.</summary>
    [Fact]
    public void ALockBitTheBotDoesntHold_IsNamed() =>
        LockPermissions
            .BotLacks(_voiceTarget, _seeing, _noConnect, None, DiscordPermissions.None)
            .ShouldBe(DiscordPermission.Connect);

    [Fact]
    public void EveryLockBitInTheServer_IsEnough() =>
        LockPermissions
            .BotLacks(_voiceTarget, _seeing, VoiceSet, None, DiscordPermissions.None)
            .ShouldBe(None);

    /// <summary>"…or parent channel (if applicable)": the bit in the category counts too.</summary>
    [Fact]
    public void ALockBitInTheCategory_IsEnough() =>
        LockPermissions
            .BotLacks(
                _voiceTarget,
                _seeing,
                _noConnect,
                Some(new DiscordPermissions(DiscordPermission.Connect)),
                DiscordPermissions.None
            )
            .ShouldBe(None);

    /// <summary>Discord's exception: a Manage Roles overwrite for the bot in the channel (which only a person can give it).</summary>
    [Fact]
    public void AManageRolesOverwrite_IsEnough() =>
        LockPermissions
            .BotLacks(
                _voiceTarget,
                _seeing,
                DiscordPermissions.None,
                None,
                new DiscordPermissions(DiscordPermission.ManageRoles)
            )
            .ShouldBe(None);

    [Fact]
    public void AThread_NeedsManageMessages()
    {
        LockPermissions
            .BotLacks(
                _threadTarget,
                new DiscordPermissions(DiscordPermission.ViewChannel),
                DiscordPermissions.None,
                None,
                DiscordPermissions.None
            )
            .ShouldBe(DiscordPermission.ManageMessages);
        LockPermissions
            .BotLacks(
                _threadTarget,
                new DiscordPermissions(
                    DiscordPermission.ViewChannel,
                    DiscordPermission.ManageMessages
                ),
                DiscordPermissions.None,
                None,
                DiscordPermissions.None
            )
            .ShouldBe(None);
    }

    [Fact]
    public void TheRefusal_NamesThePermission_AndDiagnosticsFix_WhenFixCanDoIt_AndCarriesTheBotRefusal()
    {
        var refusal = LockRules.BotRefusal(
            Guild,
            Voice,
            DiscordPermission.Connect,
            new Remedy.Automatic()
        );

        refusal.Message.ShouldBe(
            $"I can't lock or unlock <#{VoiceId.Value}>: I need **Connect** there. "
                + "Fix: run `/Diagnostics Fix`."
        );
        refusal.Refusal.ShouldBe(
            Some(
                new BotRefusal(
                    Guild,
                    Some(VoiceId),
                    "Connect",
                    $"lock or unlock <#{VoiceId.Value}>"
                )
            )
        );
    }

    [Fact]
    public void TheRefusal_SaysWhatToGrant_WhenFixCantDoIt() =>
        LockRules
            .BotRefusal(
                Guild,
                Voice,
                DiscordPermission.ManageRoles,
                new Remedy.GrantIn(VoiceId, [DiscordPermission.ManageRoles])
            )
            .Message.ShouldBe(
                $"I can't lock or unlock <#{VoiceId.Value}>: I need **Manage Roles** there. Fix: in this "
                    + "channel, open **Edit Channel > Permissions**, select my role, adding it with **+** if it isn't "
                    + "listed, and set **Manage Permissions** to allow (**✓**)."
            );
}

public sealed class LockTargetTests
{
    [Theory]
    [InlineData(DiscordChannelType.Text)]
    [InlineData(DiscordChannelType.Category)]
    [InlineData(DiscordChannelType.GuildForum)]
    [InlineData(DiscordChannelType.Voice)]
    [InlineData(DiscordChannelType.Stage)]
    public void AChannel_IsLockedThroughItsOverwrite(DiscordChannelType type) =>
        LockTarget
            .Of(Text with { Type = type })
            .ShouldSucceed()
            .ShouldBeOfType<LockTarget.Channel>()
            .LockSet.ShouldBe(LockPermissions.SetFor(type));

    [Theory]
    [InlineData(DiscordChannelType.PublicThread)]
    [InlineData(DiscordChannelType.PrivateThread)]
    public void AThread_IsLockedByItsPosts(DiscordChannelType type) =>
        LockTarget
            .Of(ThreadChannel with { Type = type })
            .ShouldSucceed()
            .ShouldBeOfType<LockTarget.Thread>();

    [Theory]
    [InlineData(DiscordChannelType.News, "I can't lock announcement channels.")]
    [InlineData(DiscordChannelType.NewsThread, "I can't lock announcement threads.")]
    [InlineData(DiscordChannelType.GuildMedia, "I can't lock media channels.")]
    [InlineData(DiscordChannelType.Private, "I can't lock direct messages.")]
    public void OtherKinds_AreRefused(DiscordChannelType type, string message) =>
        LockTarget
            .Of(Text with { Type = type })
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe(message);
}

/// <summary>The text shapes of a channel: only the shape, never a name.</summary>
public sealed class ChannelShapeTests
{
    private const ulong Id = 1_100_000_000_000_000_201;

    [Theory]
    [InlineData("<#1100000000000000201>")]
    [InlineData("https://discord.com/channels/10/1100000000000000201")]
    [InlineData("https://ptb.discord.com/channels/10/1100000000000000201")]
    [InlineData("https://canary.discordapp.com/channels/10/1100000000000000201/")]
    [InlineData("1100000000000000201")]
    public void AMentionALinkOrAnId_IsTheChannel(string word)
    {
        var guild = word.Contains("/channels/", StringComparison.Ordinal) ? new GuildId(10) : Guild;
        ChannelShape.Parse(word, guild).ShouldBe(Some(new ChannelId(Id)));
    }

    [Theory]
    [InlineData("general")]
    [InlineData("#general")]
    [InlineData("2h")]
    [InlineData("2")]
    [InlineData("100000")]
    [InlineData("1234567890123456")]
    [InlineData("123456789012345678901")]
    [InlineData("")]
    [InlineData("<@1100000000000000201>")]
    public void AnythingElse_IsNot(string word) => ChannelShape.Parse(word, Guild).ShouldBe(None);

    [Fact]
    public void ALinkToAnotherServer_IsNot() =>
        ChannelShape
            .Parse("https://discord.com/channels/99/1100000000000000201", new GuildId(10))
            .ShouldBe(None);

    [Fact]
    public void TwentyDigits_IsAnId() =>
        ChannelShape
            .Parse("12345678901234567890", Guild)
            .ShouldBe(Some(new ChannelId(12345678901234567890)));
}

/// <summary>Putting a command's target and reason together from either form.</summary>
public sealed class LockArgumentsTests
{
    private static readonly ChannelSnapshot _here = Text;

    [Fact]
    public void Slash_TakesThePickedChannel_AndTheReason() =>
        LockArguments
            .Assemble(_here, None, new ChannelArgument(Some(Voice), None, None), "raid")
            .ShouldBe((new TargetInput.Known(Voice), "raid"));

    [Fact]
    public void NoChannel_IsTheCurrentOne() =>
        LockArguments
            .Assemble(_here, None, default, null)
            .ShouldBe((new TargetInput.Known(_here), null));

    [Fact]
    public void TextWithAChannelFirst_IsThatId() =>
        LockArguments
            .Assemble(
                _here,
                Some(VoiceId),
                new ChannelArgument(None, None, Some("raid now")),
                "now"
            )
            .ShouldBe((new TargetInput.ById(VoiceId), "raid now"));

    [Fact]
    public void TextWithoutAChannel_KeepsTheWholeRest_AsTheReason() =>
        LockArguments
            .Assemble(
                _here,
                None,
                new ChannelArgument(None, None, Some("general bad behaviour")),
                "bad behaviour"
            )
            .ShouldBe((new TargetInput.Known(_here), "general bad behaviour"));

    [Fact]
    public void UnlockTextWithAChannel_IsThatId() =>
        LockArguments
            .Assemble(_here, None, new ChannelArgument(None, Some(VoiceId), None), "all clear")
            .ShouldBe((new TargetInput.ById(VoiceId), "all clear"));
}

public sealed class LockRequestTests
{
    private static LockInput Input(
        string duration = "2h",
        string? reason = "raid",
        TargetInput? target = null
    ) => new(CallWith(AdminBot), target ?? new TargetInput.Known(Text), duration, reason);

    [Fact]
    public void AValidRequest_HoldsWhatItWasGiven()
    {
        var request = LockRequest.Validate(Slash("lock"), Input()).ShouldSucceed();

        (
            request.Call.Guild,
            request.Call.Acting.Moderator,
            request.Duration,
            request.Call.At
        ).ShouldBe((Guild, new ModeratorId(Moderator.Value), TwoHours, At));
        request.Reason.ShouldBe(Some(ModerationReason.FromDatabase("raid")));
        request.AuditReason.ShouldBe("Locked by mod: raid");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void ABlankReason_IsNoReason(string? reason)
    {
        var request = LockRequest.Validate(Slash("lock"), Input(reason: reason)).ShouldSucceed();

        request.Reason.ShouldBe(None);
        request.AuditReason.ShouldBe("Locked by mod");
    }

    [Theory]
    [InlineData("", ModerationDuration.FormatMessage)]
    [InlineData("5", ModerationDuration.FormatMessage)]
    [InlineData("0m", "A mute or lock lasts from 1 to 36500 minutes, hours or days.")]
    [InlineData("36501d", "A mute or lock lasts from 1 to 36500 minutes, hours or days.")]
    public void ABadLength_IsRefused(string duration, string message) =>
        LockRequest
            .Validate(Slash("lock"), Input(duration))
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe(message);

    [Fact]
    public void AKnownChannelOfTheWrongKind_IsRefused_AndEveryErrorIsKept()
    {
        var error = LockRequest
            .Validate(Slash("lock"), Input("5", target: new TargetInput.Known(News)))
            .ShouldFail();

        error
            .AsIterable()
            .Select(single => single.Message)
            .ShouldBe([ModerationDuration.FormatMessage, "I can't lock announcement channels."]);
    }

    [Fact]
    public void ATextId_IsCheckedLater() =>
        LockRequest
            .Validate(Slash("lock"), Input(target: new TargetInput.ById(NewsId)))
            .ShouldSucceed();

    [Fact]
    public void AReasonOver1000_IsRefused() =>
        LockRequest
            .Validate(Slash("lock"), Input(reason: new string('a', 1001)))
            .ShouldFail()
            .ShouldBeOfType<Invalid>();

    [Fact]
    public void AnUnlock_TakesAnOptionalReason()
    {
        var request = UnlockRequest
            .Validate(
                Slash("unlock"),
                new UnlockInput(CallWith(AdminBot), new TargetInput.Known(Text), "all clear")
            )
            .ShouldSucceed();

        request.Reason.ShouldBe(Some(ModerationReason.FromDatabase("all clear")));
        request.AuditReason.ShouldBe("Unlocked by mod: all clear");
    }
}

public sealed class LockWorkTests
{
    private static readonly DateTimeOffset _end = At.AddHours(2);

    [Fact]
    public void APendingLock_BeforeItsEnd_IsApplied() =>
        LockWork
            .Decide(AChannelLock(new ItemState.Pending(), _end), At.AddMinutes(1))
            .ShouldBeOfType<LockWork.Apply>();

    [Theory]
    [InlineData("pending")]
    [InlineData("active")]
    public void ALockInForce_AtItsEnd_IsLifted(string state) =>
        LockWork
            .Decide(
                AChannelLock(
                    state == "pending" ? new ItemState.Pending() : new ItemState.Active(At),
                    _end
                ),
                _end
            )
            .ShouldBeOfType<LockWork.Lift>();

    [Fact]
    public void AnActiveLock_BeforeItsEnd_IsNothing() =>
        LockWork
            .Decide(AChannelLock(new ItemState.Active(At), _end), At.AddMinutes(1))
            .ShouldBeOfType<LockWork.Nothing>();

    [Fact]
    public void AnEndedLock_IsNothing() =>
        LockWork
            .Decide(AChannelLock(new ItemState.Expired(_end), _end), _end.AddHours(1))
            .ShouldBeOfType<LockWork.Nothing>();
}

public sealed class UnlockCaseTests
{
    private static readonly LockTarget _channelTarget = LockTarget.Of(Text).ShouldSucceed();
    private static readonly LockTarget _threadTarget = LockTarget.Of(ThreadChannel).ShouldSucceed();

    [Fact]
    public void AChannelInForce_IsChannel()
    {
        var channelLock = AChannelLock(new ItemState.Active(At), At.AddHours(1));
        UnlockCase
            .Of(_channelTarget, Some(channelLock), None, None)
            .ShouldBe(new UnlockCase.Channel(channelLock));
    }

    [Fact]
    public void AThreadInForce_IsThread()
    {
        var threadLock = AThreadLock(At.AddHours(1));
        UnlockCase
            .Of(_threadTarget, None, Some(threadLock), None)
            .ShouldBe(new UnlockCase.Thread(threadLock));
    }

    [Theory]
    [InlineData(ItemFailure.Refused)]
    [InlineData(ItemFailure.Defect)]
    [InlineData(ItemFailure.BotRemoved)]
    public void AGaveUpExpiry_IsGaveUp(ItemFailure failure)
    {
        var gaveUp = AChannelLock(new ItemState.Expired(At), At, failure: Some(failure));
        UnlockCase
            .Of(_channelTarget, None, None, Some(gaveUp))
            .ShouldBe(new UnlockCase.GaveUp(gaveUp));
    }

    [Fact]
    public void ANormalExpiry_OrADeletedChannel_OrNothing_IsNotLocked()
    {
        UnlockCase
            .Of(_channelTarget, None, None, Some(AChannelLock(new ItemState.Expired(At), At)))
            .ShouldBeOfType<UnlockCase.NotLocked>();
        UnlockCase
            .Of(
                _channelTarget,
                None,
                None,
                Some(
                    AChannelLock(
                        new ItemState.Expired(At),
                        At,
                        failure: Some(ItemFailure.TargetGone)
                    )
                )
            )
            .ShouldBeOfType<UnlockCase.NotLocked>();
        UnlockCase.Of(_channelTarget, None, None, None).ShouldBeOfType<UnlockCase.NotLocked>();
        UnlockCase.Of(_threadTarget, None, None, None).ShouldBeOfType<UnlockCase.NotLocked>();
    }
}

public sealed class OverwritesTests
{
    private static readonly MemberSnapshot _bot = TheBot;

    [Fact]
    public void Everyone_IsTheGuildIdsRole_OrNone()
    {
        var everyone = Everyone(TextSet, DiscordPermissions.None);
        Overwrites.Everyone([everyone], Guild).ShouldBe(everyone.Value);
        Overwrites.Everyone([], Guild).ShouldBe(Overwrite.None);
    }

    [Fact]
    public void BotAllows_ReadsTheBotsMemberAndRolesOverwrites_Only()
    {
        var botRole = _bot.Roles.Head.ShouldBeSome();
        Seq<OverwriteSnapshot> overwrites =
        [
            new(
                new OverwriteTarget.Member(_bot.User.Id),
                new Overwrite(
                    new DiscordPermissions(DiscordPermission.ManageRoles),
                    DiscordPermissions.None
                )
            ),
            new(
                new OverwriteTarget.Role(botRole),
                new Overwrite(
                    new DiscordPermissions(DiscordPermission.Connect),
                    DiscordPermissions.None
                )
            ),
            new(
                new OverwriteTarget.Member(Moderator),
                new Overwrite(
                    new DiscordPermissions(DiscordPermission.Speak),
                    DiscordPermissions.None
                )
            ),
            Everyone(
                new DiscordPermissions(DiscordPermission.AttachFiles),
                DiscordPermissions.None
            ),
        ];

        Overwrites
            .BotAllows(overwrites, _bot)
            .ShouldBe(
                new DiscordPermissions(DiscordPermission.ManageRoles, DiscordPermission.Connect)
            );
    }
}

/// <summary>The overwrite /Diagnostics Fix gives the bot.</summary>
public sealed class BotOverwriteTests
{
    [Fact]
    public void TheSet_IsWhatLocksAndMutesNeed() =>
        BotOverwrite.Allows.ShouldBe(
            new DiscordPermissions(
                DiscordPermission.ViewChannel,
                DiscordPermission.SendMessages,
                DiscordPermission.EmbedLinks,
                DiscordPermission.AddReactions,
                DiscordPermission.ManageMessages
            )
        );

    [Fact]
    public void Merge_AddsOnlyTheAllows_AndKeepsEverythingElse()
    {
        var existing = new Overwrite(
            new DiscordPermissions(DiscordPermission.AttachFiles),
            new DiscordPermissions(DiscordPermission.Speak, DiscordPermission.SendMessages)
        );

        BotOverwrite
            .Merge(existing)
            .ShouldBe(
                new Overwrite(
                    BotOverwrite.Allows | DiscordPermission.AttachFiles,
                    new DiscordPermissions(DiscordPermission.Speak)
                )
            );
    }

    [Fact]
    public void Merge_KeepsAManageRolesAllowAPersonGave()
    {
        var granted = new Overwrite(
            new DiscordPermissions(DiscordPermission.ManageRoles),
            DiscordPermissions.None
        );

        BotOverwrite
            .Merge(granted)
            .Allowed.HasPermission(DiscordPermission.ManageRoles)
            .ShouldBeTrue();
    }
}

public sealed class ThreadLockRulesTests
{
    [Fact]
    public void AWebhook_IsNeverSpared() =>
        ThreadLockRules
            .Exempt(new Poster.Webhook(), new DiscordPermissions(DiscordPermission.Administrator))
            .ShouldBeFalse();

    [Theory]
    [InlineData(DiscordPermission.ManageMessages, true)]
    [InlineData(DiscordPermission.Administrator, true)]
    [InlineData(DiscordPermission.SendMessages, false)]
    public void AMember_IsSparedWithManageMessages(DiscordPermission permission, bool spared) =>
        ThreadLockRules
            .Exempt(PosterOf(Target), new DiscordPermissions(permission))
            .ShouldBe(spared);

    /// <summary>Another bot is a member like any other.</summary>
    [Fact]
    public void ABot_IsNotSparedByBeingABot() =>
        ThreadLockRules.Exempt(PosterOf(Target, true), DiscordPermissions.None).ShouldBeFalse();

    [Fact]
    public void TheAuthorTag_IsBounded()
    {
        ThreadLockRules.AuthorTag(new Poster.Webhook()).ShouldBe("webhook");
        ThreadLockRules.AuthorTag(PosterOf(Target, true)).ShouldBe("bot");
        ThreadLockRules.AuthorTag(PosterOf(Target)).ShouldBe("member");
    }
}

/// <summary>The thread lock index's per-guild state. Pure.</summary>
public sealed class GuildThreadLocksTests
{
    private static readonly ChannelId _a = new(1);
    private static readonly ChannelId _b = new(2);
    private static readonly DateTimeOffset _end = At.AddHours(1);

    [Fact]
    public void AnUnloadedGuild_IsUnknown()
    {
        GuildThreadLocks.Enforces(None, _a, At).ShouldBe(None);
        GuildThreadLocks
            .Enforces(Some(GuildThreadLocks.Add(None, _a, _end)), _a, At)
            .ShouldBe(None);
    }

    [Fact]
    public void ALoadedLock_IsEnforcedUntilItsEnd()
    {
        var loaded = Some(GuildThreadLocks.Load(None, [(_a, _end)]));

        GuildThreadLocks.Enforces(loaded, _a, At).ShouldBe(Some(true));
        GuildThreadLocks.Enforces(loaded, _a, _end).ShouldBe(Some(false));
        GuildThreadLocks.Enforces(loaded, _b, At).ShouldBe(Some(false));
    }

    /// <summary>A lock recorded or ended while the load's query ran isn't lost when the load lands.</summary>
    [Fact]
    public void ChangesWhileLoading_AreKept()
    {
        var loading = Some(GuildThreadLocks.Remove(Some(GuildThreadLocks.Add(None, _b, _end)), _a));

        var loaded = Some(GuildThreadLocks.Load(loading, [(_a, _end)]));

        GuildThreadLocks.Enforces(loaded, _a, At).ShouldBe(Some(false));
        GuildThreadLocks.Enforces(loaded, _b, At).ShouldBe(Some(true));
    }

    [Fact]
    public void ASecondLoad_DoesntOverwriteTheFirst()
    {
        var loaded = Some(GuildThreadLocks.Add(Some(GuildThreadLocks.Load(None, [])), _a, _end));

        GuildThreadLocks
            .Enforces(Some(GuildThreadLocks.Load(loaded, [])), _a, At)
            .ShouldBe(Some(true));
    }

    [Fact]
    public void AddAndRemove_OnALoadedGuild()
    {
        var loaded = Some(GuildThreadLocks.Load(None, []));
        var added = Some(GuildThreadLocks.Add(loaded, _a, _end));

        GuildThreadLocks.Enforces(added, _a, At).ShouldBe(Some(true));
        GuildThreadLocks
            .Enforces(Some(GuildThreadLocks.Remove(added, _a)), _a, At)
            .ShouldBe(Some(false));
    }
}

/// <summary>The bot deletion handoff.</summary>
public sealed class BotDeletionsTests
{
    private static readonly MessageId _message = new(900);

    [Fact]
    public void AnExpectedDelete_IsTakenOnce()
    {
        var handoff = new LiveBotDeletionIO(new Clock(At));
        handoff.Expect([_message], new BotDeletion.ThreadLocked()).Run();

        handoff.Take(_message).Run().ShouldBe(Some<BotDeletion>(new BotDeletion.ThreadLocked()));
        handoff.Take(_message).Run().ShouldBe(None);
    }

    [Fact]
    public void AnEntryOverAMinuteOld_IsNotTaken()
    {
        var clock = new Clock(At);
        var handoff = new LiveBotDeletionIO(clock);
        handoff.Expect([_message], new BotDeletion.ThreadLocked()).Run();

        clock.Now = At + LiveBotDeletionIO.MaxAge;

        handoff.Take(_message).Run().ShouldBe(None);
    }

    [Fact]
    public void AnUnknownMessage_IsNone() =>
        new LiveBotDeletionIO(new Clock(At)).Take(_message).Run().ShouldBe(None);

    [Fact]
    public void TakeAny_RemovesWhatItFound_SoASecondTakeIsNone()
    {
        var handoff = new LiveBotDeletionIO(new Clock(At));
        BotDeletion purged = new BotDeletion.Purged(new UserId(30));
        handoff.Expect([_message], purged).Run();

        handoff.TakeAny([_message, new MessageId(901)]).Run().ShouldBe(Some(purged));
        handoff.TakeAny([_message]).Run().ShouldBe(None);
    }

    [Fact]
    public void ABatch_IsExpectedAtOnce_AndEachMessageTakenOnItsOwn()
    {
        var handoff = new LiveBotDeletionIO(new Clock(At));
        BotDeletion purged = new BotDeletion.Purged(new UserId(30));
        handoff.Expect([new MessageId(1), new MessageId(2)], purged).Run();

        handoff.Take(new MessageId(2)).Run().ShouldBe(Some(purged));
        handoff.Take(new MessageId(1)).Run().ShouldBe(Some(purged));
    }

    [Fact]
    public void TakeAny_RemovesEveryMessage_AndGivesTheReason()
    {
        var handoff = new LiveBotDeletionIO(new Clock(At));
        BotDeletion purged = new BotDeletion.Purged(new UserId(30));
        handoff.Expect([new MessageId(2), new MessageId(3)], purged).Run();

        handoff
            .TakeAny([new MessageId(1), new MessageId(2), new MessageId(3)])
            .Run()
            .ShouldBe(Some(purged));
        handoff.Take(new MessageId(3)).Run().ShouldBe(None);
    }

    [Fact]
    public void TakeAny_OfNoneExpected_IsNone() =>
        new LiveBotDeletionIO(new Clock(At))
            .TakeAny([new MessageId(1), new MessageId(2)])
            .Run()
            .ShouldBe(None);

    [Fact]
    public void TakeAny_IgnoresAnEntryOverAMinuteOld()
    {
        var clock = new Clock(At);
        var handoff = new LiveBotDeletionIO(clock);
        handoff.Expect([_message], new BotDeletion.Spam()).Run();
        clock.Now = At + LiveBotDeletionIO.MaxAge;

        handoff.TakeAny([_message]).Run().ShouldBe(None);
    }

    private sealed class Clock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;

        public override DateTimeOffset GetUtcNow() => this.Now;
    }
}

public sealed class LockWordingTests
{
    [Fact]
    public void AnAppliedLock_HasNoStatus() =>
        LockWording.Status(new LockApplication.Applied(At)).ShouldBe(None);

    [Fact]
    public void AQueuedLock_SaysWhy()
    {
        LockWording
            .Status(LockApplication.Queued.Of(FakeDiscord.MissingPermission(Guild, "Manage Roles")))
            .ShouldBe(
                Some(
                    "Queued: I'm not allowed to change this channel's permissions. I'll keep trying until the lock ends."
                )
            );
        LockWording
            .Status(LockApplication.Queued.Of(FakeDiscord.Outage()))
            .ShouldBe(Some("Queued: Discord didn't answer. I'll keep trying until the lock ends."));
        LockWording.Why(Error.New("boom")).ShouldBe("something went wrong");
    }

    [Fact]
    public void AGoneChannel_SaysTheLockEnded() =>
        LockWording
            .Status(new LockApplication.ChannelGone())
            .ShouldBe(Some("The channel no longer exists, so the lock has ended."));

    [Fact]
    public void AQueuedFailure_IsStoredByItsCase()
    {
        LockApplication.Queued.Of(FakeDiscord.Outage()).Failure.ShouldBe(None);
        LockApplication
            .Queued.Of(FakeDiscord.MissingPermission(Guild, "Manage Roles"))
            .Failure.ShouldBe(Some(ItemFailure.Refused));
    }
}
