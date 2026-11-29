#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using FarseerPhysics;
using Microsoft.Xna.Framework;

namespace ModTestingTools
{
    /// <summary>
    /// Server self-test, run by tools/selftest.py on a private headless dedicated server (environment variable
    /// MODTESTINGTOOLS_SELFTEST=1; MODTESTINGTOOLS_DEVLOG = file for the results). Normal launches never create it.
    /// Starts a sandbox round, then runs the mod's commands through the server console and checks what they did:
    /// dummies (AI off, pinned, humans not frozen), water and fire, full repair, engine and pump stats, the drag
    /// compensation of the submarine speed (a measured velocity decay), the state line. Character speed needs a
    /// connected player and is not covered here.
    /// </summary>
    internal sealed class SelfTest
    {
        private readonly string? logPath;
        private readonly List<string> failures = new List<string>();
        private readonly IEnumerator<float> steps;
        private float wait;
        private bool done;

        private SelfTest(string? logPath)
        {
            this.logPath = logPath;
            steps = Run().GetEnumerator();
        }

        public static SelfTest? CreateIfRequested() =>
            Environment.GetEnvironmentVariable("MODTESTINGTOOLS_SELFTEST") == "1"
                ? new SelfTest(Environment.GetEnvironmentVariable("MODTESTINGTOOLS_DEVLOG"))
                : null;

        public void Update(float deltaTime)
        {
            if (done) { return; }
            wait -= deltaTime;
            if (wait > 0.0f) { return; }
            try
            {
                if (steps.MoveNext()) { wait = steps.Current; }
                else { Finish(); }
            }
            catch (Exception e)
            {
                Fail($"exception: {e}");
                Finish();
            }
        }

        private void Log(string text)
        {
            string line = $"{DateTime.Now:HH:mm:ss.fff}  {text}";
            DebugConsole.NewMessage("[MTT SELFTEST] " + text, Color.Cyan);
            if (logPath != null) { File.AppendAllText(logPath, line + Environment.NewLine); }
        }

        private void Check(bool ok, string what)
        {
            Log($"{(ok ? "ok  " : "FAIL")} {what}");
            if (!ok) { failures.Add(what); }
        }

        private void Fail(string what) => Check(false, what);

        private void Finish()
        {
            done = true;
            Log(failures.Count == 0 ? "SELFTEST PASS" : $"SELFTEST FAIL ({failures.Count}): {string.Join("; ", failures)}");
        }

        private static void Command(string command) => DebugConsole.ExecuteCommand(command);

