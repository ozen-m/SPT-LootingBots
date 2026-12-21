using System.Reflection;
using EFT;
using SPTushonka.Reflection.Patching;

namespace LootingBots.Patches;

/// <summary>
/// Runs when a player is removed as an ally/enemy in <see cref="BotsGroup"/>. <see cref="BotDeadBodyWork"/> does not run with LB.
/// </summary>
public class DeadBodyAddBodyPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(DeadBodiesController).GetMethod(nameof(DeadBodiesController.AddBody), [typeof(IPlayer)]);
    }

    [PatchPrefix]
    public static bool PatchPrefix()
    {
        return false;
    }
}
