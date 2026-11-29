#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Networking;
using FarseerPhysics;
using FarseerPhysics.Dynamics;
using FarseerPhysics.Dynamics.Joints;
using Microsoft.Xna.Framework;

namespace ModTestingTools
{
    /// <summary>
    /// Speed multipliers for a player's character and for the main submarine, without changing the game's speed.
    ///
    /// Character: Character.Control writes the movement it wants into AnimController.targetMovement, clamped per axis
    /// to Ragdoll.MAX_SPEED = 20 (running is 4.7, so the game's own SpeedMultiplier stops at about 4x). The animation
    /// reads TargetMovement, which returns <c>overrideTargetMovement</c> when set, so we set the override to the wanted
    /// movement × the multiplier. The wanted movement must NOT be read back from targetMovement: HumanoidAnimController
    /// writes <c>TargetMovement = f(TargetMovement)</c> (our override) into that field when walking, on stairs and
    /// slopes, and multiplying it again made the speed grow every update (v1.2.0 bug). It is computed from the
    /// player's input the way Character.GetTargetMovement + ApplyMovementLimits do, without their side effects.
    /// Where: single player — the local character. Server — each player's character, with their own multiplier
    /// (Character.IsKeyDown reads that player's input there). Multiplayer client — its own character too, with the
    /// value the server confirmed, so the client's movement prediction matches the server; the client's position
    /// correction clears the override when a server update arrives, so small jerks are possible.
    ///
    /// Submarine (SubmarineBody.Update, run only where the world is simulated: single player or server): engines push
    /// horizontally (Engine: force × MaxForce, adjusted by the item stat EngineMaxSpeed), ballast buoyancy pushes
    /// vertically, drag is −c·v·|v|·mass per axis with constant c. For a top speed k times higher the push must be ×k
    /// and the drag ÷k (v = √(F/c)):
    ///  - horizontal push: an unsaved EngineMaxSpeed stat on every engine of the player sub (the same mechanism talents
    ///    use; Save = false, so it never ends up in the sub file or the campaign save);
    ///  - vertical push: an extra force (k−1) × buoyancy, buoyancy computed by the sub's own CalculateBuoyancy;
    ///  - drag: an extra force +drag × (1 − 1/k) per axis, from the game's formula;
    ///  - optionally pumps (ballast and others) pump k times faster: an unsaved PumpSpeed stat (Pump: flow × stat).
    /// The extra force is applied after the physics step (post-update hook), so it acts in the next step, together
    /// with the game's forces computed from the same velocity.
    /// </summary>
    internal static class SpeedControls
    {
        public const float CharacterMin = 0.1f, CharacterMax = 20.0f;
        public const float SubMin = 0.25f, SubMax = 20.0f;

        // SubmarineBody constants (private const there, copied: v1.15.33.2).
        private const float HorizontalDrag = 0.01f, VerticalDrag = 0.05f, MaxDrag = 0.1f;

        public static float SubHorizontal { get; private set; } = 1.0f;
        public static float SubVertical { get; private set; } = 1.0f;
        /// <summary>Pumps of the player sub pump water in and out <see cref="SubVertical"/> times faster.</summary>
        public static bool PumpsFollowVertical { get; private set; }

#if CLIENT
        /// <summary>Single player: the local value. Multiplayer: the server's value for this player.</summary>
        public static float CharacterMultiplier { get; private set; } = 1.0f;
        private static Character? boostedCharacter;
        private static bool wasOnline;
#else
        private static readonly Dictionary<Client, float> ClientMultipliers = new Dictionary<Client, float>();
        private static readonly Dictionary<Client, Character> BoostedCharacters = new Dictionary<Client, Character>();
#endif

        private static readonly HashSet<Item> boostedEngines = new HashSet<Item>();
        private static readonly HashSet<Item> boostedPumps = new HashSet<Item>();
        private static List<Item> engineCache = new List<Item>();
        private static List<Item> pumpCache = new List<Item>();
        private static Submarine? itemCacheSub;
        private static double itemCacheTime;

        private static readonly TalentStatIdentifier EngineStat =
            TalentStatIdentifier.CreateUnstackable(ItemTalentStats.EngineMaxSpeed, "modtestingtools.subspeed".ToIdentifier(), Save: false);
        private static readonly TalentStatIdentifier PumpStat =
            TalentStatIdentifier.CreateUnstackable(ItemTalentStats.PumpSpeed, "modtestingtools.pumpspeed".ToIdentifier(), Save: false);

