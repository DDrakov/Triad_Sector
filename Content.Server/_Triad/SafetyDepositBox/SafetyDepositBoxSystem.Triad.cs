using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Content.Server.Database;
using Content.Shared._Triad.CCVar;
using Content.Shared._WF.SafetyDepositBox.BUI;
using Content.Shared._WF.SafetyDepositBox.Components;
using Microsoft.EntityFrameworkCore;
using Robust.Shared.Configuration;
using Robust.Shared.Prototypes;

namespace Content.Server._WF.SafetyDepositBox;

public sealed partial class SafetyDepositBoxSystem
{
    [Dependency] private IConfigurationManager _cfg = default!;

    private readonly HashSet<Guid> _busyAccounts = new();

    private List<BoxTypeInfo>? _boxTypes;

    [SubscribeLocalEvent]
    private void OnPrototypesReloaded(PrototypesReloadedEventArgs args)
    {
        if (args.WasModified<EntityPrototype>())
            _boxTypes = null;
    }

    /// <summary>Runs a console action, allowing one at a time per account, then refreshes the UI.</summary>
    private async void RunBoxAction(EntityUid console, SafetyDepositConsoleComponent component, EntityUid player, Guid userId, Func<Task> action)
    {
        if (!_busyAccounts.Add(userId))
            return;

        try
        {
            await action();
        }
        catch (Exception ex)
        {
            Log.Error($"Safety deposit box action by {userId} failed: {ex}");
            Deny(console, component, player, Loc.GetString("safety-deposit-popup-request-failed"));
        }
        finally
        {
            _busyAccounts.Remove(userId);
        }

        if (!TerminatingOrDeleted(console) && !TerminatingOrDeleted(player))
            UpdateUI(console, component, player);
    }

    private void Deny(EntityUid console, SafetyDepositConsoleComponent component, EntityUid player, string text)
    {
        if (TerminatingOrDeleted(console) || TerminatingOrDeleted(player))
            return;

        ConsolePopup(player, text);
        PlayDenySound(console, component);
    }

    /// <summary>Checks the limit, charges the player and records the box. Refunds if it can't be recorded.</summary>
    private async Task<WayfarerSafetyDepositBox?> TryPurchaseBox(
        EntityUid console,
        SafetyDepositConsoleComponent component,
        EntityUid player,
        Guid userId,
        int characterIndex,
        string characterName,
        string protoId,
        int cost)
    {
        var limit = _cfg.GetCVar(TriadCCVars.SafetyBoxLimit);

        if (await GetBoxCount(userId, characterIndex) >= limit)
        {
            Deny(console, component, player, Loc.GetString("safety-deposit-console-buy-button-limit"));
            return null;
        }

        if (TerminatingOrDeleted(console) || TerminatingOrDeleted(player))
            return null;

        if (!_bankSystem.TryBankWithdraw(player, cost))
        {
            Deny(console, component, player, Loc.GetString("safety-deposit-popup-transaction-failed"));
            return null;
        }

        WayfarerSafetyDepositBox? box;
        try
        {
            box = await CreateBox(userId, characterIndex, characterName, protoId, _gameTicker.RoundId, limit);
        }
        catch
        {
            RefundPurchase(player, cost);
            throw;
        }

        if (box == null)
        {
            RefundPurchase(player, cost);
            Deny(console, component, player, Loc.GetString("safety-deposit-console-buy-button-limit"));
        }

        return box;
    }

    private void RefundPurchase(EntityUid player, int cost)
    {
        if (TerminatingOrDeleted(player) || !_bankSystem.TryBankDeposit(player, cost))
            Log.Error($"Could not refund {cost} to {ToPrettyString(player)} for a failed safety deposit box purchase");
    }

