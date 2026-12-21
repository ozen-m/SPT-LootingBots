using System.Reflection;
using EFT;
using LootingBots.Components;
using LootingBots.Utilities;
using SPTushonka.Reflection.Patching;
using Object = UnityEngine.Object;

namespace LootingBots.Patches;

public class RemoveLootingBrainPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(BotSpawner).GetMethod(nameof(BotSpawner.BotDied));
    }

    [PatchPrefix]
    private static void PatchPrefix(BotOwner bot)
    {
        if (bot.GetPlayer.TryGetComponent<LootingBrain>(out var lootingBrain))
        {
            Object.Destroy(lootingBrain);
        }
        else if (BotHasLootingLayer(bot))
        {
            LootingBots.LootLog.LogError($"Could not destroy LootingBrain for {bot.name}");
        }

        if (bot.GetPlayer.TryGetComponent<LootFinder>(out var lootFinder))
        {
            Object.Destroy(lootFinder);
        }
        else if (BotHasLootingLayer(bot))
        {
            LootingBots.LootLog.LogError($"Could not destroy LootFinder for {bot.name}");
        }

        if (LootingBots.LootLog.DebugEnabled)
        {
            LootingBots.LootLog.LogDebug($"Cleanup on LB components for {bot.name}");
        }

        ActiveBotCache.Remove(bot);
    }

    private static bool BotHasLootingLayer(BotOwner botOwner)
    {
        foreach (var (_, layer) in botOwner.Brain.BaseBrain._layers)
        {
            if (layer.Name() == "Looting")
            {
                return true;
            }
        }

        return false;
    }
}