        /// <summary>"x2.5": how the panel and the messages show a multiplier.</summary>
        public static string Format(float value) => "x" + value.ToString(value >= 10.0f ? "0.#" : "0.##", CultureInfo.InvariantCulture);

        /// <summary>For console commands: "2.5".</summary>
        public static string ToArgument(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);

        public static float CharacterMultiplierFor(CommandContext ctx)
        {
#if CLIENT
            return CharacterMultiplier;
#else
            return ctx.Client != null && ClientMultipliers.TryGetValue(ctx.Client, out float value) ? value : 1.0f;
#endif
        }

        // ------------------------------------------------------------------ commands

        public static void MySpeedCommand(CommandContext ctx, string[] args)
        {
            float value = 1.0f;
            if (args.Length > 0 && !ModCommands.TryParseMultiplier(args[0], out value))
            {
                ctx.Error($"myspeed: \"{args[0]}\" isn't a number.");
                return;
            }
            value = Math.Clamp(value, CharacterMin, CharacterMax);
#if CLIENT
            CharacterMultiplier = value;
            if (value == 1.0f) { ClearCharacter(); }
#else
            if (ctx.Client == null)
            {
                ctx.Error("myspeed: run it from a player's console (it changes that player's character).");
                return;
            }
            if (value == 1.0f) { ForgetClient(ctx.Client); }
            else { ClientMultipliers[ctx.Client] = value; }
#endif
            ctx.Info(Loc.T($"Your character's speed: {Format(value)}", $"Скорость вашего персонажа: {Format(value)}"));
        }

        public static void SubSpeedCommand(CommandContext ctx, string[] args)
        {
            float horizontal = 1.0f, vertical;
            if (args.Length > 0 && !ModCommands.TryParseMultiplier(args[0], out horizontal)) { ctx.Error($"subspeed: \"{args[0]}\" isn't a number."); return; }
            vertical = horizontal;
            if (args.Length > 1 && !ModCommands.TryParseMultiplier(args[1], out vertical)) { ctx.Error($"subspeed: \"{args[1]}\" isn't a number."); return; }
            SubHorizontal = Math.Clamp(horizontal, SubMin, SubMax);
            SubVertical = Math.Clamp(vertical, SubMin, SubMax);
            if (SubHorizontal == 1.0f) { RemoveStat(boostedEngines, EngineStat); }
            if (SubVertical == 1.0f) { RemoveStat(boostedPumps, PumpStat); }
            ctx.Info(Loc.T(
                $"Submarine speed: horizontal {Format(SubHorizontal)}, vertical {Format(SubVertical)}",
                $"Скорость подлодки: по горизонтали {Format(SubHorizontal)}, по вертикали {Format(SubVertical)}"));
        }

        public static void PumpsCommand(CommandContext ctx, string[] args)
        {
            bool value = !PumpsFollowVertical;
            if (args.Length > 0 && !ModCommands.TryParseBool(args[0], out value)) { ctx.Error($"subspeedpumps: \"{args[0]}\" isn't true or false."); return; }
            PumpsFollowVertical = value;
            if (!value) { RemoveStat(boostedPumps, PumpStat); }
            ctx.Info(value
                ? Loc.T("Pumps follow the vertical submarine speed.", "Насосы качают с вертикальной скоростью подлодки.")
                : Loc.T("Pumps work at normal speed.", "Насосы качают с обычной скоростью."));
        }

#if CLIENT
        /// <summary>Multiplayer client: the server's values, from its state line.</summary>
        public static void ApplyServerState(float character, float horizontal, float vertical, bool pumps)
        {
            CharacterMultiplier = Math.Clamp(character, CharacterMin, CharacterMax);
            SubHorizontal = Math.Clamp(horizontal, SubMin, SubMax);
            SubVertical = Math.Clamp(vertical, SubMin, SubMax);
            PumpsFollowVertical = pumps;
            if (CharacterMultiplier == 1.0f) { ClearCharacter(); }
        }
#endif

        // ------------------------------------------------------------------ every update