    /// <summary>Marks a stored box as withdrawn. False if it isn't stored or nobody is left to take it.</summary>
    private async Task<bool> TryClaimStoredBox(EntityUid console, SafetyDepositConsoleComponent component, EntityUid player, WayfarerSafetyDepositBox box)
    {
        if (box.LastWithdrawn != null && box.Items.Count == 0)
        {
            Deny(console, component, player, Loc.GetString("safety-deposit-popup-not-stored"));
            return false;
        }

        await _dbManager.ClearSafetyDepositBoxItems(box.BoxId, _gameTicker.RoundId);

        if (!TerminatingOrDeleted(console) && !TerminatingOrDeleted(player))
            return true;

        await _dbManager.DepositSafetyDepositBoxItems(box.BoxId, box.Items.ConvertAll(i => i.EntityData));
        return false;
    }

    private async Task SaveDepositedBox(EntityUid console, SafetyDepositConsoleComponent component, Guid boxId, string? nickname, List<string> items)
    {
        // Keep the box in the slot while its contents are being saved.
        _itemSlots.SetLock(console, component.BoxSlot, true);
        try
        {
            // Items go last, so a failure can't leave them both saved and in the box.
            if (nickname != null)
                await _dbManager.UpdateSafetyDepositBoxNickname(boxId, nickname);

            await _dbManager.DepositSafetyDepositBoxItems(boxId, items);
        }
        finally
        {
            if (!TerminatingOrDeleted(console))
                _itemSlots.SetLock(console, component.BoxSlot, false);
        }
    }

    private Task<int> GetBoxCount(Guid userId, int characterIndex)
    {
        return _dbManager.RunTriadDbCommand<int>((db, cancel) =>
            db.WayfarerSafetyDepositBox.CountAsync(b => b.OwnerUserId == userId && b.CharacterIndex == characterIndex, cancel), default);
    }

    /// <summary>Records a new box already in the world. Null if the character is at the limit.</summary>
    private Task<WayfarerSafetyDepositBox?> CreateBox(Guid userId, int characterIndex, string ownerName, string protoId, int roundId, int limit)
    {
        return _dbManager.RunTriadDbCommand<WayfarerSafetyDepositBox?>(async (db, cancel) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(cancel);
            await LockOwner(db, userId, cancel);

            var owned = await db.WayfarerSafetyDepositBox
                .CountAsync(b => b.OwnerUserId == userId && b.CharacterIndex == characterIndex, cancel);

            if (owned >= limit)
                return null;

            var now = DateTime.UtcNow;
            var box = new WayfarerSafetyDepositBox
            {
                BoxId = Guid.NewGuid(),
                OwnerUserId = userId,
                CharacterIndex = characterIndex,
                OwnerName = ownerName,
                ProtoId = protoId,
                PurchaseDate = now,
                LastWithdrawn = now,
                LastWithdrawnRoundId = roundId,
            };

            db.WayfarerSafetyDepositBox.Add(box);
            await db.SaveChangesAsync(cancel);
            await tx.CommitAsync(cancel);

            return box;
        }, default);
    }

    /// <summary>Reissues a lost box under a new ID. Null if it is no longer lost.</summary>
    private Task<WayfarerSafetyDepositBox?> ReissueBox(Guid boxId, Guid userId, string ownerName, int roundId)
    {
        return _dbManager.RunTriadDbCommand<WayfarerSafetyDepositBox?>(async (db, cancel) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(cancel);
            await LockOwner(db, userId, cancel);

            var box = await db.WayfarerSafetyDepositBox
                .FirstOrDefaultAsync(b => b.BoxId == boxId &&
                                          b.OwnerUserId == userId &&
                                          b.LastWithdrawn != null &&
                                          b.LastWithdrawnRoundId != null &&
                                          b.LastWithdrawnRoundId != roundId &&
                                          b.Items.Count == 0, cancel);

            if (box == null)
                return null;

            box.BoxId = Guid.NewGuid();
            box.OwnerName = ownerName;
            box.LastWithdrawn = DateTime.UtcNow;
            box.LastWithdrawnRoundId = roundId;

            await db.SaveChangesAsync(cancel);
            await tx.CommitAsync(cancel);

            return box;
        }, default);
    }

    private static Task LockOwner(ServerDbContext db, Guid userId, CancellationToken cancel)
    {
        return db.Player
            .Where(p => p.UserId == userId)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.LastSeenTime, p => p.LastSeenTime), cancel);
    }
}
