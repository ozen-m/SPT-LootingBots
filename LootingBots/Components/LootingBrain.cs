using System.Diagnostics;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using LootingBots.Utilities;
using LootingBots.Utilities.Extensions;
using UnityEngine;

namespace LootingBots.Components;

public class LootingBrain(IntPtr pointer) : MonoBehaviour(pointer)
{
    public BotOwner BotOwner;

    // Component responsible for adding items to the bot inventory
    public LootingInventoryController InventoryController;

    // Current lootable object that the bot will try to loot
    public InteractableObject ActiveLoot;

    // Current lootable object type that the bot will try to loot
    public LootFinder.LootType ActiveLootType = LootFinder.LootType.None;

    // ActiveLoot's id for clean up
    public string ActiveLootId;

    // Final destination of the bot when moving to loot something
    public Vector3 Destination;

    // Collider.transform.position for the active lootable. Used in LOS checks to make sure bots dont loot through walls
    public Vector3 LootObjectPosition;

    // Object ids that the bot has looted or failed to reach even though a valid path exists
    public readonly HashSet<string> IgnoredLootIds = [];

    // This bot is a player scav
    public bool IsPlayerScav;

    // This bot is allowed to loot: containers, or corpses, or loose items
    public bool LootingEnabled;

    // Allows external methods to force the looting brain for a bot to be enabled regardless of performance settings
    public bool ForceBrainEnabled
    {
        get;
        set
        {
            field = value;
            if (value && ActiveBotCache.IsCacheActive)
            {
                // Run update to add it to ActiveBotCache and enable its brain (IsBrainEnabled)
                _performanceTimer = -1f;
                Update();
            }
        }
    }

    public bool IsBrainEnabled
    {
        get { return LootingEnabled && !_isDisabledForPerformance; }
    }

    public BotStats Stats
    {
        get { return InventoryController.Stats; }
    }

    public bool HasActiveLootable
    {
        get { return ActiveLootType is not LootFinder.LootType.None; }
    }

    public bool IsBotLooting
    {
        get { return LootTaskRunning || HasActiveLootable; }
    }

    public bool HasFreeSpace
    {
        get { return Stats.AvailableGridSpaces > LootUtils.RESERVED_SLOT_COUNT; }
    }

    // Boolean showing when the looting coroutine is running
    public bool LootTaskRunning { get; private set; }
    public float DistanceToLoot = float.MaxValue;

    // Delay simulating the time it takes for the UI to open and start searching a container
    public const double LootingStartDelay = 2500D;

    // Interval for the performance check to disable the looting brain
    private const float PerformanceTimerInterval = 3f;

    // Max distance from the player a bot can be before their looting brain is disabled
    private double DistanceLimit
    {
        get { return LootingBots.LimitDistanceFromPlayer.Value * LootingBots.LimitDistanceFromPlayer.Value; }
    }

    // Current distance to the player
    private float DistanceToPlayer
    {
        get
        {
            ActiveLootCache.GetClosestPlayer(BotOwner, out var distance);

            return distance;
        }
    }

    // Bot will be considered close enough to the player if the distanceLimit is 0, otherwise the distance from the player must be <= the limit
    private bool IsCloseToPlayer
    {
        get { return DistanceLimit == 0 || DistanceToPlayer <= DistanceLimit; }
    }

    private bool _isDisabledForPerformance;
    private float _performanceTimer;
    private BotLog _log;
    private TimeoutController _lootingSource;
    private Action _exitPickupStateAction;

    public void Init(BotOwner botOwner)
    {
        _log = new BotLog(LootingBots.LootLog, botOwner);
        _lootingSource = new TimeoutController();
        _exitPickupStateAction = ExitPickupState;

        BotOwner = botOwner;
        InventoryController = new LootingInventoryController(BotOwner, this);
    }