        public static void Update()
        {
#if CLIENT
            // Single player and multiplayer values never mix: entering or leaving a server starts from 1x.
            bool online = GameMain.NetworkMember != null;
            if (online != wasOnline)
            {
                wasOnline = online;
                Reset();
            }
            if (!ModEnv.InRound)
            {
                ClearCharacter();
                ForgetItems();
                return;
            }
            // Paused: no physics step runs, so a force applied now would pile up until the game resumes.
            if (GameMain.Instance.Paused) { return; }
            UpdateCharacter();
            if (!online) { UpdateSubmarine(); }
#else
            if (!ModEnv.InRound)
            {
                foreach (Client client in BoostedCharacters.Keys.ToList()) { ClearCharacter(client); }
                ForgetItems();
                return;
            }
            UpdateCharacters();
            UpdateSubmarine();
#endif
        }

#if CLIENT
        private static void UpdateCharacter()
        {
            Character? character = Character.Controlled;
            if (boostedCharacter != null && boostedCharacter != character) { ClearCharacter(); }
            if (CharacterMultiplier == 1.0f || character == null || character.Removed || character.IsDead)
            {
                ClearCharacter();
                return;
            }
            Boost(character, CharacterMultiplier);
            boostedCharacter = character;
        }

        private static void ClearCharacter()
        {
            if (boostedCharacter is { Removed: false }) { boostedCharacter.AnimController.overrideTargetMovement = null; }
            boostedCharacter = null;
        }
#else
        private static void UpdateCharacters()
        {
            if (ClientMultipliers.Count == 0) { return; }
            IReadOnlyList<Client> connected = GameMain.Server?.ConnectedClients ?? (IReadOnlyList<Client>)Array.Empty<Client>();
            foreach (Client client in ClientMultipliers.Keys.ToList())
            {
                if (!connected.Contains(client))
                {
                    ForgetClient(client);
                    continue;
                }
                Character? character = client.Character;
                if (BoostedCharacters.TryGetValue(client, out Character? previous) && previous != character) { ClearCharacter(client); }
                if (character == null || character.Removed || character.IsDead)
                {
                    ClearCharacter(client);
                    continue;
                }
                Boost(character, ClientMultipliers[client]);
                BoostedCharacters[client] = character;
            }
        }

        private static void ClearCharacter(Client client)
        {
            if (BoostedCharacters.TryGetValue(client, out Character? character) && !character.Removed)
            {
                character.AnimController.overrideTargetMovement = null;
            }
            BoostedCharacters.Remove(client);
        }

        /// <summary>The player left or went back to 1x.</summary>
        public static void ForgetClient(Client client)
        {
            ClearCharacter(client);
            ClientMultipliers.Remove(client);
        }
#endif

        private static void Boost(Character character, float multiplier)
        {
            AnimController anim = character.AnimController;
            if (anim.IsClimbing)
            {
                // Ladders: the override would be cut to ClimbSpeed anyway, and a scaled TargetMovement would also flip
                // the game's walk/run climbing choice (IsMovingFast). Leave the movement alone, push the body instead.
                anim.overrideTargetMovement = null;
                ApplyClimbBoost(character, multiplier);
                return;
            }
            Vector2 movement = WantedMovement(character);
            anim.overrideTargetMovement = movement.LengthSquared() < 0.0001f ? null : movement * multiplier;
        }

        /// <summary>|sin| averaged over a step: AnimController.UpdateClimbing's movementFactor (0.8 + |sin|) ≈ 0.8 + 2/π.</summary>
        private const float AverageClimbMovementFactor = 1.437f;