        /// <summary>The steps; each yield is how many seconds to wait before the next one.</summary>
        private IEnumerable<float> Run()
        {
            Log("plugin initialising (self-test)");
            yield return 5.0f;

            string[] names = { "dummy", "healdummies", "removedummies", "pindummies", "myspeed", "subspeed", "subspeedpumps", "drainwater", "extinguishfires", "fullrepair", "mttstate" };
            foreach (string name in names)
            {
                Check(DebugConsole.Commands.Any(c => c.Names.Contains(name.ToIdentifier())), $"command registered: {name}");
            }

            // --- a sandbox round
            GameMain.Server.ServerSettings.AutoRestart = false;
            GameMain.NetLobbyScreen.SelectedModeIdentifier = "sandbox".ToIdentifier();
            var result = GameMain.Server.TryStartGame();
            Log($"start a sandbox round: {result}");
            float waited = 0.0f;
            while (!(ModEnv.InRound && Submarine.MainSub != null) && waited < 120.0f)
            {
                waited += 1.0f;
                yield return 1.0f;
            }
            Check(ModEnv.InRound && Submarine.MainSub != null, $"round running with a main submarine (after {waited:0}s)");
            if (Submarine.MainSub == null) { yield break; }
            Submarine sub = Submarine.MainSub;
            yield return 2.0f;

            Command("enablecheats");
            Command("godmode_mainsub");
            Check(DebugConsole.CheatsEnabled, "cheats enabled");

            // --- dummies
            // A server with no players disables every AI character (physics included) that is far from all players,
            // so hits would do nothing. An "observer" counts as a player (IsRemotePlayer) and is moved next to each
            // dummy before it is hit (Character.GetDistanceSqrToClosestPlayer).
            observer = Character.Create(CharacterPrefab.HumanSpeciesName, sub.WorldPosition, "mtt-observer",
                new CharacterInfo(CharacterPrefab.HumanSpeciesName), isRemotePlayer: true, hasAi: false);
            Check(observer != null, "an observer that counts as a player");
            Command("dummy Crawler outside");
            yield return 2.0f;
            Character? crawler = Dummies.Characters.FirstOrDefault(c => c.SpeciesName == "Crawler".ToIdentifier());
            Check(crawler != null, "dummy Crawler outside: spawned");
            if (crawler != null)
            {
                Check(crawler.AIController is { Enabled: false }, "crawler dummy: AI off");
                Check(Dummies.IsAnchored(crawler), "crawler dummy in water: pinned (anchored)");
                foreach (float step in Hits(crawler, "crawler in water, pinned", expectHeld: true)) { yield return step; }
                crawler.AddDamage(crawler.WorldPosition, new[] { AfflictionPrefab.InternalDamage.Instantiate(crawler.MaxVitality * 0.5f) }, stun: 0.0f, playSound: false);
                yield return 0.2f;
                float hurt = crawler.Vitality;
                Command("healdummies");
                yield return 0.2f;
                Check(hurt < crawler.MaxVitality && crawler.Vitality >= crawler.MaxVitality - 0.01f,
                    $"healdummies heals a hurt dummy (vitality {hurt:0} -> {crawler.Vitality:0} of {crawler.MaxVitality:0})");
            }

            // The user's case (v1.3.1 bug): a humanoid (husk) in water was not held at all.
            Command("dummy Husk outside");
            yield return 2.0f;
            Character? husk = Dummies.Characters.FirstOrDefault(c => c.SpeciesName == "Husk".ToIdentifier());
            Check(husk != null, "dummy Husk outside: spawned");
            if (husk != null)
            {
                Check(Dummies.IsAnchored(husk), "husk dummy in water: pinned (anchored)");
                foreach (float step in Hits(husk, "husk in water, pinned", expectHeld: true)) { yield return step; }
            }

            Command("dummy mechanic inside");
            yield return 2.0f;
            Character? human = Dummies.Characters.FirstOrDefault(c => c.IsHuman);
            Check(human != null, "dummy mechanic inside: spawned");
            if (human != null)
            {
                Check(human.AIController is { Enabled: false }, "human dummy: AI off");
                Check(Dummies.IsAnchored(human), "human dummy in a dry room: pinned (anchored)");
                foreach (float step in Hits(human, "human in a dry room, pinned", expectHeld: true)) { yield return step; }
                // Humans: the game keeps their bodies (dead monsters far from every player are removed at once,
                // Character.UpdateAll on a server; with no players here that is every dead monster).
                human.Kill(CauseOfDeathType.Unknown, causeOfDeathAffliction: null);
                yield return 2.0f;
                Check(human.IsDead && !human.Removed, "a killed dummy stays (no despawn)");
                Check(!Dummies.IsAnchored(human), "a dead dummy is let go (falls normally)");
                Command("healdummies");
                yield return 1.5f;
                Check(!human.IsDead && human.AIController is { Enabled: false }, "healdummies revives it, still without AI");
                Check(Dummies.IsAnchored(human), "the revived dummy is held again");
            }

            Command("pindummies false");
            yield return 0.2f;
            Check(!Dummies.Pinned && (husk == null || !Dummies.IsAnchored(husk)), "pindummies false: unpinned");
            if (husk != null)
            {
                // The same hits must move an unpinned dummy a lot, or the pinned checks above prove nothing.
                foreach (float step in Hits(husk, "husk in water, NOT pinned", expectHeld: false)) { yield return step; }
            }
            Command("pindummies true");
            yield return 0.2f;
            Check(husk == null || Dummies.IsAnchored(husk), "pindummies true: pinned again");
            Command("removedummies");
            yield return 1.0f;
            Check(Dummies.Count == 0 && (human?.Removed ?? true), "removedummies: every dummy removed");
            if (observer != null) { Entity.Spawner?.AddEntityToRemoveQueue(observer); observer = null; }

            // --- water and fire
            Hull? hull = Hull.HullList.FirstOrDefault(h => h.Submarine == sub && !h.IsWetRoom && h.Volume > 0.0f);
            Check(hull != null, "a dry room on the main sub");
            if (hull != null)
            {
                hull.WaterVolume = hull.Volume * 0.5f;
                new FireSource(hull.WorldPosition, hull);
                yield return 0.2f;
                Check(hull.WaterVolume > 0.0f && hull.FireSources.Count > 0, "water and fire placed");
                Command("drainwater");
                Command("extinguishfires");
                Check(hull.WaterVolume <= 0.0f, "drainwater: room dry");
                Check(hull.FireSources.Count == 0, "extinguishfires: no fire");
            }

            // --- full repair
            Structure? wall = Structure.WallList.FirstOrDefault(w => w.Submarine == sub && w.SectionCount > 0 && w.MaxHealth > 0.0f && !w.Indestructible);
            Check(wall != null, "a wall on the main sub");
            if (wall != null)
            {
                Command("godmode_mainsub"); // godmode would block the damage
                wall.AddDamage(0, wall.MaxHealth * 0.5f);
                Command("godmode_mainsub");
                float damaged = wall.SectionDamage(0);
                if (hull != null) { hull.WaterVolume = hull.Volume * 0.3f; }
                Command("fullrepair");
                Check(damaged > 0.0f && wall.SectionDamage(0) <= 0.0f, $"fullrepair: wall fixed (damage {damaged:0} -> {wall.SectionDamage(0):0})");
                if (hull != null) { Check(hull.WaterVolume <= 0.0f, "fullrepair: water drained"); }
            }

            // --- submarine speed: item stats
            List<Item> engines = sub.GetItems(alsoFromConnectedSubs: true).Where(i => i.GetComponent<Engine>() != null).ToList();
            List<Item> pumps = sub.GetItems(alsoFromConnectedSubs: true).Where(i => i.GetComponent<Pump>() != null).ToList();
            Log($"main sub \"{sub.Info.Name}\": {engines.Count} engines, {pumps.Count} pumps");
            Command("subspeed 5 3");
            Command("subspeedpumps true");
            yield return 0.5f;
            Check(engines.Count > 0 && engines.All(e => Math.Abs(SpeedControls.EngineStatOn(e) - 5.0f) < 0.001f), "subspeed 5 3: engines x5");
            Check(pumps.Count > 0 && pumps.All(p => Math.Abs(SpeedControls.PumpStatOn(p) - 3.0f) < 0.001f), "subspeedpumps: pumps x3");
            Check(engines.All(e => Math.Abs(e.StatManager.GetAdjustedValueMultiplicative(ItemTalentStats.EngineMaxSpeed, 1.0f) - 5.0f) < 0.001f),
                "the engine uses it (GetAdjustedValueMultiplicative)");
            string state = ModCommands.StateLine(CommandContext.ServerConsole());
            Check(state.Contains("subh=5") && state.Contains("subv=3") && state.Contains("pumps=1"), $"state line: {state}");
            // The game's own server-side switches, which a multiplayer client can only learn from this line.
            bool subGodBefore = Submarine.MainSub?.GodMode ?? false;
            Command("monstersignoreplayer");
            Command("disableenemyai");
            if (!subGodBefore) { Command("godmode_mainsub"); }
            state = ModCommands.StateLine(CommandContext.ServerConsole());
            Check(state.Contains("targets=1") && state.Contains("enemyai=0") && state.Contains("subgod=1"),
                $"state line follows the game's switches: {state}");
            Command("monstersrestoretargets");
            Command("enableenemyai");
            if (!subGodBefore) { Command("godmode_mainsub"); }
            state = ModCommands.StateLine(CommandContext.ServerConsole());
            Check(state.Contains("targets=0") && state.Contains("enemyai=1") && state.Contains($"subgod={(subGodBefore ? 1 : 0)}"),
                $"…and back: {state}");

            // --- submarine speed: drag compensation, measured. Same start speed, 0.5 s coasting, engines off.
            foreach (Item engine in engines) { if (engine.GetComponent<Engine>() is { } e) { e.Force = 0.0f; } }
            float startSpeed = 8.0f;
            sub.SubBody.Body.LinearVelocity = new Vector2(startSpeed, 0.0f);
            yield return 0.5f;
            float boostedLoss = startSpeed - sub.SubBody.Body.LinearVelocity.X;
            Command("subspeed 1");
            yield return 0.2f;
            Check(engines.All(e => SpeedControls.EngineStatOn(e) == 1.0f) && pumps.All(p => SpeedControls.PumpStatOn(p) == 1.0f), "subspeed 1: stats removed");
            sub.SubBody.Body.LinearVelocity = new Vector2(startSpeed, 0.0f);
            yield return 0.5f;
            float normalLoss = startSpeed - sub.SubBody.Body.LinearVelocity.X;
            sub.SubBody.Body.LinearVelocity = Vector2.Zero;
            Log($"speed lost in 0.5 s from {startSpeed}: normal {normalLoss:0.000}, horizontal x5 {boostedLoss:0.000}");
            Check(normalLoss > 0.05f && boostedLoss < normalLoss * 0.4f, "horizontal x5: drag reduced (theory: about 5 times less loss)");

            // --- myspeed needs a player
            Command("myspeed 2");
            Check(SpeedControls.CharacterMultiplierFor(CommandContext.ServerConsole()) == 1.0f, "myspeed from the server console: refused (no player)");

            // --- ladder climbing at x2.5 (the boost the server applies to a player's character), measured
            foreach (float step in ClimbTest(sub)) { yield return step; }
        }