    /// <summary>
    /// Automatically called as this MonoBehaviour begins running. <br/><br/>
    ///
    /// IMPORTANT: IsPlayerScav MUST be updated after Init() because SPT changes the WildSpawnType for player Scavs after that method is called.
    /// </summary>
    public void Start()
    {
        IsPlayerScav = BotOwner.WillBeAPlayerScav();
        _performanceTimer = Time.time + PerformanceTimerInterval;
        UpdateIsLootingEnabled();
        ActiveLootCache.Init();
        ScanScheduler.Init();
        TimeoutRunner.Init();

        if (ActiveBotCache.IsCacheActive)
        {
            // If there is space in the BotCache, add the bot to the cache. Otherwise, disable the looting brain until there is space available in the cache
            if (LootingEnabled && (ForceBrainEnabled || (ActiveBotCache.IsAbleToCache && IsCloseToPlayer)))
            {
                ActiveBotCache.Add(BotOwner);
            }
            else
            {
                if (_log.WarningEnabled)
                {
                    _log.LogWarning(
                        $"Looting disabled! Enabled bots: {ActiveBotCache.Count}. Distance to player: {Math.Sqrt(DistanceToPlayer):N}. Able to loot: {LootingEnabled}."
                    );
                }

                _isDisabledForPerformance = true;
            }
        }

        _ = OnSpawnAsync();
    }

    /// <summary>
    /// LootFinder update should only be running if one of the looting settings is enabled and the bot is in an active state.
    /// </summary>
    public void Update()
    {
        if (_performanceTimer > Time.time)
        {
            return;
        }
        // The performance check should occur every 3 seconds at the minimum.
        // If the loot scan interval is faster, we should do the performance check at the loot scan interval
        _performanceTimer = Time.time + Math.Min(PerformanceTimerInterval, LootingBots.LootScanInterval.Value);

        if (BotOwner.BotState != EBotState.Active)
        {
            return;
        }

        if (ActiveBotCache.IsCacheActive)
        {
            var closeEnoughToPlayer = IsCloseToPlayer;
            // For a disabled bot to be allowed to loot they must meet the following criteria:
            // 1. The bot has been manually flagged for looting
            //              OR
            // 1. ActiveBotCache is not at capacity
            // 2. Bot is close enough to the player
            if (_isDisabledForPerformance && LootingEnabled && (ForceBrainEnabled || (ActiveBotCache.IsAbleToCache && closeEnoughToPlayer)))
            {
                ActiveBotCache.Add(BotOwner);
                _isDisabledForPerformance = false;
            }
            // For an enabled bot to become disabled they must meet the following criteria:
            // 1. The bot has not been manually flagged for looting
            // 2. BotCache is over capacity or the bot is no longer close enough to the player
            else if (
                ActiveBotCache.Has(BotOwner)
                && (!LootingEnabled || !ForceBrainEnabled && (ActiveBotCache.IsOverCapacity || !closeEnoughToPlayer))
            )
            {
                if (IsBotLooting)
                {
                    StopLooting();
                }

                ActiveBotCache.Remove(BotOwner);
                _isDisabledForPerformance = true;

                if (_log.WarningEnabled)
                {
                    _log.LogWarning(
                        $"Looting disabled! Enabled bots: {ActiveBotCache.Count}. Distance to player: {Math.Sqrt(DistanceToPlayer):N}. Able to loot: {LootingEnabled}."
                    );
                }
            }
        }
        else if (_isDisabledForPerformance)
        {
            _isDisabledForPerformance = false;
        }

        // This does not work with Fika
        // if (InventoryController.ShouldSort && IsBrainEnabled)
        // {
        //     // Sort items in tacVest for better space management
        //     var tacVest = BotOwner.InventoryController.Inventory.Equipment.GetSlot(EquipmentSlot.TacticalVest).ContainedItem as CompoundItem;
        //
        //     _ = InventoryController.SortCompoundItemAsync(tacVest);
        // }
    }

