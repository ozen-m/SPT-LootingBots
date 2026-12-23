using Comfort.Common;
using Diz.LanguageExtensions;
using EFT;
using EFT.InventoryLogic;
using LootingBots.Utilities;
using LootingBots.Utilities.Extensions;
using LootingBots.Utilities.Pool;
using UnityEngine;

namespace LootingBots.Components;

public class LootingTransactionController(BotOwner owner, BotLog _log) : IDisposable
{
    private const int NetworkTransactionTimeout = 5;
    private readonly TimeoutController _networkTimeout = new();

    private readonly Player _player = owner.GetPlayer;
    private readonly InventoryController _inventoryController = owner.GetPlayer.InventoryController;

    private IItemOwner _rootItemOwner;

    /// <summary>
    /// Tries to add extra spare ammo for the weapon being looted into the bot's secure container,
    /// so that the bots are able to refill their mags properly in their reload logic.
    /// </summary>
    public void AddExtraAmmo(Weapon weapon)
    {
        if (FikaHandler.IsPresent && !FikaHandler.CanUseInterop)
        {
            return;
        }

        var securedContainer = (SearchableItem)
            _inventoryController.Inventory.Equipment.GetSlot(EquipmentSlot.SecuredContainer).ContainedItem;
        if (securedContainer is null)
        {
            if (_log.WarningEnabled)
            {
                _log.LogWarning($"Could not find secured container to check extra ammo for {weapon.LocalizedName()}");
            }
            return;
        }

        // Get the weapons chamber to check
        var weaponChamber = weapon.HasChambers ? weapon.Chambers[0] : null;
        if (weaponChamber is null)
        {
            return;
        }

        // Get all ammo items in the secured container
        // then check to see if there already is ammo that meets the weapon's caliber in the secure container
        using var pooledList = Il2CppListPool<Ammo>.Get(out var bullets);
        securedContainer.GetAllItemsNonAlloc(bullets);
        foreach (var bullet in bullets)
        {
            if (weaponChamber.CanAccept(bullet))
            {
                if (_log.DebugEnabled)
                {
                    _log.LogDebug($"Already has ammo for {weapon.LocalizedName()}");
                }
                return; // Early exit as soon as a match is found
            }
        }

        // If we don't have any ammo,
        // attempt to add 10 max ammo stacks into the bot's secure container for use in the bot's internal reloading code
        if (_log.DebugEnabled)
        {
            _log.LogDebug($"Trying to add extra ammo for new weapon {weapon.LocalizedName()}");
        }

        // Try to get the current ammo used by the weapon by checking the weapon's chamber.
        // If it's empty, check the contents of the magazine.
        // If it's still empty, try to create an instance of the ammo using the Weapon's CurrentAmmoTemplate.
        var ammoToAdd =
            weaponChamber.ContainedItem
            ?? weapon.GetCurrentMagazine()?.FirstRealAmmo()
            ?? Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate(), weapon.CurrentAmmoTemplate._id, null);

        var ammoAdded = 0;
        var container = securedContainer.Grids[0]!;

        for (var i = 0; i < 10; i++)
        {
            var ammo = ammoToAdd.CloneItem();

            // Limit the stack to 60, some mods modify the max stack size to huge amounts
            ammo.StackObjectsCount = Mathf.Min(60, ammo.StackMaxSize);

            var location = container.FindFreeSpace(ammo);
            if (location is not null)
            {
                var result = container.AddItemWithoutRestrictions(ammo, location);
                if (result.Succeeded)
                {
                    ammoAdded += ammo.StackObjectsCount;
                    FikaHandler.TrySendAmmoAddedPacket(_player, ammo);
                }
                else if (_log.ErrorEnabled)
                {
                    _log.LogError($"Failed to add {ammo.LocalizedName()} to secure container: {result.Error}");
                }
            }
            else if (_log.DebugEnabled)
            {
                _log.LogDebug($"Cannot find location in secure container for {ammo.LocalizedName()}");
            }
        }

