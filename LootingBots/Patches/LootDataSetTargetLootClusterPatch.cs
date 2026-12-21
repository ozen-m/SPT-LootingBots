using System.Reflection;
using SPTushonka.Reflection.Patching;

namespace LootingBots.Patches;

public class LootDataSetTargetLootClusterPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(PatrolLootPointsData).GetMethod(nameof(PatrolLootPointsData.SetTargetLootCluster));
    }

    [PatchPrefix]
    public static bool PatchPrefix()
    {
        return false;
    }
}