        /// <summary>Knockback like a few revolver shots: an impulse on every limb, five times, with a stun (the body
        /// goes ragdoll, as when hit). Checks how far the dummy got in 1.5 s.</summary>
        private Character? observer;

        private IEnumerable<float> Hits(Character target, string what, bool expectHeld)
        {
            if (observer != null)
            {
                observer.TeleportTo(target.WorldPosition + new Vector2(300.0f, 0.0f));
                yield return 1.0f;
            }
            Check(target.Enabled, $"{what}: simulated (a player is near)");
            Vector2 before = PositionOf(target);
            for (int i = 0; i < 5; i++)
            {
                Vector2 direction = Vector2.Normalize(new Vector2(1.0f, 0.3f));
                foreach (Limb limb in target.AnimController.Limbs)
                {
                    if (limb == null || limb.IsSevered || limb.body == null) { continue; }
                    limb.body.ApplyLinearImpulse(direction * 12.0f * limb.Mass, maxVelocity: 30.0f);
                }
                target.SetStun(1.0f);
                yield return 0.1f;
            }
            yield return 1.0f;
            float moved = Vector2.Distance(before, PositionOf(target));
            Check(expectHeld ? moved < 20.0f : moved > 60.0f,
                $"{what}: moved {moved:0} px after 5 hits ({(expectHeld ? "should stay" : "should fly off")})");
        }

