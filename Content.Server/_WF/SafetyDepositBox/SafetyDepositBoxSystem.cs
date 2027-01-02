using System.IO;
using System.Threading.Tasks; // Triad
using Content.Server._NF.Bank;
using Content.Server._Triad.ContrabandPermit;
using Content.Server.Administration.Logs;
using Content.Server.Database;
using Content.Server.GameTicking;
using Content.Server.Hands.Systems;
using Content.Server.Popups;
using Content.Server.Preferences.Managers;
using Content.Shared._NF.Bank.Components;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared._Triad.ContrabandPermit;
using Content.Shared._Triad.Shipyard.Save.Contraband;
using Content.Shared._Triad.Storage;
using Content.Shared._WF.SafetyDepositBox.BUI;
using Content.Shared._WF.SafetyDepositBox.Components;
using Content.Shared._WF.SafetyDepositBox.Events;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Coordinates;
using Content.Shared.Database;
using Content.Shared.IdentityManagement;
using Content.Shared.Item;
using Content.Shared.Labels.Components;
using Content.Shared.Labels.EntitySystems;
using Content.Shared.Storage;
using Content.Shared.Storage.EntitySystems;
using Content.Shared.Timing;
using Robust.Server.GameObjects;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Containers;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Content.Server.Chat.Managers;
using Content.Shared._Triad.SafetyDepositBox.Components; // triad admin logging for lost items

namespace Content.Server._WF.SafetyDepositBox;

