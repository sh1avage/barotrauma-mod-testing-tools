#nullable enable
using System;
using System.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace ModTestingTools
{
    /// <summary>
    /// Runs the panel's actions, always as console commands (<see cref="DebugConsole.ExecuteCommand"/>): the game's own
    /// ones and this mod's (ModCommands). In single player they run here; in multiplayer the game relays them to the
    /// server (if the player may use them), and they show up in the F3 console like typed ones. This mod's commands
    /// work in multiplayer only when the server has the mod too (<see cref="ServerBridge"/>).
    /// </summary>
    internal static class DevCommands
    {
        public static bool Offline => GameMain.NetworkMember == null;

        public static bool InGame => ModEnv.InRound;

        /// <summary>Same rule as DebugConsole.Command.Execute: cheat commands work without "enablecheats" only
        /// offline in the sub editor's test mode or in an editor.</summary>
        public static bool CheatsActive =>
            DebugConsole.CheatsEnabled ||
            (Offline && (GameMain.GameSession?.GameMode is TestGameMode || Screen.Selected is { IsEditor: true }));

        public static bool IsCheat(string commandLine)
        {
            string[] parts = ToolBox.SplitCommand(commandLine);
            if (parts.Length == 0) { return false; }
            Identifier name = parts[0].ToIdentifier();
            DebugConsole.Command? command = DebugConsole.commands.Find(c => c.Names.Contains(name));
            return command?.IsCheat ?? false;
        }

        /// <summary>Runs console commands in order; asks to enable cheats first if one of them is a cheat.</summary>
        public static void Run(params string[] commandLines)
        {
            WithCheats(commandLines.Any(IsCheat), () =>
            {
                foreach (string line in commandLines) { DebugConsole.ExecuteCommand(line); }
                // Multiplayer: many switches live on the server; refresh the panel's view of them.
                ServerBridge.RequestState();
            });
        }

        /// <summary>Runs <paramref name="action"/> now, or after the player agrees to enable cheats.</summary>
        public static void WithCheats(bool needsCheats, Action action)
        {
            if (!needsCheats || CheatsActive)
            {
                action();
                return;
            }

            var box = new GUIMessageBox(
                Loc.T("Enable cheats?", "Включить читы?"),
                Loc.T(
                    "This action is a cheat command. Enabling cheats turns off Steam achievements for this play session; a campaign also remembers that cheats were used.\n\nEnable cheats and continue?",
                    "Это чит-команда. Включение читов отключает достижения Steam до конца сеанса игры, а кампания запомнит, что читы использовались.\n\nВключить читы и продолжить?"),
                new LocalizedString[] { Loc.T("Enable", "Включить"), Loc.T("Cancel", "Отмена") });
            box.Buttons[0].OnClicked = (button, obj) =>
            {
                box.Close();
                DebugConsole.ExecuteCommand("enablecheats");
                action();
                return true;
            };
            box.Buttons[1].OnClicked = box.Close;
        }

        public static bool RequireOffline()
        {
            if (Offline) { return true; }
            DebugConsole.NewMessage(Loc.T("[Dev Panel] This action works only in single player.", "[Dev Panel] Это действие работает только в одиночной игре."), Color.Orange);
            return false;
        }

        private static WeakReference<Character>? lastControlled;

        /// <summary>Called every update: remembers the character the player controlled last, for "revive me".</summary>
        public static void TrackControlledCharacter()
        {
            if (Character.Controlled is { Removed: false } controlled)
            {
                if (lastControlled == null || !lastControlled.TryGetTarget(out Character? previous) || previous != controlled)
                {
                    lastControlled = new WeakReference<Character>(controlled);
                }
            }
        }

        public static void ReviveLastCharacter()
        {
            Character? character = null;
            if (lastControlled != null && lastControlled.TryGetTarget(out Character? remembered) && !remembered.Removed)
            {
                character = remembered;
            }
            if (character == null)
            {
                DebugConsole.NewMessage(Loc.T("[Dev Panel] No character to revive.", "[Dev Panel] Некого воскрешать."), Color.Orange);
                return;
            }
            if (Offline)
            {
                // "revive" finds characters by name (ambiguous with namesakes) and doesn't give control back offline.
                Character target = character;
                WithCheats(true, () =>
                {
                    target.Revive();
                    Character.Controlled = target;
                    DebugConsole.NewMessage(Loc.T($"Revived {target.Name}.", $"Воскрешён: {target.Name}."), Color.LightGreen);
                });
            }
            else
            {
                // The server revives the character and gives its client control back.
                Run($"revive {Quote(character.Name)}");
            }
        }

        /// <summary>Quotes an argument for the console parser (ToolBox.SplitCommand).</summary>
        public static string Quote(string argument) => "\"" + argument.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }
}
