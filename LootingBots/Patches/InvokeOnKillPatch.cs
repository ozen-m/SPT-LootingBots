using System.Reflection;
using EFT;
using EFT.Ballistics;
using SPTushonka.Reflection.Patching;

namespace LootingBots.Patches;

/// <summary>
/// Used in prioritizing looting corpses killed by a bot
/// </summary>
public class InvokeOnKillPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(LocalPlayer).GetMethod(nameof(LocalPlayer.OnBeenKilledByAggressor));
    }

    [PatchPostfix]
    protected static void Postfix(LocalPlayer __instance, IPlayer aggressor, DamageInfo damageInfo)
    {
        // Skip if the aggressor is a human player
        var aggressorBotOwner = aggressor.AIData?.BotOwner;
        if (aggressorBotOwner == null)
        {
            return;
        }

        // Call KillTarget where OnKillTarget invokes which we can subscribe to,
        // where the aggressor's loot finder will prioritize the victim's corpse
        aggressorBotOwner.BotPersonalStats.KillTarget(__instance.ProfileId, damageInfo);
    }
}