    /// <summary>
    /// Clean up the bot's inventory on spawn, then initialize LootingInventoryController.
    /// </summary>
    public async Task OnSpawnAsync()
    {
        LootTaskRunning = true;
        var token = _lootingSource.Timeout(LootingBots.LootTimeout.Value);
        try
        {
            if (LootingEnabled)
            {
                await InventoryController.CleanupInventoryAsync(token);
            }

            _lootingSource.ResetTimer();
        }
        catch (OperationCanceledException)
        {
            if (_log.WarningEnabled)
            {
                _log.LogWarning("Timed out while cleaning up inventory");
            }
        }
        catch (Exception e)
        {
            _lootingSource.ResetTimer();
            if (_log.ErrorEnabled)
            {
                _log.LogError(e.ToString());
            }
        }
        finally
        {
            InventoryController.Init();
            LootTaskRunning = false;
        }
    }

    /// <summary>
    /// Determines the looting action to take depending on the current loot type.
    /// </summary>
    public void StartLooting()
    {
        LootTaskRunning = true;
        _lootTimer.Restart();
        if (_lootingSource.IsActive)
        {
            _lootingSource.Cancel();
        }
        var token = _lootingSource.Timeout(LootingBots.LootTimeout.Value);

        if (_log.InfoEnabled)
        {
            _log.LogInfo($"Trying to loot {ActiveLoot.GetLootName()} [{ActiveLootType}]. Looted: {Stats.Looted:N0}₽");
        }

        switch (ActiveLootType)
        {
            case LootFinder.LootType.Corpse:
                _ = LootCorpseAsync(token);
                break;
            case LootFinder.LootType.Container:
                _ = LootContainerAsync(token);
                break;
            case LootFinder.LootType.Item:
                _ = LootItemAsync(token);
                break;
        }
    }

    /// <summary>
    /// Stops the loot task if running and cleans up loot from the cache
    /// </summary>
    public void StopLooting()
    {
        if (!_lootingSource.IsActive)
        {
            CleanupLoot(false);
            return;
        }
        _lootingSource.Cancel();
    }

    public void OnDestroy()
    {
        _lootingSource.Dispose();
        InventoryController.Dispose();
    }

    private readonly Stopwatch _lootTimer = new();
    private readonly List<Item> _itemsToLoot = [with(13)];

    /// <summary>
    /// Handles looting a corpse found on the map.
    /// </summary>
    private async Task LootCorpseAsync(CancellationToken token)
    {
        var isSuccessful = false;
        try
        {
            // Initialize corpse inventory equipment
            if (ActiveLoot.GetRootItem() is not InventoryEquipment corpseInventoryEquipment)
            {
                if (_log.WarningEnabled)
                {
                    _log.LogWarning($"ActiveLoot.Item for Corpse [{ActiveLoot.GetLootName()}] was not InventoryEquipment!");
                }
                return;
            }

            // Do inventory opened animation and block steering so the bot doesn't shake violently when it's too close to the corpse
            BotOwner.GetPlayer.SetInventoryOpened(true);
            BotOwner.Steering._blockSteering = true;

            await LootingTransactionController.SimulatePlayerDelayAsync(LootingStartDelay, token);

            // Get items to loot from the corpse in a priority order based off the slots
            _itemsToLoot.Clear();
            corpseInventoryEquipment.GetPriorityItems(BotOwner.InventoryController.Inventory.Equipment, _itemsToLoot);
            InventoryController.SetRootItemOwner(corpseInventoryEquipment.Owner);

            isSuccessful = await InventoryController.TryAddItemsToBotAsync(_itemsToLoot, true, token);
        }
        catch (OperationCanceledException)
        {
            HandleCancellation();
        }
        catch (Exception e)
        {
            HandleException(e);
        }
        finally
        {
            BotOwner.Steering._blockSteering = false;
            BotOwner.GetPlayer.SetInventoryOpened(false);
            OnLootTaskEnd(isSuccessful);

            if (_log.InfoEnabled)
            {
                _log.LogInfo(
                    $"Corpse loot time: {_lootTimer.ElapsedMilliseconds / 1000f:F0}s. Looted: {Stats.Looted:N0}₽. Was successful: {isSuccessful}"
                );
            }
        }
    }