        if (ammoAdded > 0 && _log.DebugEnabled)
        {
            _log.LogDebug($"Successfully added {ammoAdded} rounds of {ammoToAdd.LocalizedName()} for new weapon {weapon.LocalizedName()}");
        }
    }

    /// <summary>
    /// Tries to find an open Slot to equip the current item to. If a slot is found, issue a move action to equip the item.
    /// </summary>
    public ValueTask<bool> TryEquipItemAsync(Item item, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();

        // Check to see if we can equip the item
        var slotAddress = _inventoryController.FindSlotToPickUp(item);
        if (slotAddress is null)
        {
            if (_log.DebugEnabled)
            {
                _log.LogDebug($"Could not find a place to equip: {item.LocalizedName()}");
            }
            return new ValueTask<bool>(false);
        }

        if (_log.DebugEnabled)
        {
            _log.LogDebug($"Equipping: {item.LocalizedName()} [place: {slotAddress.Container.ID.Localized()}]");
        }
        return new ValueTask<bool>(MoveItemAsync(item, slotAddress, token));
    }

    public ValueTask<OperationResult<MergeResult>> TryMergeItemAsync(Item item, CancellationToken token = default)
    {
        var mergeableItem = _inventoryController.FindItemToMerge(item);
        return mergeableItem is null
            ? new ValueTask<OperationResult<MergeResult>>(Error.Skip)
            : new ValueTask<OperationResult<MergeResult>>(MergeItemAsync(item, mergeableItem, token));
    }

    /// <summary>
    /// Tries to find a valid grid for the item being looted. Checks all containers currently equipped to the bot.
    /// If there is a valid grid to place the item inside, issue a merge/move action to pick up the item.
    /// </summary>
    public ValueTask<bool> TryPickupItemAsync(Item item, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();

        // Find an empty grid slot to put the item in
        var gridAddress = _inventoryController.Inventory.Equipment.FindGridToPickUpLootNonAlloc(item);
        if (gridAddress is null)
        {
            if (_log.DebugEnabled)
            {
                _log.LogDebug($"Could not find a place to pickup: {item.LocalizedName()}");
            }
            return new ValueTask<bool>(false);
        }

        if (_log.DebugEnabled)
        {
            _log.LogDebug($"Picking up: {item.LocalizedName()} [place: {gridAddress.LocalizedParentName()}]");
        }
        return new ValueTask<bool>(MoveItemAsync(item, gridAddress, token));
    }

    /// <summary>
    /// Moves an item to a specified item address
    /// </summary>
    /// <param name="location">If address is null, try to equip if a slot is available, or pickup if a grid is available</param>
    public async Task<bool> MoveItemAsync(Item item, ItemAddress location, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();

        // No address was given, try equipping or picking up
        if (location is null)
        {
            return await TryEquipItemAsync(item, token) || await TryPickupItemAsync(item, token);
        }

        if (_log.DebugEnabled)
        {
            _log.LogDebug($"Moving {item.LocalizedName()} to: {location.Container.ID.Localized()} [{location.LocalizedParentName()}]...");
        }

        await SimulatePlayerDelayAsync(token: token);

        // After the delay: the item can be loaded, merged or used up meanwhile
        if (!IsItemReachable(item))
        {
            return false;
        }

        var moveResult = ItemManipulator.Move(item, location, _inventoryController, true);
        if (moveResult.Failed)
        {
            if (_log.WarningEnabled)
            {
                _log.LogWarning(
                    $"Cannot move {item.LocalizedName()} to {location.Container.ID.Localized()} [{location.LocalizedParentName()}]. Error: {moveResult.Error}"
                );
            }
            return false;
        }

        var moveNetworkResult = await TryRunNetworkTransactionWithTimeoutAsync(moveResult);
        if (moveNetworkResult.Failed)
        {
            if (_log.ErrorEnabled)
            {
                _log.LogError(
                    $"Failed to move {item.LocalizedName()} to {location.Container.ID.Localized()} [{location.LocalizedParentName()}]. Network Error: {moveNetworkResult.Error}"
                );
            }
            return false;
        }

        if (_log.InfoEnabled)
        {
            _log.LogInfo(
                $"Moving {item.LocalizedName()} to: {location.Container.ID.Localized()} [{location.LocalizedParentName()}]...done"
            );
        }
        return true;
    }

    /// <summary>
    /// Swaps an item with another item.
    /// </summary>
    /// <param name="item">Is almost always the incoming item</param>
    /// <param name="toSwap">Is almost always the swapped out/thrown out item</param>
    public async Task<bool> SwapItemsAsync(Item item, Item toSwap, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();

        if (item.CurrentAddress is null || item.Parent is OwnerItself)
        {
            return false;
        }

        if (_log.DebugEnabled)
        {
            _log.LogDebug($"Swapping {item.LocalizedName()} with {toSwap.LocalizedName()}...");
        }

        await SimulatePlayerDelayAsync(token: token);

        if (!IsItemReachable(item) || toSwap.CurrentAddress is null)
        {
            return false;
        }

        var swapResult = ItemManipulator.Swap(item, toSwap.CurrentAddress, toSwap, item.CurrentAddress, _inventoryController, true);
        if (swapResult.Failed)
        {
            if (_log.DebugEnabled && swapResult.Error is not (Slot.ConflictingItemError or Slot.ItemFiltersWontAllowError))
            {
                _log.LogDebug($"Cannot swap {item.LocalizedName()} with {toSwap.LocalizedName()}. Error: {swapResult.Error}");
            }
            return false;
        }

        var swapNetworkResult = await TryRunNetworkTransactionWithTimeoutAsync(swapResult);
        if (swapNetworkResult.Failed)
        {
            if (_log.ErrorEnabled)
            {
                _log.LogError(
                    $"Failed to swap {item.LocalizedName()} with {toSwap.LocalizedName()}. Network Error: {swapNetworkResult.Error}"
                );
            }
            return false;
        }

        if (_log.InfoEnabled)
        {
            _log.LogInfo($"Swapping {item.LocalizedName()} with {toSwap.LocalizedName()}...done");
        }
        return true;
    }

    /// <summary>
    /// Attempts to merge an item stack with another specified item stack.
    /// </summary>
    public async Task<OperationResult<MergeResult>> MergeItemAsync(Item toMove, Item toItem, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();

        if (toItem is null)
        {
            if (_log.WarningEnabled)
            {
                _log.LogWarning($"Cannot merge item {toMove} to NULL target item!");
            }
            return Error.Skip;
        }

        if (_log.DebugEnabled)
        {
            _log.LogDebug(
                $"Merging {toMove.LocalizedName()} (Stack Size: {toMove.StackObjectsCount}) with: {toItem.LocalizedName()} (Stack Size: {toItem.StackObjectsCount})..."
            );
        }

        await SimulatePlayerDelayAsync(token: token);

        if (!IsItemReachable(toMove) || toItem.CurrentAddress is null)
        {
            return Error.Skip;
        }

        var mergeResult = ItemManipulator.Merge(toMove, toItem, _inventoryController, true);
        if (mergeResult.Failed)
        {
            if (_log.ErrorEnabled)
            {
                _log.LogError(
                    $"Failed to merge {toMove.LocalizedName()} (Stack Size: {toMove.StackObjectsCount}) with: {toItem.LocalizedName()} (Stack Size: {toItem.StackObjectsCount}). Error: {mergeResult.Error}"
                );
            }
            return Error.Skip;
        }

        var mergeNetworkResult = await TryRunNetworkTransactionWithTimeoutAsync(mergeResult);
        if (mergeNetworkResult.Failed)
        {
            if (_log.ErrorEnabled)
            {
                _log.LogError(
                    $"Failed to merge {toMove.LocalizedName()} (Stack Size: {toMove.StackObjectsCount}) with: {toItem.LocalizedName()} (Stack Size: {toItem.StackObjectsCount}). Network Error: {mergeNetworkResult.Error}"
                );
            }
            return Error.Skip;
        }

        if (_log.InfoEnabled)
        {
            _log.LogInfo(
                $"Merged {mergeResult.Value._transferResult.Count} with: {toItem.LocalizedName()} (Stack Size: {toItem.StackObjectsCount})...done"
            );
        }
        return mergeResult;
    }

    /// <summary>
    /// Throw an item.
    /// </summary>
    public async Task<bool> ThrowItemAsync(Item toThrow, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();

        if (_log.DebugEnabled)
        {
            _log.LogDebug($"Throwing item: {toThrow.LocalizedName()}...");
        }

        await SimulatePlayerDelayAsync(token: token);

        // Items to throw are collected up front. An item used up or merged during the delay has no address, and ThrowItem throws on it
        if (!IsItemReachable(toThrow))
        {
            return false;
        }

        var promise = CallbackTaskCompletionSource.Start(token);
        _inventoryController.ThrowItem(toThrow, false, promise.ResultCallback);

        var throwResult = await promise.Task;
        if (throwResult.Failed)
        {
            if (_log.WarningEnabled)
            {
                _log.LogWarning($"Failed to throw item: {toThrow.LocalizedName()}. Error: {throwResult.Error}");
            }
            return false;
        }

        if (_log.InfoEnabled)
        {
            _log.LogInfo($"Throwing item: {toThrow.LocalizedName()}...done");
        }
        return true;
    }

    /// <summary>
    /// Try to transfer an item to another item's grid or throw
    /// </summary>
    /// <param name="transferTo">The brain's ActiveLoot Root Item</param>
    public Task<bool> TransferOrThrowItemAsync(Item toThrow, Item transferTo = null, CancellationToken token = default)
    {
        if (transferTo is null)
        {
            return ThrowItemAsync(toThrow, token);
        }

        if (_log.DebugEnabled)
        {
            _log.LogDebug($"Transferring or throwing item: {toThrow.LocalizedName()}...");
        }

        var gridAddress = transferTo.FindGridToPickUpLootNonAlloc(toThrow);
        return gridAddress is not null ? MoveItemAsync(toThrow, gridAddress, token) : ThrowItemAsync(toThrow, token);
    }

    /// <summary>
    /// Replace items by trying to swap the two items, or transfer to another item's grid, or throw
    /// </summary>
    public async Task<bool> ReplaceItemAsync(Item toKeep, Item toThrow, Item transferTo = null, CancellationToken token = default)
    {
        if (_log.DebugEnabled)
        {
            _log.LogDebug($"Trying to replace {toThrow.LocalizedName()} with {toKeep.LocalizedName()}...");
        }

        if (await SwapItemsAsync(toKeep, toThrow, token))
        {
            return true;
        }

        if (toThrow.CurrentAddress is null)
        {
            return false;
        }

        // Validate that we can move toKeep to a new address in toThrow's container before transferring/throwing toThrow
        var container = toThrow.Parent.Container;
        var removeResult = ItemManipulator.Remove(toThrow, _inventoryController, false);

        if (!container.TryFindLocationForItem(toKeep, out var address))
        {
            removeResult.Value?.RollBack();

            if (_log.DebugEnabled)
            {
                _log.LogDebug(
                    $"Failed to replace {toThrow.LocalizedName()} with {toKeep.LocalizedName()}. Error: No valid location in {container} for {toKeep.LocalizedName()}"
                );
            }
            return false;
        }

        // Check if we can move to the new address
        var moveResult = ItemManipulator.Move(toKeep, address, _inventoryController, true);

        // Rollback removal since we didn't simulate
        removeResult.Value?.RollBack();

        if (moveResult.Failed)
        {
            if (_log.DebugEnabled)
            {
                _log.LogDebug($"Failed to replace {toThrow.LocalizedName()} with {toKeep.LocalizedName()}. Error: {moveResult.Error}");
            }
            return false;
        }

        return await TransferOrThrowItemAsync(toThrow, transferTo, token) && await MoveItemAsync(toKeep, address, token);
    }

    /// <summary>
    /// Try to run network transaction with timeout.
    ///
    /// For some reason <see cref="InventoryController.TryRunNetworkTransaction"/>
    /// runs indefinitely when moving the bot's active weapon around.
    /// Circumvent it by checking if the operation was successful after a timeout.
    /// </summary>
    public Task<IResult> TryRunNetworkTransactionWithTimeoutAsync(OperationResult operationResult)
    {
        if (operationResult.Failed)
        {
            return Task.FromResult<IResult>(new FailedResult(operationResult.Error!.ToString()));
        }
        if (operationResult.Value.CanExecute(_inventoryController))
        {
            return RunNetworkTransactionWithTimeoutAsync(operationResult);
        }
        return Task.FromResult<IResult>(new FailedResult("InventoryController cannot execute this operation"));
    }

    /// <summary>
    /// A modified <see cref="InventoryController.RunNetworkTransaction"/> that includes a timeout
    /// </summary>
    private async Task<IResult> RunNetworkTransactionWithTimeoutAsync(OperationResult operationResult)
    {
        var timeoutToken = _networkTimeout.Timeout(NetworkTransactionTimeout);
        var callbackSource = CallbackTaskCompletionSource.Start(timeoutToken);

        var operation = _inventoryController.ConvertOperationResultToOperation(operationResult.Value);
        _inventoryController.Execute(operation, callbackSource.ResultCallback);

        try
        {
            var result = await callbackSource.Task;
            _networkTimeout.ResetTimer();
            return result;
        }
        catch (OperationCanceledException)
        {
            if (operation.Status is EOperationStatus.Succeeded)
            {
                return SuccessfulResult.New;
            }
            operation.Dispose();
            return new FailedResult($"Timed out on network transaction, operation status: {operation.Status}");
        }
        catch (Exception)
        {
            _networkTimeout.ResetTimer();
            throw;
        }
    }

    /// <summary>
    /// Simulate decisions while looting by performing a delay.
    /// </summary>
    public static Task SimulatePlayerDelayAsync(double delay = -1D, CancellationToken token = default)
    {
        if (delay < 0D)
        {
            delay = LootingBots.TransactionDelay.Value;
        }

        return Task.Delay(TimeSpan.FromMilliseconds(delay), token);
    }

    /// <summary>
    /// Sets owner which <see cref="IsItemReachable"/> checks for.
    /// </summary>
    public void SetRootItemOwner(IItemOwner rootItemOwner)
    {
        _rootItemOwner = rootItemOwner;
    }

    /// <summary>
    /// Check if a bot can reach this item:
    ///   1. The item is owned by the owner of the root item the bot is looting
    ///   2. The bot owns the item (e.g. for secondary to main weapon swaps)
    ///   3. The item is a <see cref="EFT.Interactive.LootItem"/> in the world, which everyone can access
    /// </summary>
    private bool IsItemReachable(Item item)
    {
        // Not in any container anymore: loaded, merged or used up
        if (item.CurrentAddress is null)
        {
            if (_log.DebugEnabled)
            {
                _log.LogDebug($"Cannot reach {item.LocalizedName()} [no longer in any container]");
            }
            return false;
        }

        var itemOwner = item.Owner;
        if (itemOwner == _rootItemOwner)
        {
            return true;
        }
        if (ReferenceEquals(itemOwner, _inventoryController))
        {
            return true;
        }
        if (Singleton<GameWorld>.Instance.LootItems.ContainsKey(item.Id.GetHashCode())) // Key is LootItem.GetNetId()
        {
            return true;
        }

        if (_log.DebugEnabled)
        {
            _log.LogDebug($"Cannot reach {item.LocalizedName()} [with owner: {itemOwner}, location: {item.Parent}]");
        }
        return false;
    }

    public void Dispose()
    {
        _networkTimeout.Dispose();
    }
}
