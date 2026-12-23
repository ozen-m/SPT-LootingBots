using System.Runtime.CompilerServices;
using BepInEx.Unity.IL2CPP;
using EFT;
using EFT.InventoryLogic;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using Fika.Core.Networking.LiteNetLib;
using Fika.Core.Networking.Packets.Player;
using Version = SemanticVersioning.Version;

namespace LootingBots.Utilities;

public static class FikaHandler
{
    private static readonly Version _minimumVersion = new(3, 0, 0);

    public static bool IsPresent { get; private set; }
    public static bool CanUseInterop { get; private set; }

    public static void Init()
    {
        IsPresent = IL2CPPChainloader.Instance.Plugins.TryGetValue("com.fika.core", out var pluginInfo);
        if (IsPresent && pluginInfo!.Metadata.Version >= _minimumVersion)
        {
            LootingBots.LootLog.LogInfo("Initializing Fika compatibility");

            CanUseInterop = true;
        }
    }

    public static void TrySendAmmoAddedPacket(Player player, Item item)
    {
        if (!CanUseInterop)
        {
            return;
        }

        SendItemAddedPacket(player, item);
    }

    // Keep Fika type resolution behind the runtime check on solo clients.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void SendItemAddedPacket(Player player, Item item)
    {
        if (player is not FikaBot fikaBot)
        {
            return;
        }

        var packet = new SpawnItemInInventoryPacket
        {
            NetId = fikaBot.NetId,
            ItemId = item.Id,
            TemplateId = item.TemplateId,
            Amount = item.StackObjectsCount,
            ItemAddress = item.Parent,
        };
        FikaGlobals.NetworkManager.SendData(ref packet, DeliveryMethod.ReliableOrdered);
    }
}