    /// <summary>
    /// Handles looting a container found on the map.
    /// </summary>
    private async Task LootContainerAsync(CancellationToken token)
    {
        var isSuccessful = false;
        try
        {
            if (ActiveLoot is not LootableContainer container || container.ItemOwner?.RootItem is not { } item)
            {
                if (_log.WarningEnabled)
                {
                    _log.LogWarning("Tried to loot container but container is empty");
                }
                return;
            }

            // If a container was closed, open it before looting
            var didOpen = false;
            if (container.DoorState == EDoorState.Shut)
            {
                await BotOwner.InteractAsync(container, EInteractionType.Open, token);
                didOpen = true;
            }

            // Do inventory opened animation and block steering so the bot doesn't shake violently when it's too close to the container
            BotOwner.GetPlayer.SetInventoryOpened(true);
            BotOwner.Steering._blockSteering = true;

            await LootingTransactionController.SimulatePlayerDelayAsync(LootingStartDelay, token);

            InventoryController.SetRootItemOwner(item.Owner);

            isSuccessful = await InventoryController.LootNestedItemsAsync(item, token);

            // Close the container if the settings to close containers is checked or if the container was already opened when the bot tried to loot it
            if (isSuccessful && (LootingBots.BotsAlwaysCloseContainers.Value || !didOpen))
            {
                await BotOwner.InteractAsync(container, EInteractionType.Close, token);
            }
        }
        catch (OperationCanceledException)
        {
            HandleCancellation();
        }
        catch (Exception e)
        {
            HandleException(e);
        }
        finally
        {
            BotOwner.Steering._blockSteering = false;
            BotOwner.GetPlayer.SetInventoryOpened(false);
            OnLootTaskEnd(isSuccessful);

            if (_log.InfoEnabled)
            {
                _log.LogInfo(
                    $"Container loot time: {_lootTimer.ElapsedMilliseconds / 1000f:F0}s. Looted: {Stats.Looted:N0}₽. Was successful: {isSuccessful}"
                );
            }
        }
    }

    /// <summary>
    /// Handles looting a loose item found on the map.
    /// </summary>
    public async Task LootItemAsync(CancellationToken token)
    {
        var isSuccessful = false;
        try
        {
            var item = ActiveLoot.GetRootItem();
            if (item is null)
            {
                if (_log.WarningEnabled)
                {
                    _log.LogWarning("Trying to pick up loose item but is NULL");
                }
                return;
            }

            // Set _isInPatrol to true, this tricks SAIN to not set patrol.
            // This lets us play the pick-up animation.
            BotOwner.GetPlayer.MovementContext._isInPatrol = true;

            _itemsToLoot.Clear();
            _itemsToLoot.Add(item);
            InventoryController.SetRootItemOwner(item.Owner);

            isSuccessful = await InventoryController.TryAddItemsToBotAsync(_itemsToLoot, true, token);
            if (isSuccessful)
            {
                // Do pick up animation if we successfully looted the item
                BotOwner.GetPlayer.CurrentManagedState.Pickup(true, _exitPickupStateAction);
            }
        }
        catch (OperationCanceledException)
        {
            HandleCancellation();
        }
        catch (Exception e)
        {
            HandleException(e);
        }
        finally
        {
            BotOwner.GetPlayer.MovementContext._isInPatrol = false;
            OnLootTaskEnd(isSuccessful);

            if (_log.InfoEnabled)
            {
                _log.LogInfo(
                    $"Loose item loot time: {_lootTimer.ElapsedMilliseconds / 1000f:F0}s. Looted: {Stats.Looted:N0}₽. Was successful: {isSuccessful}"
                );
            }
        }
    }

    public void OnLootTaskEnd(bool lootingSuccessful)
    {
        _lootTimer.Stop();
        _lootingSource.ResetTimer();

        // Only ignore if looting was successful.
        CleanupLoot(lootingSuccessful);

        // The game keeps the grenade it picked for the bot until told to look again
        BotOwner.WeaponManager?.Grenades?.SetDirty();
        InventoryController.UpdateActiveWeapon();
        InventoryController.SetRootItemOwner(null);
        BotOwner.AIData.CalcPower();
        LootTaskRunning = false;
    }