        /// <summary>
        /// Ladder climbing at <paramref name="multiplier"/> × the normal speed. AnimController.UpdateClimbing (v1.15.33.2)
        /// clamps the movement to the species' ClimbSpeed (an animation parameter shared by every character of the
        /// species, so it can't be changed for one), smooths it into <c>movement</c>, and pushes the collider with
        /// <c>movement.Y × movementFactor × 20 × mass</c>, while Collider.MoveToPos takes away half the vertical
        /// velocity every update. The climbing speed is therefore proportional to that push: adding
        /// (multiplier − 1) × the same push makes it multiplier times faster (or slower, below 1). It reads only the
        /// smoothed input, never the resulting velocity, so it can't build up. Like the game, it doesn't push up near
        /// the top of the ladder nor down near the floor (looking a few updates ahead, since the extra speed carries).
        /// Applied after the physics step, so it acts in the next one, together with the game's push.
        /// </summary>
        /// <returns>Why nothing was applied, or null when the extra push was applied (for the self-test).</returns>
        internal static string? ApplyClimbBoost(Character character, float multiplier)
        {
            AnimController anim = character.AnimController;
            if (multiplier == 1.0f) { return "x1"; }
            if (!anim.IsClimbing || character.IsIncapacitated) { return "not climbing"; }
            if (character.SelectedSecondaryItem?.GetComponent<Ladder>() is not { } ladder) { return "no ladder"; }
            float move = anim.movement.Y;
            if (Math.Abs(move) < 0.01f) { return "no movement"; }

            float lookAhead = anim.Collider.LinearVelocity.Y * (float)Timing.Step * 3.0f;
            float y = character.SimPosition.Y + lookAhead;
            if (move > 0.0f && y > LadderTopSimY(anim, ladder)) { return "top"; }
            if (move < 0.0f && anim.floorFixture != null &&
                !anim.floorFixture.CollisionCategories.HasFlag(Physics.CollisionStairs) &&
                !anim.floorFixture.CollisionCategories.HasFlag(Physics.CollisionPlatform) &&
                y < anim.standOnFloorY + anim.ColliderHeightFromFloor / 2 + anim.Collider.Height)
            {
                return "floor";
            }
            float extra = (multiplier - 1.0f) * move * AverageClimbMovementFactor * 20.0f * anim.Collider.Mass;
            anim.Collider.ApplyForce(new Vector2(0.0f, extra));
            return null;
        }

        /// <summary>The top of the ladder in the character's sim space, as UpdateClimbing computes ladderSimPos.Y.</summary>
        private static float LadderTopSimY(AnimController anim, Ladder ladder)
        {
            float top = ConvertUnits.ToSimUnits(ladder.Item.Rect.Y);
            Hull? hull = anim.CurrentHull;
            Submarine? ladderSub = ladder.Item.Submarine;
            if (hull == null && ladderSub != null)
            {
                top += ladderSub.SimPosition.Y;
            }
            else if (hull?.Submarine != null && hull.Submarine != ladderSub && ladderSub != null)
            {
                top += ladderSub.SimPosition.Y - hull.Submarine.SimPosition.Y;
            }
            else if (hull?.Submarine != null && ladderSub == null)
            {
                top -= hull.Submarine.SimPosition.Y;
            }
            return top;
        }

        /// <summary>
        /// The movement Character.Control asks for this update: Character.GetTargetMovement and ApplyMovementLimits
        /// (v1.15.33.2) without their side effects (ApplyMovementLimits resets the status-effect speed multipliers).
        /// The game's own SpeedMultiplier (drugs, afflictions) is the value it computed in its last update.
        /// </summary>
        private static Vector2 WantedMovement(Character character)
        {
            if (!character.AllowInput) { return Vector2.Zero; }
            AnimController anim = character.AnimController;
            Vector2 movement = Vector2.Zero;
            if (character.OverrideMovement.HasValue)
            {
                movement = character.OverrideMovement.Value;
            }
            else
            {
                if (character.IsKeyDown(InputType.Left)) { movement.X -= 1.0f; }
                if (character.IsKeyDown(InputType.Right)) { movement.X += 1.0f; }
                if (character.IsKeyDown(InputType.Up)) { movement.Y += 1.0f; }
                if (character.IsKeyDown(InputType.Down)) { movement.Y -= 1.0f; }
            }
            if (movement == Vector2.Zero) { return Vector2.Zero; }
            bool run = ((character.IsKeyDown(InputType.Run) && anim.ForceSelectAnimationType == AnimationType.NotDefined) || character.ForceRun) && character.CanRun;
            float speed = anim.GetCurrentSpeed(run);
            if (anim.InWater) { movement = Vector2.Normalize(movement); }
            movement *= speed;
            movement = movement.ClampLength(character.ApplyTemporarySpeedLimits(speed));
            return movement * character.SpeedMultiplier;
        }

