#nullable enable
using System;
using System.Globalization;
using System.Linq;
using Barotrauma;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;

namespace ModTestingTools
{
    /// <summary>
    /// The mod's own console commands, registered on both sides with the same names and flags:
    ///  - single player: the client runs them itself;
    ///  - multiplayer: the client's copy is a normal relayed command, so DebugConsole.ExecuteCommand sends it to the
    ///    server (if the player may use it), and the server's copy runs it for that player. A server without this mod
    ///    answers "Command not found"; nothing else breaks, which is why the mod stays "not synced in multiplayer".
    /// After a change the server sends the player a state line (<see cref="StatePrefix"/>), which the panel reads to
    /// show the server's values and to know the server has the mod (the "mttstate" command asks for it).
    /// </summary>
    internal static class ModCommands
    {
        public const string StatePrefix = "[MTT] state";

        private static readonly string[] Multipliers = { "0.25", "0.5", "1", "2", "5", "10", "20" };

        public static void Register(IDebugConsole console)
        {
            Add(console, "dummy|spawndummy",
                "dummy [creature/job] [cursor/near/inside/outside]: spawns a training dummy, a creature with its AI off that stays in place. Defaults: Crawler, at the cursor.",
                cheat: true, changesState: false, Dummies.SpawnCommand,
                () => new[]
                {
                    CharacterPrefab.Prefabs.Select(p => p.Identifier.Value).Concat(JobPrefab.Prefabs.Select(j => j.Identifier.Value)).OrderBy(s => s).ToArray(),
                    new[] { "cursor", "near", "inside", "outside" }
                });
            Add(console, "healdummies", "healdummies: heals (and revives) every training dummy.",
                cheat: true, changesState: false, (ctx, args) => Dummies.HealAll(ctx));
            Add(console, "removedummies", "removedummies: removes every training dummy spawned with the \"dummy\" command.",
                cheat: false, changesState: false, (ctx, args) => Dummies.RemoveAll(ctx));
            Add(console, "pindummies", "pindummies [true/false]: pin training dummies in place, or let hits push them (they stay without AI).",
                cheat: true, changesState: true, Dummies.PinCommand, () => new[] { new[] { "true", "false" } });

            Add(console, "myspeed",
                $"myspeed [{SpeedControls.CharacterMin}-{SpeedControls.CharacterMax}]: multiplies the movement speed of your character (not the game speed). No value: back to 1.",
                cheat: true, changesState: true, SpeedControls.MySpeedCommand, () => new[] { Multipliers });
            Add(console, "subspeed",
                $"subspeed [horizontal {SpeedControls.SubMin}-{SpeedControls.SubMax}] [vertical]: multiplies how fast the main submarine moves (engines and ballast), not the game speed. One value: both directions. No value: back to 1.",
                cheat: true, changesState: true, SpeedControls.SubSpeedCommand, () => new[] { Multipliers, Multipliers });
            Add(console, "subspeedpumps",
                "subspeedpumps [true/false]: the submarine's pumps (ballast and others) also pump water in and out as many times faster as the vertical submarine speed.",
                cheat: true, changesState: true, SpeedControls.PumpsCommand, () => new[] { new[] { "true", "false" } });

            Add(console, "drainwater", "drainwater: removes the water from the rooms of the player submarines.",
                cheat: true, changesState: false, (ctx, args) => WorldActions.DrainWater(ctx));
            Add(console, "extinguishfires", "extinguishfires: puts out every fire on the player submarines.",
                cheat: true, changesState: false, (ctx, args) => WorldActions.ExtinguishFires(ctx));
            Add(console, "fullrepair", "fullrepair: fixhulls + fixitems + oxygen + drainwater + extinguishfires.",
                cheat: true, changesState: false, (ctx, args) => WorldActions.FullRepair(ctx));

            Add(console, "mttstate", "mttstate: shows the state of Mod Testing Tools here (speeds, dummies); the panel uses it to see that the server has the mod.",
                cheat: false, changesState: true, (ctx, args) => { });
        }

        private static void Add(IDebugConsole console, string names, string help, bool cheat, bool changesState,
            Action<CommandContext, string[]> handler, Func<string[][]>? validArgs = null)
        {
            CommandFlags flags = cheat ? CommandFlags.IsCheat : CommandFlags.None;
#if CLIENT
            console.RegisterCommand(names, help, flags, args => Run(names, CommandContext.Local(), handler, changesState, args), validArgs);
#else
            console.RegisterCommand(names, help, flags,
                args => Run(names, CommandContext.ServerConsole(), handler, changesState, args),
                (client, cursor, args) => Run(names, CommandContext.ForClient(client, cursor), handler, changesState, args),
                validArgs);
#endif
        }

        private static void Run(string names, CommandContext ctx, Action<CommandContext, string[]> handler, bool changesState, string[] args)
        {
            // A multiplayer client never gets here for these commands (the game relays them); just in case.
            if (!ModEnv.Simulates)
            {
                ctx.Error($"{names.Split('|')[0]}: this runs on the server.");
                return;
            }
            try
            {
                handler(ctx, args);
            }
            catch (Exception e)
            {
                ctx.Error($"{names.Split('|')[0]} failed: {e.Message}");
                DebugConsole.ThrowError($"Mod Testing Tools: \"{names}\" failed", e);
            }
            if (changesState && ctx.IsRemote) { ctx.Reply(StateLine(ctx), Color.Gray); }
        }

        /// <summary>
        /// Machine-readable state for the panel: "[MTT] state myspeed=2 subh=5 … god=1 subgod=0 …". Besides the mod's own
        /// values it carries the server-side switches of the game's own commands, which a multiplayer client can't
        /// read locally (they live on the server): the player's god mode, the main sub's god mode, crew and monster AI,
        /// monster targeting restrictions (1 = players, 2 = subs), movement locks, the event manager.
        /// </summary>
        public static string StateLine(CommandContext ctx)
        {
            static int B(bool value) => value ? 1 : 0;
            return string.Format(CultureInfo.InvariantCulture,
                "{0} myspeed={1} subh={2} subv={3} pumps={4} pin={5} god={6} subgod={7} crewai={8} enemyai={9} targets={10} lockx={11} locky={12} events={13}",
                StatePrefix, SpeedControls.CharacterMultiplierFor(ctx), SpeedControls.SubHorizontal, SpeedControls.SubVertical,
                B(SpeedControls.PumpsFollowVertical), B(Dummies.Pinned),
                B(ctx.Character?.GodMode ?? false), B(Submarine.MainSub?.GodMode ?? false),
                B(!HumanAIController.DisableCrewAI), B(!EnemyAIController.DisableEnemyAI), (int)EnemyAIController.TargetingRestrictions,
                B(Submarine.LockX), B(Submarine.LockY), B(GameMain.GameSession?.EventManager?.Enabled ?? false));
        }

        public static bool TryParseMultiplier(string text, out float value) =>
            float.TryParse(text.Trim().TrimStart('x', 'X').Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);

        public static bool TryParseBool(string text, out bool value)
        {
            switch (text.Trim().ToLowerInvariant())
            {
                case "true": case "1": case "on": value = true; return true;
                case "false": case "0": case "off": value = false; return true;
                default: value = false; return false;
            }
        }
    }
}