        /// <summary>Inside a sub: sub-local (the sub drifts on a server nobody steers). Outside: world.</summary>
        private static Vector2 PositionOf(Character character) =>
            character.Submarine == null ? character.WorldPosition : ConvertUnits.ToDisplayUnits(character.SimPosition);

        private const float ClimbWarmup = 0.4f, ClimbSeconds = 0.6f, ClimbMultiplier = 2.5f, ClimbFreeHeight = 45.0f;

        /// <summary>A human without AI climbs the tallest ladder of the main sub for <see cref="ClimbSeconds"/>,
        /// once normally and once with <see cref="SpeedControls.ApplyClimbBoost"/>; compares the heights climbed.</summary>
        private IEnumerable<float> ClimbTest(Submarine sub)
        {
            Item? ladder = sub.GetItems(alsoFromConnectedSubs: false)
                .Where(i => i.GetComponent<Ladder>() != null)
                .OrderByDescending(i => i.Rect.Height)
                .FirstOrDefault();
            Check(ladder != null, "a ladder on the main sub");
            if (ladder == null) { yield break; }
            Log($"ladder \"{ladder.Name}\": {ladder.Rect.Height} px tall");

            // The climber keeps its AI enabled but idle ("disablecrewai"): a human without AI isn't a "bot", and a
            // server disables every non-bot AI character that is far from all players (here: no players at all).
            Command("disablecrewai");
            Command("spawn mechanic inside");
            yield return 1.5f;
            Character? climber = Character.CharacterList.LastOrDefault(c => c.IsHuman && !c.IsDead && !c.Removed && !Dummies.Characters.Contains(c));
            Check(climber != null, "a human to climb");
            if (climber == null) { Command("enablecrewai"); yield break; }
            // Tall ladders go through hatches; a closed one would stop the faster climber and spoil the measurement.
            int opened = 0;
            foreach (Door door in sub.GetItems(alsoFromConnectedSubs: false).Select(i => i.GetComponent<Door>()).OfType<Door>())
            {
                if (door.IsOpen) { continue; }
                door.TrySetState(open: true, isNetworkMessage: false);
                opened++;
            }
            Log($"opened {opened} doors and hatches");
            yield return 1.0f;

            float[] climbed = new float[2];
            for (int run = 0; run < 2; run++)
            {
                float multiplier = run == 0 ? 1.0f : ClimbMultiplier;
                climber.TeleportTo(new Vector2(ladder.WorldRect.Center.X, ladder.WorldRect.Y - ladder.Rect.Height + 110.0f));
                yield return 0.5f;
                climber.SelectedSecondaryItem = ladder;
                climber.AnimController.StartClimbing();
                // Climbing speed on the free part of the ladder: the average collider velocity once the smoothed
                // movement is up to speed, and only while the climber is still well below where the plain climb
                // stopped in the first run (something in the hull above the ladder stops both runs there).
                float startY = float.NaN, time = 0.0f, sumMove = 0.0f, sumVelocity = 0.0f;
                int frames = 0;
                var skipped = new Dictionary<string, int>();
                int frame = 0;
                while (time < ClimbWarmup + ClimbSeconds)
                {
                    if (!climber.AnimController.IsClimbing) { break; }
                    // Sub-local position (the sub itself drifts on a server nobody steers).
                    float localY = ConvertUnits.ToDisplayUnits(climber.SimPosition.Y);
                    if (float.IsNaN(startY)) { startY = localY; }
                    if (climber.AnimController.movement.Y >= 0.9f && localY < startY + ClimbFreeHeight)
                    {
                        frames++;
                        sumMove += climber.AnimController.movement.Y;
                        sumVelocity += climber.AnimController.Collider.LinearVelocity.Y;
                    }
                    climber.AnimController.TargetMovement = new Vector2(0.0f, 1.0f);
                    string? why = SpeedControls.ApplyClimbBoost(climber, multiplier);
                    if (why != null) { skipped[why] = skipped.GetValueOrDefault(why) + 1; }
                    if (frame % 6 == 0)
                    {
                        Log($"    x{multiplier} t={time:0.00} y={localY:0} vel={climber.AnimController.Collider.LinearVelocity.Y:0.00} " +
                            $"move={climber.AnimController.movement.Y:0.00} {(why ?? "boosted")} ragdolled={climber.IsRagdolled} inWater={climber.AnimController.InWater}");
                    }
                    frame++;
                    time += (float)Timing.Step;
                    yield return 0.0f;
                }
                climbed[run] = frames > 0 ? sumVelocity / frames : 0.0f;
                Log($"x{multiplier}: free climbing speed {climbed[run]:0.00} sim units/s over {frames} updates; " +
                    $"enabled {climber.Enabled}, still climbing {climber.AnimController.IsClimbing}; " +
                    $"avg movement.Y {sumMove / Math.Max(frames, 1):0.00}, avg collider vel.Y {sumVelocity / Math.Max(frames, 1):0.00}; " +
                    $"not boosted: {string.Join(", ", skipped.Select(kv => $"{kv.Key} x{kv.Value}"))}");
                climber.SelectedSecondaryItem = null;
                climber.AnimController.StopClimbing();
                climber.AnimController.TargetMovement = Vector2.Zero;
            }
            float ratio = climbed[0] > 0.1f ? climbed[1] / climbed[0] : 0.0f;
            Check(climbed[0] > 0.1f && ratio > ClimbMultiplier * 0.7f && ratio < ClimbMultiplier * 1.4f,
                $"ladder x{ClimbMultiplier}: climbs {ratio:0.00} times as fast");
            Entity.Spawner?.AddEntityToRemoveQueue(climber);
            Command("enablecrewai");
        }
    }
}