        private static void UpdateSubmarine()
        {
            bool pumps = PumpsFollowVertical && SubVertical != 1.0f;
            if (SubHorizontal == 1.0f && SubVertical == 1.0f) { return; }
            Submarine? mainSub = Submarine.MainSub;
            if (mainSub?.SubBody == null) { return; }

            List<Submarine> subs = mainSub.GetConnectedSubs()
                .Where(s => s.SubBody != null && s.PhysicsBody is { BodyType: BodyType.Dynamic })
                .ToList();

            // Engines and pumps: refreshed once a second (or when the main sub changes), not every update.
            if (itemCacheSub != mainSub || Timing.TotalTime > itemCacheTime + 1.0)
            {
                List<Item> items = subs.SelectMany(s => s.GetItems(alsoFromConnectedSubs: false)).ToList();
                engineCache = items.Where(i => i.GetComponent<Engine>() != null).ToList();
                pumpCache = items.Where(i => i.GetComponent<Pump>() != null).ToList();
                itemCacheSub = mainSub;
                itemCacheTime = Timing.TotalTime;
            }
            if (SubHorizontal != 1.0f) { ApplyStat(engineCache, boostedEngines, EngineStat, SubHorizontal); }
            if (pumps) { ApplyStat(pumpCache, boostedPumps, PumpStat, SubVertical); }
            else if (boostedPumps.Count > 0) { RemoveStat(boostedPumps, PumpStat); }

            foreach (Submarine sub in subs)
            {
                SubmarineBody subBody = sub.SubBody;
                PhysicsBody body = subBody.Body;
                Vector2 velocity = body.LinearVelocity;
                Vector2 extra = Vector2.Zero;
                if (velocity.LengthSquared() > 0.0001f)
                {
                    // Same attached mass as SubmarineBody.Update: characters holding on to the hull.
                    float attachedMass = 0.0f;
                    for (JointEdge? edge = body.FarseerBody.JointList; edge != null; edge = edge.Next)
                    {
                        Body other = edge.Joint.BodyA == body.FarseerBody ? edge.Joint.BodyB : edge.Joint.BodyA;
                        if ((other.UserData as Limb)?.character is { } holder) { attachedMass += holder.Mass; }
                    }
                    float horizontalDrag = MathHelper.Clamp(HorizontalDrag + attachedMass / 5000.0f, 0.0f, MaxDrag);
                    float verticalDrag = MathHelper.Clamp(VerticalDrag + attachedMass / 5000.0f, 0.0f, MaxDrag);
                    if (!Submarine.LockX)
                    {
                        extra.X = Math.Sign(velocity.X) * velocity.X * velocity.X * horizontalDrag * body.Mass * (1.0f - 1.0f / SubHorizontal);
                    }
                    if (!Submarine.LockY)
                    {
                        extra.Y = Math.Sign(velocity.Y) * velocity.Y * velocity.Y * verticalDrag * body.Mass * (1.0f - 1.0f / SubVertical);
                    }
                }
                if (SubVertical != 1.0f)
                {
                    extra.Y += (SubVertical - 1.0f) * subBody.CalculateBuoyancy().Y;
                }
                if (extra != Vector2.Zero) { body.ApplyForce(extra); }
            }
        }

        /// <summary>The engine stat currently on an item (1 when none), for the self-test.</summary>
        public static float EngineStatOn(Item item) => item.StatManager.talentStats.TryGetValue(EngineStat, out float value) ? value : 1.0f;

        /// <summary>The pump stat currently on an item (1 when none), for the self-test.</summary>
        public static float PumpStatOn(Item item) => item.StatManager.talentStats.TryGetValue(PumpStat, out float value) ? value : 1.0f;

        private static void ApplyStat(List<Item> items, HashSet<Item> boosted, TalentStatIdentifier stat, float value)
        {
            foreach (Item item in items)
            {
                if (item.Removed) { continue; }
                item.StatManager.ApplyStatDirect(stat, value);
                boosted.Add(item);
            }
        }

        private static void RemoveStat(HashSet<Item> boosted, TalentStatIdentifier stat)
        {
            foreach (Item item in boosted)
            {
                if (!item.Removed) { item.StatManager.talentStats.Remove(stat); }
            }
            boosted.Clear();
        }

        private static void ForgetItems()
        {
            boostedEngines.Clear();
            boostedPumps.Clear();
            engineCache.Clear();
            pumpCache.Clear();
            itemCacheSub = null;
        }

        /// <summary>Back to normal; also when the plugin unloads.</summary>
        public static void Reset()
        {
            SubHorizontal = 1.0f;
            SubVertical = 1.0f;
            PumpsFollowVertical = false;
#if CLIENT
            CharacterMultiplier = 1.0f;
            ClearCharacter();
#else
            foreach (Client client in ClientMultipliers.Keys.ToList()) { ForgetClient(client); }
            foreach (Client client in BoostedCharacters.Keys.ToList()) { ClearCharacter(client); }
#endif
            RemoveStat(boostedEngines, EngineStat);
            RemoveStat(boostedPumps, PumpStat);
            ForgetItems();
        }
    }
}
