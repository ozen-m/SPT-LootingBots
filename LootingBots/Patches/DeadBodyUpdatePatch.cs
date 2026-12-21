using System.Reflection;
using SPTushonka.Reflection.Patching;

namespace LootingBots.Patches;

/// <summary>
/// Runs in layers <see cref="PatrolActionsLayer"/> and <see cref="FollowerPatrolLayer"/>.
/// Won't run in Utility peace anymore since layer is removed, but still runs in PatrolFollower.
/// </summary>
public class DeadBodyUpdatePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(BotDeadBodyWork).GetMethod(nameof(BotDeadBodyWork.UpdateCheck));
    }

    [PatchPrefix]
    public static bool PatchPrefix()
    {
        return false;
    }
}
