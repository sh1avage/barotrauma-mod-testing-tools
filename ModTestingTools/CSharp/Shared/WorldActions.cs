#nullable enable
using System.Collections.Generic;
using System.Linq;
using Barotrauma;

namespace ModTestingTools
{
    /// <summary>
    /// Actions the game has no console command for, done where the world is simulated (single player or server).
    /// On a server the hulls' new water and fire state is sent to the players right away (Hull.CreateStatusEvent).
    /// </summary>
    internal static class WorldActions
    {
        /// <summary>Hulls of the player submarines (and whatever is docked to them under the same team).</summary>
        private static bool IsPlayerHull(Hull hull) =>
            hull.Submarine is { TeamID: CharacterTeamType.Team1 or CharacterTeamType.Team2 };

        public static int DrainWater(CommandContext ctx, bool quiet = false)
        {
            int count = 0;
            foreach (Hull hull in Hull.HullList)
            {
                if (!IsPlayerHull(hull) || hull.IsWetRoom || hull.WaterVolume <= 0.0f) { continue; }
                hull.WaterVolume = 0.0f;
                SendHull(hull);
                count++;
            }
            if (!quiet) { ctx.Info(Loc.T($"Drained water from {count} rooms.", $"Вода откачана из помещений: {count}.")); }
            return count;
        }

        public static int ExtinguishFires(CommandContext ctx, bool quiet = false)
        {
            int count = 0;
            foreach (Hull hull in Hull.HullList)
            {
                if (!IsPlayerHull(hull) || hull.FireSources.Count == 0) { continue; }
                foreach (FireSource fire in hull.FireSources.ToList())
                {
                    fire.Remove();
                    count++;
                }
                SendHull(hull);
            }
            if (!quiet) { ctx.Info(Loc.T($"Put out {count} fires.", $"Потушено очагов огня: {count}.")); }
            return count;
        }

        /// <summary>The game's own fixhulls, fixitems and oxygen (run here, where the world is simulated), then water and fire.</summary>
        public static void FullRepair(CommandContext ctx)
        {
            // Structure.SetDamage ignores every change, repairs included, on a sub in god mode: lift it for "fixhulls".
            List<Submarine> godModeSubs = Submarine.Loaded.Where(s => s.GodMode).ToList();
            foreach (Submarine sub in godModeSubs) { sub.GodMode = false; }
            try
            {
                DebugConsole.ExecuteCommand("fixhulls");
            }
            finally
            {
                foreach (Submarine sub in godModeSubs) { sub.GodMode = true; }
            }
            DebugConsole.ExecuteCommand("fixitems");
            DebugConsole.ExecuteCommand("oxygen");
            int water = DrainWater(ctx, quiet: true);
            int fires = ExtinguishFires(ctx, quiet: true);
            ctx.Info(Loc.T(
                $"Submarine fully repaired: walls, items, oxygen; water drained from {water} rooms, {fires} fires put out.",
                $"Подлодка полностью отремонтирована: стены, предметы, кислород; вода откачана из {water} помещений, потушено очагов: {fires}."));
        }

        private static void SendHull(Hull hull)
        {
#if SERVER
            hull.CreateStatusEvent();
#endif
        }
    }
}
