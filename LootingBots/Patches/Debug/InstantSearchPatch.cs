using System.Reflection;
using EFT;
using EFT.InventoryLogic.Operations;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace LootingBots.Patches.Debug;

[DebugPatch]
public class InstantSearchPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(
            typeof(Player.SinglePlayerInventoryController),
            nameof(Player.SinglePlayerInventoryController.CreateSearchOperation)
        );
    }

    [PatchPostfix]
    public static void PatchPostfix(ref SearchContentOperation __result)
    {
        if (__result is SinglePlayerSearchContentOperation operation)
        {
            operation.Instant = true;
        }
    }
}