    public void UpdateIsLootingEnabled()
    {
        LootingEnabled =
            LootingBots.ContainerLootingEnabled.Value.IsBotEnabled(this)
            || LootingBots.LooseItemLootingEnabled.Value.IsBotEnabled(this)
            || LootingBots.CorpseLootingEnabled.Value.IsBotEnabled(this);
    }

    /// <summary>
    /// Check to see if the object being looted has been ignored due to bad navigation, or looted already.
    ///
    /// (1.7.x) No longer checks if its in use by another bot, since it can conflict with prioritized loot.
    /// </summary>
    public bool IsLootIgnored(string lootId)
    {
        return string.IsNullOrEmpty(lootId) || IgnoredLootIds.Contains(lootId);
    }

    /// <summary>
    /// Check if the item being looted meets the loot value threshold specified in the mod settings.
    /// PMC bots use the PMC loot threshold, all other bots such as scavs, bosses, and raiders will use the scav threshold.
    /// </summary>
    public bool IsValuableEnough(Item lootItem)
    {
        var itemValue = LootingBots.ItemAppraiser.GetItemPrice(lootItem, _log);
        return InventoryController.IsValuableEnough(
            itemValue / lootItem.GetItemSize() /* Divide by slots to get price per slot */
        );
    }

    /// <summary>
    /// Adds a loot id to the list of loot items to ignore for a specific bot
    /// </summary>
    public void IgnoreLoot(string id)
    {
        IgnoredLootIds.Add(id);
    }

    /// <summary>
    /// Cleans the ActiveLoot from the active loot cache.
    /// By default, also adds the ActiveLoot to the bot's ignore list for the LootFinder to ignore.
    /// </summary>
    /// <param name="ignore">If true, adds the active loot to the bot's ignore list</param>
    public void CleanupLoot(bool ignore = true)
    {
        if (ActiveLootType == LootFinder.LootType.None)
        {
            // Nothing to clean up
            return;
        }

        if (ignore)
        {
            IgnoreLoot(ActiveLootId);
        }
        else if (ActiveLoot is Corpse corpse && BotOwner.GetPlayer != null && BotOwner.GetPlayer.TryGetComponent(out LootFinder lootFinder))
        {
            lootFinder.EnqueuePriorityCorpse(corpse.PlayerProfileID);
        }

        ActiveLootCache.Cleanup(ActiveLootId, BotOwner);
        SetLoot(null, LootFinder.LootType.None, Vector3.zero, Vector3.zero, string.Empty);
    }

    public void SetLoot(
        InteractableObject interactableObject,
        LootFinder.LootType lootType,
        Vector3 position,
        Vector3 destination,
        string lootId,
        float dist = float.MaxValue
    )
    {
        ActiveLoot = interactableObject;
        ActiveLootType = lootType;
        LootObjectPosition = position;
        Destination = destination;
        ActiveLootId = lootId;
        DistanceToLoot = dist != float.MaxValue ? dist * dist : dist;
    }

    private void ExitPickupState()
    {
        var player = BotOwner.GetPlayer;
        player.UpdateInteractionCast();
        if (player.CurrentState is PickUpState pickupState)
        {
            pickupState.Pickup(false, null);
        }
    }

    private void HandleCancellation()
    {
        if (_lootingSource.IsTimeout)
        {
            if (_log.WarningEnabled)
            {
                _log.LogWarning($"Looting interrupted due to timeout ({LootingBots.LootTimeout.Value}s)");
            }
            return;
        }

        if (_log.DebugEnabled)
        {
            _log.LogDebug("Looting interrupted");
        }
    }

    private void HandleException(Exception exception)
    {
        _log.LogError("Exception while trying to loot:");
        _log.LogError(exception.ToString());
    }
}
