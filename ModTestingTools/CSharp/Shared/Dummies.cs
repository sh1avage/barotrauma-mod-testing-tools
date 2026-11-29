#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace ModTestingTools
{
    /// <summary>
    /// Training dummies: creatures (or humans) spawned with their AI switched off, so they don't move or attack, and
    /// pinned in place, so hits don't push them away. For testing weapons, afflictions, item effects on a target.
    ///
    /// AI off: AICharacter.Update runs the AI only while <c>AIController.Enabled</c> is true.
    ///
    /// Pinned: after every physics step the whole body (collider and every limb) is moved back to the anchor point and
    /// the body's common velocity is taken away, so knockback from shots, explosions or pushes never carries it off,
    /// while the limbs still swing and the idle animation still plays. Works for everything: humans and creatures, in
    /// water and in dry rooms, ragdolled (stunned) or standing. The anchor is taken a moment after spawning (the body
    /// settles first, e.g. lands on the floor). v1.3 used the game's AnimController.Frozen instead, only for creatures
    /// in water: humans and everything in dry rooms weren't held at all, and shots still knocked the limbs about.
    /// A dead dummy is let go, so the body falls normally.
    ///
    /// Runs where the world is simulated: single player, or the server (spawned through the entity spawner, so the
    /// players see it; AI and physics of the dummy live on the server). On a multiplayer client the list stays empty
    /// and <see cref="Pinned"/> mirrors the server's value.
    /// </summary>
    internal static class Dummies
    {
        public const string FallbackSpecies = "Crawler";

        /// <summary>Farther than this from the anchor (sim units) the dummy was moved on purpose (teleported,
        /// carried to another room): take a new anchor instead of pulling it back.</summary>
        private const float ReanchorDistance = 2.0f;

        private sealed class Dummy
        {
            public readonly Character Character;
            /// <summary>Pinning starts a moment after spawning, so the body settles first.</summary>
            public readonly double PinAfter;
            /// <summary>Where the body is held, in the sim space of <see cref="AnchorSub"/> (inside a sub, characters
            /// live in its coordinates).</summary>
            public Vector2? Anchor;
            public Submarine? AnchorSub;

            public Dummy(Character character)
            {
                Character = character;
                PinAfter = Timing.TotalTimeUnpaused + 1.0;
            }
        }

        private static readonly List<Dummy> Spawned = new List<Dummy>();

        /// <summary>Pin (freeze) dummies in place. Off: they still have no AI but can be pushed around.</summary>
        public static bool Pinned { get; private set; } = true;

        public static int Count => Spawned.Count(d => !d.Character.Removed);

        /// <summary>The dummies' characters (for the self-test).</summary>
        public static IEnumerable<Character> Characters => Spawned.Where(d => !d.Character.Removed).Select(d => d.Character);

        public static void SpawnCommand(CommandContext ctx, string[] args)
        {
            if (!ModEnv.InRound || Entity.Spawner == null)
            {
                ctx.Error("dummy: start a round first.");
                return;
            }
            string speciesArg = args.Length > 0 && !string.IsNullOrWhiteSpace(args[0]) ? args[0] : FallbackSpecies;
            string where = args.Length > 1 ? args[1].ToLowerInvariant() : "cursor";
            Vector2? position = FindPosition(ctx, where);
            if (position == null)
            {
                ctx.Error($"dummy: no spawn position \"{where}\" here (cursor, near, inside or outside; from the server console: inside or outside).");
                return;
            }
            Spawn(ctx, speciesArg.ToIdentifier(), position.Value);
        }

        private static Vector2? FindPosition(CommandContext ctx, string where)
        {
            switch (where)
            {
                case "cursor":
                    return ctx.Cursor;
                case "near":
                case "close":
                    if (ctx.Character is { Removed: false } character)
                    {
                        return character.WorldPosition + new Vector2(character.AnimController.Dir * 150.0f, 0.0f);
                    }
                    return ctx.Cursor;
                case "inside":
                    return (WayPoint.GetRandom(SpawnType.Human, null, Submarine.MainSub) ?? WayPoint.GetRandom(SpawnType.Cargo, null, Submarine.MainSub))?.WorldPosition;
                case "outside":
                    return WayPoint.GetRandom(SpawnType.Enemy)?.WorldPosition;
                default:
                    return null;
            }
        }

        public static void Spawn(CommandContext ctx, Identifier species, Vector2 worldPosition)
        {
            JobPrefab? job = JobPrefab.Prefabs.Find(j => j.Identifier == species);
            if (job != null || species == CharacterPrefab.HumanSpeciesName)
            {
                var info = job != null
                    ? new CharacterInfo(CharacterPrefab.HumanSpeciesName, jobOrJobPrefab: job)
                    : new CharacterInfo(CharacterPrefab.HumanSpeciesName);
                Entity.Spawner.AddCharacterToSpawnQueue(CharacterPrefab.HumanSpeciesName, worldPosition, info, c => MakeDummy(ctx, c));
                return;
            }

            CharacterPrefab? prefab = CharacterPrefab.FindBySpeciesName(species);
            if (prefab == null)
            {
                ctx.Error($"dummy: no creature or job \"{species}\". Pick one in the panel or press Tab in the console for the list.");
                return;
            }
            Entity.Spawner.AddCharacterToSpawnQueue(prefab.Identifier, worldPosition, c => MakeDummy(ctx, c));
        }

        private static void MakeDummy(CommandContext ctx, Character character)
        {
            var dummy = new Dummy(character);
            // A killed dummy stays until "removedummies", so "healdummies" can bring it back. Without this the game
            // despawns the corpse on its own timer, which for monsters far from players is a matter of seconds.
            character.EnableDespawn = false;
            Spawned.Add(dummy);
            Apply(dummy);
            ctx.Info(Loc.T($"Dummy spawned: {character.DisplayName}.", $"Создана кукла: {character.DisplayName}."));
        }

        /// <summary>Keeps every living dummy without AI (and pinned if asked). Called every update.</summary>
        public static void Update()
        {
            if (Spawned.Count == 0) { return; }
            Spawned.RemoveAll(d => d.Character.Removed);
            foreach (Dummy dummy in Spawned) { Apply(dummy); }
        }

        private static void Apply(Dummy dummy)
        {
            Character character = dummy.Character;
            if (character.Removed || character == Character.Controlled || character.IsRemotePlayer) { return; }
            if (character.AIController is { Enabled: true } ai) { ai.Enabled = false; }
            if (!character.IsDead) { character.AnimController.TargetMovement = Vector2.Zero; }
            if (!Pinned || character.IsDead || Timing.TotalTimeUnpaused < dummy.PinAfter)
            {
                dummy.Anchor = null;
                return;
            }
            Hold(dummy);
        }

        /// <summary>Moves the whole body back to the anchor and takes away its common velocity (see the class comment).</summary>
        private static void Hold(Dummy dummy)
        {
            Character character = dummy.Character;
            AnimController anim = character.AnimController;
            // Standing: the collider carries the body. Ragdolled (stunned, knocked down): the main limb does.
            PhysicsBody? reference = anim.Collider is { Enabled: true } ? anim.Collider : anim.MainLimb?.body;
            if (reference == null) { return; }
            if (dummy.Anchor == null || dummy.AnchorSub != character.Submarine ||
                Vector2.DistanceSquared(dummy.Anchor.Value, reference.SimPosition) > ReanchorDistance * ReanchorDistance)
            {
                dummy.Anchor = reference.SimPosition;
                dummy.AnchorSub = character.Submarine;
                return;
            }
            Vector2 offset = dummy.Anchor.Value - reference.SimPosition;
            Vector2 velocity = reference.LinearVelocity;
            bool move = offset.LengthSquared() > 0.0001f;
            Shift(anim.Collider, offset, velocity, move);
            foreach (Limb limb in anim.Limbs)
            {
                if (limb == null || limb.IsSevered || limb.Removed || limb.body == null) { continue; }
                Shift(limb.body, offset, velocity, move);
            }
        }

        private static void Shift(PhysicsBody? body, Vector2 offset, Vector2 velocity, bool move)
        {
            if (body == null) { return; }
            if (move) { body.SetTransformIgnoreContacts(body.SimPosition + offset, body.Rotation); }
            body.LinearVelocity -= velocity;
        }

        /// <summary>For the self-test: is this dummy held at an anchor right now?</summary>
        public static bool IsAnchored(Character character) => Spawned.Any(d => d.Character == character && d.Anchor != null);

        public static void PinCommand(CommandContext ctx, string[] args)
        {
            bool pinned = Pinned;
            if (args.Length > 0 && !ModCommands.TryParseBool(args[0], out pinned))
            {
                ctx.Error($"pindummies: \"{args[0]}\" isn't true or false.");
                return;
            }
            Pinned = args.Length > 0 ? pinned : !Pinned;
            Update();
            ctx.Info(Pinned
                ? Loc.T("Dummies are pinned in place.", "Куклы закреплены на месте.")
                : Loc.T("Dummies can be pushed (still no AI).", "Куклы можно сдвинуть (ИИ по-прежнему нет)."));
        }

        public static void HealAll(CommandContext ctx)
        {
            int count = 0;
            foreach (Dummy dummy in Spawned.Where(d => !d.Character.Removed))
            {
                if (dummy.Character.IsDead) { dummy.Character.Revive(); }
                else { dummy.Character.CharacterHealth.RemoveAllAfflictions(); }
                Apply(dummy);
                count++;
            }
            ctx.Info(Loc.T($"Healed {count} dummies.", $"Вылечено кукол: {count}."));
        }

        public static void RemoveAll(CommandContext ctx)
        {
            int count = 0;
            foreach (Dummy dummy in Spawned.Where(d => !d.Character.Removed))
            {
                Entity.Spawner?.AddEntityToRemoveQueue(dummy.Character);
                count++;
            }
            Spawned.Clear();
            ctx.Info(Loc.T($"Removed {count} dummies.", $"Удалено кукол: {count}."));
        }

#if CLIENT
        /// <summary>Multiplayer client: the server's value, from its state line.</summary>
        public static void ApplyServerState(bool pinned) => Pinned = pinned;
#endif

        /// <summary>The plugin is unloading: give the dummies their physics back and forget them.</summary>
        public static void Clear()
        {
            foreach (Dummy dummy in Spawned)
            {
                if (dummy.Character.Removed) { continue; }
                dummy.Character.EnableDespawn = true;
            }
            Spawned.Clear();
            Pinned = true;
        }
    }
}