public sealed partial class SafetyDepositBoxSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _prototypeManager = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private BankSystem _bankSystem = default!;
    [Dependency] private UserInterfaceSystem _uiSystem = default!;
    [Dependency] private IAdminLogManager _adminLogger = default!;
    [Dependency] private HandsSystem _hands = default!;
    [Dependency] private TransformSystem _transform = default!;
    [Dependency] private IServerDbManager _dbManager = default!;
    [Dependency] private SharedStorageSystem _storage = default!;
    [Dependency] private ItemSlotsSystem _itemSlots = default!;
    [Dependency] private SharedLabelSystem _label = default!;
    [Dependency] private IServerPreferencesManager _prefsManager = default!;
    [Dependency] private GameTicker _gameTicker = default!;
    [Dependency] private MapLoaderSystem _loader = default!;
    [Dependency] private UseDelaySystem _useDelay = default!;
    [Dependency] private ContrabandPermitSystem _contrabandPermit = default!;
    [Dependency] private SharedContainerSystem _container = default!;
    [Dependency] private IComponentFactory _factory = default!;
    [Dependency] private IChatManager _chat = default!;

    [Dependency] private EntityQuery<StorageComponent> _storageQuery;
    [Dependency] private EntityQuery<ContainerManagerComponent> _containerManagerQuery;
    [Dependency] private EntityQuery<ContrabandPermitItemComponent> _contrabandPermitItemQuery;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<SafetyDepositConsoleComponent, EntInsertedIntoContainerMessage>(OnSlotChanged);
        SubscribeLocalEvent<SafetyDepositConsoleComponent, EntRemovedFromContainerMessage>(OnSlotChanged);
    }

    [SubscribeLocalEvent]
    private void OnConsoleInit(EntityUid uid, SafetyDepositConsoleComponent component, ComponentInit args)
    {
        _itemSlots.AddItemSlot(uid, SafetyDepositConsoleComponent.BoxSlotId, component.BoxSlot);
    }

    [SubscribeLocalEvent]
    private void OnUIOpen(EntityUid uid, SafetyDepositConsoleComponent component, BoundUIOpenedEvent args)
    {
        if (args.Actor is not { Valid: true } player)
            return;

        UpdateUI(uid, component, player);
    }

    private async void UpdateUI(EntityUid consoleUid, SafetyDepositConsoleComponent component, EntityUid player)
    {
        if (!TryComp<ActorComponent>(player, out var actor))
            return;

        var userId = actor.PlayerSession.UserId;
        if (!_prefsManager.TryGetCachedPreferences(userId, out var prefs))
            return;

        var characterIndex = prefs.SelectedCharacterIndex;

        // Get all boxes owned by this character from database
        var ownedBoxes = await _dbManager.GetPlayerSafetyDepositBoxes(userId.UserId, characterIndex);

        if (TerminatingOrDeleted(consoleUid) || TerminatingOrDeleted(player)) // Triad
            return;

        var boxInfoList = new List<SafetyDepositBoxInfo>();
        foreach (var box in ownedBoxes)
        {
            // A box is considered deposited if:
            // - It has never been withdrawn (!LastWithdrawn.HasValue), OR
            // - It was withdrawn in the current round and still has items
            // A box is considered lost if it was withdrawn in a previous round and has no items
            bool isDeposited;
            if (!box.LastWithdrawn.HasValue)
                isDeposited = true;
            else if (box.LastWithdrawnRoundId.HasValue && box.LastWithdrawnRoundId.Value != _gameTicker.RoundId)
            {
                // Withdrawn in a previous round - lost regardless of items
                isDeposited = false;
            }
            else
            {
                // Withdrawn in current round - deposited only if it has items
                isDeposited = box.Items.Count > 0;
            }

            boxInfoList.Add(new(
                box.BoxId,
                box.OwnerName,
                isDeposited,
                box.Nickname,
                box.ProtoId,
                box.LastWithdrawn,
                box.LastWithdrawnRoundId
            ));
        }

        var boxInSlot = component.BoxSlot.Item;
        SafetyDepositBoxInfo? boxInSlotInfo = null;

        if (boxInSlot != null && TryComp<SafetyDepositBoxComponent>(boxInSlot, out var boxComp) && boxComp.BoxId.HasValue)
        {
            // Get label if it exists
            string? nickname = null;
            if (TryComp<LabelComponent>(boxInSlot.Value, out var labelComp))
            {
                nickname = labelComp.CurrentLabel;
            }

            if (!TryPrototype(boxInSlot.Value, out var boxProto))
                return;

            boxInSlotInfo = new SafetyDepositBoxInfo(
                boxComp.BoxId.Value,
                boxComp.OwnerName ?? "Unknown",
                false,
                nickname,
                boxProto.ToString(),
                null,
                null
            );
        }

        // Triad : Get all available box types from prototypes
        var availableBoxTypes = _boxTypes ??= GetAvailableBoxTypes();

        // Triad (Include bank balance in BUI state for right-side affordability display)
        var bankBalance = 0;
        if (TryComp<BankAccountComponent>(player, out var playerBank))
            bankBalance = playerBank.Balance;

        var state = new SafetyDepositConsoleState(
            boxInfoList,
            0, // No cash display needed anymore
            boxInSlot != null,
            boxInSlotInfo,
            availableBoxTypes,
            _gameTicker.RoundId,
            bankBalance
        );

        _uiSystem.SetUiState(consoleUid, SafetyDepositConsoleUiKey.Key, state);
    }

    // Triad Start : Get all available box types instead of hardcoded
    private List<BoxTypeInfo> GetAvailableBoxTypes()
    {
        _boxTypes = new();

        foreach (var proto in _prototypeManager.EnumeratePrototypes<EntityPrototype>())
        {
            if (proto.TryComp<SafetyDepositBoxComponent>(out var boxComponent, _factory))
            {
                _boxTypes.Add(new BoxTypeInfo(
                    proto.ID,
                    proto.Name,
                    proto.Description ?? "",
                    boxComponent.Cost
                ));
            }
        }

        // Sort by cost ascending
        _boxTypes.Sort((a, b) => a.Cost.CompareTo(b.Cost));

        return _boxTypes;
    }
    // Triad End

    [SubscribeLocalEvent]
    private void OnPurchase(EntityUid uid, SafetyDepositConsoleComponent component, SafetyDepositPurchaseMessage args)
    {
        if (args.Actor is not { Valid: true } player)
            return;

        if (!TryComp<ActorComponent>(player, out var actor))
            return;
        if (!_prototypeManager.TryIndex(args.BoxProtoId, out var proto))
        {
            ConsolePopup(player, Loc.GetString("safety-deposit-popup-invalid-type")); // Triad
            PlayDenySound(uid, component);
            return;
        }

        if (!proto.TryGetComponent<SafetyDepositBoxComponent>(out var boxComponent))
        {
            ConsolePopup(player, Loc.GetString("safety-deposit-popup-invalid-type")); // Triad
            PlayDenySound(uid, component);
            return;
        }

        var cost = boxComponent.Cost;
        if (cost <= 0)
        {
            ConsolePopup(player, Loc.GetString("safety-deposit-popup-invalid-type")); // Triad
            PlayDenySound(uid, component);
            return;
        }

        // Check bank account
        if (!TryComp<BankAccountComponent>(player, out var bank))
        {
            ConsolePopup(player, Loc.GetString("safety-deposit-popup-no-bank-account")); // Triad
            PlayDenySound(uid, component);
            return;
        }

        if (bank.Balance < cost)
        {
            ConsolePopup(player, Loc.GetString("safety-deposit-popup-insufficient-funds", ("cost", $"{cost:N0}"), ("balance", $"{bank.Balance:N0}"))); // Triad
            PlayDenySound(uid, component);
            UpdateUI(uid, component, player); // Triad
            return;
        }

        // Triad: removed, charged in TryPurchaseBox after the limit check
        // // Withdraw from bank
        // if (!_bankSystem.TryBankWithdraw(player, cost))
        // {
        //     ConsolePopup(player, "Transaction failed.");
        //     PlayDenySound(uid, component);
        //     return;
        // }
        // End Triad

        // Create the box in the database
        var userId = actor.PlayerSession.UserId;
        if (!_prefsManager.TryGetCachedPreferences(userId, out var prefs))
        {
            ConsolePopup(player, Loc.GetString("safety-deposit-popup-no-character-data")); // Triad
            PlayDenySound(uid, component);
            return;
        }

        var characterIndex = prefs.SelectedCharacterIndex;
        var characterName = MetaData(player).EntityName;

        RunBoxAction(uid, component, player, userId.UserId, () => PurchaseBoxAsync(uid, component, player, userId.UserId, characterIndex, characterName, proto, cost)); // Triad
    }

    private async Task PurchaseBoxAsync(
        EntityUid consoleUid,
        SafetyDepositConsoleComponent component,
        EntityUid player,
        Guid userId,
        int characterIndex,
        string characterName,
        EntityPrototype prototypeId,
        int cost)
    {
        // Triad: removed, no limit check
        // // Create box in database
        // var box = await _dbManager.PurchaseSafetyDepositBox(userId, characterIndex, characterName, prototypeId.ID);
        // End Triad
        // Triad start : limit check, payment and database record
        var box = await TryPurchaseBox(consoleUid, component, player, userId, characterIndex, characterName, prototypeId.ID, cost);
        if (box == null || TerminatingOrDeleted(player))
            return;
        // Triad end

        // Spawn the physical box
        var boxEntity = Spawn(prototypeId.ID, Transform(player).Coordinates);
        var boxComp = EnsureComp<SafetyDepositBoxComponent>(boxEntity);

        boxComp.BoxId = box.BoxId;
        boxComp.OwnerId = userId;
        boxComp.CharacterIndex = characterIndex;
        boxComp.OwnerName = characterName;
        Dirty(boxEntity, boxComp);

        // Try to put it in player's hands
        if (!_hands.TryPickupAnyHand(player, boxEntity))
        {
            _transform.SetLocalRotation(boxEntity, Angle.Zero);
        }

        // Mark the box as withdrawn so it shows "In World" in the UI
        await _dbManager.ClearSafetyDepositBoxItems(box.BoxId, _gameTicker.RoundId);

        ConsolePopup(player, Loc.GetString("safety-deposit-popup-purchased", ("id", box.BoxId.ToString()[..8]))); // Triad
        PlayConfirmSound(consoleUid, component);

        _adminLogger.Add(LogType.Action, LogImpact.Medium,
            $"{ToPrettyString(player):actor} purchased safety deposit box {box.BoxId} for {cost} credits");

        // UpdateUI(consoleUid, component, player); // Triad: removed, RunBoxAction refreshes
    }

    [SubscribeLocalEvent]
    private void OnDeposit(EntityUid uid, SafetyDepositConsoleComponent component, SafetyDepositDepositMessage args)
    {
        if (args.Actor is not { Valid: true } player)
            return;

        if (!TryComp<ActorComponent>(player, out var actor))
            return;

        // Check if there's a box in the slot
        var boxEntity = component.BoxSlot.Item;
        if (boxEntity == null)
        {
            ConsolePopup(player, Loc.GetString("safety-deposit-popup-insert-box")); // Triad
            PlayDenySound(uid, component);
            return;
        }

        if (!TryComp<SafetyDepositBoxComponent>(boxEntity.Value, out var boxComp) || !boxComp.BoxId.HasValue)
        {
            ConsolePopup(player, Loc.GetString("safety-deposit-popup-invalid-box")); // Triad
            PlayDenySound(uid, component);
            return;
        }

        // Verify ownership
        var userId = actor.PlayerSession.UserId;
        if (!_prefsManager.TryGetCachedPreferences(userId, out var prefs))
        {
            ConsolePopup(player, Loc.GetString("safety-deposit-popup-no-character-data")); // Triad
            PlayDenySound(uid, component);
            return;
        }

        var characterIndex = prefs.SelectedCharacterIndex;
        if (boxComp.OwnerId != userId.UserId || boxComp.CharacterIndex != characterIndex)
        {
            ConsolePopup(player, Loc.GetString("safety-deposit-popup-not-owner")); // Triad
            PlayDenySound(uid, component);
            return;
        }

        // Serialize the contents
        if (!_storageQuery.TryComp(boxEntity.Value, out var storageComp))
        {
            ConsolePopup(player, Loc.GetString("safety-deposit-popup-no-storage")); // Triad
            PlayDenySound(uid, component);
            return;
        }

        // Check for contraband items that cannot be stored
        var invalidItems = new List<string>();
        ContrabandStorageCheck(player, storageComp, ref invalidItems);

        if (invalidItems.Count > 0)
        {
            var itemNames = string.Join(", ", invalidItems);
            ConsolePopup(player, Loc.GetString("safety-deposit-popup-forbidden-items", ("items", itemNames))); // Triad
            PlayDenySound(uid, component);
            return;
        }

        RunBoxAction(uid, component, player, userId.UserId, () => DepositBoxAsync(uid, component, player, boxEntity.Value, boxComp, storageComp)); // Triad
    }

    private async Task DepositBoxAsync(
        EntityUid consoleUid,
        SafetyDepositConsoleComponent component,
        EntityUid player,
        EntityUid boxEntity,
        SafetyDepositBoxComponent boxComp,
        StorageComponent storageComp)
    {
        var entityDataList = new List<string>();
        var saveFailed = false;

        Log.Debug($"DepositBoxAsync: Box has {storageComp.Container.ContainedEntities.Count} items"); // Triad

        // Serialize each item in the box - store prototype + component data
        foreach (var (item, location) in storageComp.StoredItems)
        {
            try
            {
                Log.Debug($"Serializing item: {ToPrettyString(item)}"); // Triad
                var locationComp = EnsureComp<ItemStorageLocationComponent>(item);
                locationComp.ItemLocation = location;
                using var writer = new StringWriter();
                if (!_loader.TrySaveEntity(item, writer))
                {
                    saveFailed = true;
                    AlertItemLoss(player, boxComp.BoxId, item, "deposit: TrySaveEntity returned false");
                    continue;
                }
                entityDataList.Add(writer.ToString());
            }
            catch (Exception ex)
            {
                saveFailed = true;
                AlertItemLoss(player, boxComp.BoxId, item, $"deposit: serialization threw {ex.GetType().Name}");
                Log.Error($"Failed to serialize item {ToPrettyString(item)} in safety deposit box: {ex}");
            }
        }

        // Abort rather than delete the box with items that were never saved.
        if (saveFailed)
        {
            ConsolePopup(player, Loc.GetString("safety-deposit-popup-save-failed")); // Triad
            PlayDenySound(consoleUid, component);
            return;
        }

        Log.Debug($"Saving {entityDataList.Count} items to database for box {boxComp.BoxId}"); // Triad

        // Get nickname from label if it exists
        string? nickname = null;
        if (TryComp<LabelComponent>(boxEntity, out var boxLabel) && !string.IsNullOrEmpty(boxLabel.CurrentLabel))
        {
            nickname = boxLabel.CurrentLabel;
            Log.Debug($"Saving box nickname: {nickname}"); // Triad
        }

        // Triad: removed, saved in SaveDepositedBox with the slot locked
        // // Save to database
        // await _dbManager.DepositSafetyDepositBoxItems(boxComp.BoxId!.Value, entityDataList);
        //
        // // Update nickname if one was set
        // if (nickname != null)
        // {
        //     await _dbManager.UpdateSafetyDepositBoxNickname(boxComp.BoxId!.Value, nickname);
        // }
        // End Triad
        await SaveDepositedBox(consoleUid, component, boxComp.BoxId!.Value, nickname, entityDataList); // Triad

        // Remove from slot before deleting to properly update UI
        if (!TerminatingOrDeleted(consoleUid)) // Triad
            _itemSlots.TryEject(consoleUid, component.BoxSlot, null, out _);

        // Delete the physical box
        QueueDel(boxEntity);

        ConsolePopup(player, Loc.GetString("safety-deposit-popup-deposited")); // Triad
        PlayConfirmSound(consoleUid, component);

        _adminLogger.Add(LogType.Action, LogImpact.Medium,
            $"{ToPrettyString(player):actor} deposited safety deposit box {boxComp.BoxId} with {storageComp.Container.ContainedEntities.Count} items");

        // UpdateUI(consoleUid, component, player); // Triad: removed, RunBoxAction refreshes
    }

    private void ContrabandStorageCheck(
        EntityUid player,
        StorageComponent storageItemComp,
        ref List<string> invalidItems
    )
    {
        foreach (var (item, _) in storageItemComp.StoredItems)
        {
            CheckItemContrabandRecursive(player, item, ref invalidItems);
        }
    }

    private void CheckItemContrabandRecursive(EntityUid player, EntityUid item, ref List<string> invalidItems)
    {
        var itemName = Identity.Name(item, EntityManager);

        _contrabandPermitItemQuery.TryComp(item, out var permitComp);

        if (HasComp<SavingContrabandComponent>(item) && permitComp == null)
            invalidItems.Add(itemName);
        else if (permitComp != null && _contrabandPermit.IsInvalidPermit((item, permitComp), player))
            invalidItems.Add(itemName);
        else if (TryComp<ShipyardSellConditionComponent>(item, out var sellCondition) && sellCondition.PreserveOnSale)
            invalidItems.Add(itemName);
        else if (HasComp<SafetyDepositBoxBlacklistComponent>(item))
            invalidItems.Add(itemName);

        if (_containerManagerQuery.TryComp(item, out var containerManager))
        {
            foreach (var container in containerManager.Containers.Values)
            {
                foreach (var containedItem in container.ContainedEntities)
                {
                    CheckItemContrabandRecursive(player, containedItem, ref invalidItems);
                }
            }
        }
    }

    private void RecursiveItemInitialization(EntityUid player, EntityUid item)
    {
        if (TryComp<UseDelayComponent>(item, out var useDelayComp))
            _useDelay.ResetAllDelays((item, useDelayComp));

        // Triad start
        if (_contrabandPermitItemQuery.TryComp(item, out var permitItem))
        {
            try
            {
                _contrabandPermit.InitializePermitItem((item, permitItem), player); // Set the permit item owner to the box owner's mind
            }
            catch (Exception ex)
            {
                Log.Error($"Failed to set up the contraband permit on {ToPrettyString(item)}: {ex}");
            }
        }
        // Triad end

        if (!_containerManagerQuery.TryComp(item, out var containerManager)) // Check nested storage
            return;

        foreach (var container in containerManager.Containers.Values)
        {
            foreach (var storedItem in container.ContainedEntities)
            {
                RecursiveItemInitialization(player, storedItem);
            }
        }
    }

    private void PrintBlacklistedItemSlips(StorageComponent boxStorage, Entity<SafetyDepositConsoleComponent> console)
    {
        var toPrint = new HashSet<EntProtoId>();

        void CheckItem(EntityUid item)
        {
            if (TryComp<SafetyDepositBoxBlacklistComponent>(item, out var slip) && slip.PrintOut != null)
                toPrint.Add(slip.PrintOut.Value);

            if (!_containerManagerQuery.TryComp(item, out var containerManager))
                return;

            foreach (var (_, container) in containerManager.Containers)
            {
                foreach (var contained in container.ContainedEntities)
                {
                    CheckItem(contained);
                }
            }
        }

        foreach ((var item, _) in boxStorage.StoredItems)
        {
            CheckItem(item);
        }

        foreach (var protoId in toPrint)
        {
            SpawnAtPosition(protoId, console.Owner.ToCoordinates());
        }

        if (toPrint.Count > 0)
            _audio.PlayPvs(console.Comp.PrintSound, console.Owner);
    }
    // Triad end

    [SubscribeLocalEvent]
    private void OnWithdraw(EntityUid uid, SafetyDepositConsoleComponent component, SafetyDepositWithdrawMessage args)
    {
        if (args.Actor is not { Valid: true } player)
            return;

        if (!TryComp<ActorComponent>(player, out var actor))
            return;

        var userId = actor.PlayerSession.UserId;
        if (!_prefsManager.TryGetCachedPreferences(userId, out var prefs))
            return;

        var characterIndex = prefs.SelectedCharacterIndex;

        RunBoxAction(uid, component, player, userId.UserId, () => WithdrawBoxAsync(uid, component, player, userId.UserId, characterIndex, args.BoxId)); // Triad
    }

    [SubscribeLocalEvent]
    private void OnReclaim(EntityUid uid, SafetyDepositConsoleComponent component, SafetyDepositReclaimMessage args)
    {
        if (args.Actor is not { Valid: true } player)
            return;

        if (!TryComp<ActorComponent>(player, out var actor))
            return;

        var userId = actor.PlayerSession.UserId;
        if (!_prefsManager.TryGetCachedPreferences(userId, out var prefs))
            return;

        var characterIndex = prefs.SelectedCharacterIndex;

        RunBoxAction(uid, component, player, userId.UserId, () => ReclaimBoxAsync(uid, component, player, userId.UserId, characterIndex, args.BoxId)); // Triad
    }

    private async Task ReclaimBoxAsync(
        EntityUid consoleUid,
        SafetyDepositConsoleComponent component,
        EntityUid player,
        Guid userId,
        int characterIndex,
        Guid boxId)
    {
        // Get box from database
        var box = await _dbManager.GetSafetyDepositBox(boxId);

        if (box == null)
        {
            ConsolePopup(player, Loc.GetString("safety-deposit-popup-not-found")); // Triad
            PlayDenySound(consoleUid, component);
            return;
        }

        // Verify ownership
        if (box.OwnerUserId != userId || box.CharacterIndex != characterIndex)
        {
            ConsolePopup(player, Loc.GetString("safety-deposit-popup-not-owner")); // Triad
            PlayDenySound(consoleUid, component);
            return;
        }

        // Verify box is actually lost (withdrawn in previous round with no items)
        bool isLost = box.LastWithdrawn.HasValue &&
                      box.LastWithdrawnRoundId.HasValue &&
                      box.LastWithdrawnRoundId.Value != _gameTicker.RoundId &&
                      box.Items.Count == 0;

        if (!isLost)
        {
            ConsolePopup(player, Loc.GetString("safety-deposit-popup-not-lost")); // Triad
            PlayDenySound(consoleUid, component);
            return;
        }

        // Triad: removed, not atomic
        // // Delete the database record
        // await _dbManager.DeleteSafetyDepositBox(boxId);
        //
        // // Create a new database record for the replacement box
        // var newBox = await _dbManager.PurchaseSafetyDepositBox(
        //     userId,
        //     characterIndex,
        //     MetaData(player).EntityName,
        //     box.ProtoId
        // );
        // End Triad
        // Triad start : replace the record in one transaction
        var newBox = await ReissueBox(boxId, userId, MetaData(player).EntityName, _gameTicker.RoundId);
        if (newBox == null)
        {
            ConsolePopup(player, Loc.GetString("safety-deposit-popup-not-lost")); // Triad
            PlayDenySound(consoleUid, component);
            return;
        }

        if (TerminatingOrDeleted(player))
            return;
        // Triad end

        // Spawn a new empty physical box
        string prototypeId = box.ProtoId;

        var boxEntity = Spawn(prototypeId, Transform(player).Coordinates);
        var boxComp = EnsureComp<SafetyDepositBoxComponent>(boxEntity);
        boxComp.BoxId = newBox.BoxId;
        boxComp.OwnerId = userId;
        boxComp.CharacterIndex = characterIndex;
        boxComp.OwnerName = MetaData(player).EntityName;
        Dirty(boxEntity, boxComp);

        // Mark the box as withdrawn in the current round (since we're giving them a physical box)
        await _dbManager.ClearSafetyDepositBoxItems(newBox.BoxId, _gameTicker.RoundId);

        // Restore nickname if one was saved
        if (!string.IsNullOrEmpty(box.Nickname))
        {
            _label.Label(boxEntity, box.Nickname);
        }

        // Try to put it in player's hands
        if (!_hands.TryPickupAnyHand(player, boxEntity))
        {
            _transform.SetLocalRotation(boxEntity, Angle.Zero);
        }

        ConsolePopup(player, Loc.GetString("safety-deposit-popup-reclaimed")); // Triad
        PlayConfirmSound(consoleUid, component);

        _adminLogger.Add(LogType.Action, LogImpact.Medium,
            $"{ToPrettyString(player):actor} reclaimed lost safety deposit box {boxId}");

        // UpdateUI(consoleUid, component, player); // Triad: removed, RunBoxAction refreshes
    }

    // Triad : add OnRemove function, to remove not needed boxes
    [SubscribeLocalEvent]
    private void OnRemove(EntityUid uid, SafetyDepositConsoleComponent component, SafetyDepositRemoveMessage args)
    {
        if (args.Actor is not { Valid: true } player)
            return;

        if (!TryComp<ActorComponent>(player, out var actor))
            return;

        var userId = actor.PlayerSession.UserId;
        if (!_prefsManager.TryGetCachedPreferences(userId, out var prefs))
            return;

        var characterIndex = prefs.SelectedCharacterIndex;

        RunBoxAction(uid, component, player, userId.UserId, () => RemoveBoxAsync(uid, component, player, userId.UserId, characterIndex, args.BoxId)); // Triad
    }

    private async Task RemoveBoxAsync(
        EntityUid consoleUid,
        SafetyDepositConsoleComponent component,
        EntityUid player,
        Guid userId,
        int characterIndex,
        Guid boxId)
    {
        // Get box from database
        var box = await _dbManager.GetSafetyDepositBox(boxId);

        if (box == null)
        {
            ConsolePopup(player, Loc.GetString("safety-deposit-popup-not-found")); // Triad
            PlayDenySound(consoleUid, component);
            return;
        }

        // Verify ownership
        if (box.OwnerUserId != userId || box.CharacterIndex != characterIndex)
        {
            ConsolePopup(player, Loc.GetString("safety-deposit-popup-not-owner")); // Triad
            PlayDenySound(consoleUid, component);
            return;
        }

        // Check if box is deposited (in database) OR lost (withdrawn in previous round with no items)
        // Box CAN be removed if:
        // - It's deposited (IsDeposited = true) - items are safely in database
        // - It's lost (withdrawn in previous round, no items) - box is missing
        // Box CANNOT be removed if:
        // - It's "in world" (withdrawn in current round, not deposited back)

        bool isDeposited;
        if (!box.LastWithdrawn.HasValue)
            isDeposited = true;
        else if (box.LastWithdrawnRoundId.HasValue && box.LastWithdrawnRoundId.Value != _gameTicker.RoundId)
        {
            // Withdrawn in a previous round - lost regardless of items
            isDeposited = false;
        }
        else
        {
            // Withdrawn in current round - deposited only if it has items
            isDeposited = box.Items.Count > 0;
        }

        bool isLost = box.LastWithdrawn.HasValue &&
                      box.LastWithdrawnRoundId.HasValue &&
                      box.LastWithdrawnRoundId.Value != _gameTicker.RoundId &&
                      box.Items.Count == 0;

        if (!isDeposited && !isLost)
        {
            ConsolePopup(player, Loc.GetString("safety-deposit-popup-in-world")); // Triad
            PlayDenySound(consoleUid, component);
            return;
        }

        // Delete the database record
        await _dbManager.DeleteSafetyDepositBox(boxId);

        ConsolePopup(player, Loc.GetString("safety-deposit-popup-removed")); // Triad
        PlayConfirmSound(consoleUid, component);

        _adminLogger.Add(LogType.Action, LogImpact.Medium,
            $"{ToPrettyString(player):actor} removed safety deposit box {boxId}");

        // UpdateUI(consoleUid, component, player); // Triad: removed, RunBoxAction refreshes
    }

    private async Task WithdrawBoxAsync(
        EntityUid consoleUid,
        SafetyDepositConsoleComponent component,
        EntityUid player,
        Guid userId,
        int characterIndex,
        Guid boxId)
    {
        // Get box from database
        var box = await _dbManager.GetSafetyDepositBox(boxId);

        if (box == null)
        {
            ConsolePopup(player, Loc.GetString("safety-deposit-popup-not-found")); // Triad
            PlayDenySound(consoleUid, component);
            return;
        }

        Log.Debug($"WithdrawBoxAsync: Retrieved box {boxId} with {box.Items.Count} items from database"); // Triad

        // Verify ownership
        if (box.OwnerUserId != userId || box.CharacterIndex != characterIndex)
        {
            ConsolePopup(player, Loc.GetString("safety-deposit-popup-not-owner")); // Triad
            PlayDenySound(consoleUid, component);
            return;
        }

        // Triad start : claim the box before spawning so its items can't be duplicated
        if (!await TryClaimStoredBox(consoleUid, component, player, box))
            return;
        // Triad end

        // Spawn the physical box (use stored box size to determine prototype);

        var boxEntity = Spawn(box.ProtoId, Transform(player).Coordinates);
        var boxComp = EnsureComp<SafetyDepositBoxComponent>(boxEntity);
        boxComp.BoxId = box.BoxId;
        boxComp.OwnerId = userId;
        boxComp.CharacterIndex = characterIndex;
        // Use current character name instead of stored name in case they changed it
        boxComp.OwnerName = MetaData(player).EntityName;
        Dirty(boxEntity, boxComp);

        // Restore nickname if one was saved
        if (!string.IsNullOrEmpty(box.Nickname))
        {
            _label.Label(boxEntity, box.Nickname);
            Log.Debug($"Restored box nickname: {box.Nickname}"); // Triad
        }

        // Deserialize and spawn items into the box
        if (_storageQuery.TryComp(boxEntity, out var storageComp))
        {
            foreach (var itemData in box.Items)
            {
                try
                {
                    using var reader = new StringReader(itemData.EntityData);
                    if (!_loader.TryLoadEntity(reader, "safety deposit box", out var entity))
                    {
                        AlertItemLoss(player, boxId, null, "withdraw: TryLoadEntity failed (item data could not be loaded)");

                        continue;
                    }

                    var itemEntity = entity.Value.Owner;
                    // Mark item as having been stored in a deposit box
                    EnsureComp<SafetyDepositStoredComponent>(itemEntity);
                    TryComp<ItemComponent>(itemEntity, out var entityComp);
                    Entity<ItemComponent?> insertEnt = (itemEntity, entityComp);
                    Entity<StorageComponent?> storage = (boxEntity, storageComp);

                    RecursiveItemInitialization(player, itemEntity); // Triad

                    if (TryComp<ItemStorageLocationComponent>(itemEntity, out var locationComp)
                        && _storage.InsertAt(storage, insertEnt, locationComp.ItemLocation, out _, playSound: false))
                    {
                        continue;
                    }

                    // Insert into storage
                    // If it can't be inserted into storage, drop it
                    if (!_storage.Insert(boxEntity, itemEntity, out _, storageComp: storageComp, playSound: false))
                    {
                        var targetCoords = boxEntity.ToCoordinates();
                        _transform.SetCoordinates(itemEntity, targetCoords);
                        AlertItemLoss(player, boxId, itemEntity, "withdraw: no storage space, item dropped on the floor");
                    }
                    // Storage's OnEntInserted force-removes the item when no grid space is free while Insert still
                    // returns true, so verify the item is really still inside the box.
                    else if (!_container.TryGetContainingContainer((itemEntity, null, null), out var held)
                             || held.Owner != boxEntity)
                    {
                        AlertItemLoss(player, boxId, itemEntity, "withdraw: item was ejected from the box (no free slot)");
                    }

                }
                catch (Exception ex)
                {
                    AlertItemLoss(player, boxId, null, $"withdraw: exception {ex.GetType().Name}");
                    Log.Error($"Failed to deserialize item from safety deposit box {boxId}: {ex}");
                }
            }

            PrintBlacklistedItemSlips(storageComp, (consoleUid, component)); // Triad
        }
        else
        {
            Log.Error($"Box entity {boxEntity} has no StorageComponent!");
        }

        // Triad: removed, cleared in TryClaimStoredBox before spawning
        // // Clear items from database
        // await _dbManager.ClearSafetyDepositBoxItems(boxId, _gameTicker.RoundId);
        // End Triad

        // Try to put it in player's hands or place it near them
        if (!_hands.TryPickupAnyHand(player, boxEntity))
        {
            _transform.SetLocalRotation(boxEntity, Angle.Zero);
        }

        ConsolePopup(player, Loc.GetString("safety-deposit-popup-withdrawn")); // Triad
        PlayConfirmSound(consoleUid, component);

        _adminLogger.Add(LogType.Action, LogImpact.Medium,
            $"{ToPrettyString(player):actor} withdrew safety deposit box {boxId} with {box.Items.Count} items");

        // UpdateUI(consoleUid, component, player); // Triad: removed, RunBoxAction refreshes
    }
    // triad start
    /// <summary>
    /// Raises an Extreme-impact admin log (shown as an admin alert) when a safety deposit box item is lost,
    /// dropped or fails to save/load. THIS ERROR SHOULD NOT BE RAISED FOR NORMAL BEHAVIOR, ONLY FOR UNEXPECTED FAILURES. It is expected that some items may be dropped if the box is full or the item cannot be inserted into storage.
    /// </summary>
    private void AlertItemLoss(EntityUid player, Guid? boxId, EntityUid? item, string reason)
    {
        var itemText = item is { } i && Exists(i) ? ToPrettyString(i) : "unknown item";
        _adminLogger.Add(LogType.Action, LogImpact.Medium,
            $"SAFETY DEPOSIT BOX ITEM LOSS. System error: {ToPrettyString(player):actor}, box {boxId}, {itemText} - {reason}");
        _chat.SendAdminAlert(player, $"Safety deposit box item fault detected. Check admin logs: box {boxId}, {itemText} - {reason}");
    }
    // triad end
    private void OnSlotChanged(EntityUid uid, SafetyDepositConsoleComponent component, ContainerModifiedMessage args)
    {
        // Update UI for anyone who has this console's UI open
        foreach (var actor in _uiSystem.GetActors(uid, SafetyDepositConsoleUiKey.Key))
        {
            UpdateUI(uid, component, actor);
        }
    }

    private void PlayDenySound(EntityUid uid, SafetyDepositConsoleComponent component)
    {
        _audio.PlayPvs(component.ErrorSound, uid);
    }

    private void PlayConfirmSound(EntityUid uid, SafetyDepositConsoleComponent component)
    {
        _audio.PlayPvs(component.ConfirmSound, uid);
    }

    private void ConsolePopup(EntityUid actor, string text)
    {
        _popup.PopupEntity(text, actor, actor);
    }

    public bool HasActiveDepositBoxInWorld(EntityUid actor, out List<EntityUid> box)
    {
        box = new List<EntityUid>();

        if (!TryComp<ActorComponent>(actor, out var actorComp))
            return false;

        var plrGuid = actorComp.PlayerSession.UserId.UserId;

        var query = EntityQueryEnumerator<SafetyDepositBoxComponent>();
        while (query.MoveNext(out var uid, out var comp))
        {
            if (comp.OwnerId == plrGuid)
                box.Add(uid);
        }

        return box.Count > 0;
    }
}
