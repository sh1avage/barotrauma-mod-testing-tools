#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using Barotrauma;

namespace ModTestingTools
{
    /// <summary>
    /// Multiplayer: does the server have this mod, and what is the state there (the mod's values and the server-side
    /// switches of the game's own commands, see ModCommands.StateLine)?
    /// The client sends the server the "mttstate" command (directly, without echo in the console) at the start of each
    /// round, when the panel opens, and shortly after the panel runs a command. A server with the mod answers with a
    /// state line (ModCommands.StatePrefix), and sends one after every change of the mod's own state too; a server
    /// without it answers "Command not found". Both arrive as console messages, which <see cref="ConsoleFeed"/> passes
    /// here.
    /// </summary>
    internal static class ServerBridge
    {
        public enum ModState { Unknown, Present, Missing, NoPermission }

        public static ModState State { get; private set; } = ModState.Unknown;

        /// <summary>The mod's own commands can run: single player, or a server that has the mod.</summary>
        public static bool ModCommandsAvailable => DevCommands.Offline || State == ModState.Present;

        private static readonly Dictionary<string, float> Values = new Dictionary<string, float>();
        private static object? probedSession;
        private static bool awaitingProbe;
        private static double refreshAt = -1.0;

        /// <summary>A value of the server's last state line (only when the server has the mod).</summary>
        public static bool TryGet(string key, out float value)
        {
            value = 0.0f;
            return State == ModState.Present && Values.TryGetValue(key, out value);
        }

        public static void Update()
        {
            if (GameMain.Client == null)
            {
                State = ModState.Unknown;
                Values.Clear();
                probedSession = null;
                awaitingProbe = false;
                refreshAt = -1.0;
                return;
            }
            if (!ModEnv.InRound) { return; }
            if (GameMain.GameSession != probedSession)
            {
                probedSession = GameMain.GameSession;
                Values.Clear();
                Probe();
            }
            else if (refreshAt >= 0.0 && Timing.TotalTime >= refreshAt)
            {
                refreshAt = -1.0;
                Probe();
            }
        }

        /// <summary>Ask for the server's state a moment from now (after commands just sent have run there).</summary>
        public static void RequestState()
        {
            if (GameMain.Client == null || State == ModState.Missing || State == ModState.NoPermission) { return; }
            refreshAt = Timing.TotalTime + 0.3;
        }

        public static void Probe()
        {
            if (GameMain.Client == null) { return; }
            awaitingProbe = true;
            GameMain.Client.SendConsoleCommand("mttstate");
        }

        public static void OnConsoleMessage(string text)
        {
            if (GameMain.Client == null || string.IsNullOrEmpty(text)) { return; }
            if (text.StartsWith(ModCommands.StatePrefix, StringComparison.Ordinal))
            {
                State = ModState.Present;
                awaitingProbe = false;
                ApplyState(text);
                return;
            }
            if (!awaitingProbe) { return; }
            if (text.Contains("\"mttstate\" not found", StringComparison.OrdinalIgnoreCase))
            {
                State = ModState.Missing;
                awaitingProbe = false;
            }
            else if (text.Contains("not permitted", StringComparison.OrdinalIgnoreCase))
            {
                State = ModState.NoPermission;
                awaitingProbe = false;
            }
        }

        /// <summary>"[MTT] state myspeed=2 subh=5 subv=1 pumps=0 pin=1 god=0 …".</summary>
        private static void ApplyState(string line)
        {
            foreach (string part in line.Substring(ModCommands.StatePrefix.Length).Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) { continue; }
                if (float.TryParse(part[(eq + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out float number))
                {
                    Values[part[..eq]] = number;
                }
            }
            float Get(string key, float fallback) => Values.TryGetValue(key, out float value) ? value : fallback;
            SpeedControls.ApplyServerState(Get("myspeed", 1.0f), Get("subh", 1.0f), Get("subv", 1.0f), Get("pumps", 0.0f) != 0.0f);
            Dummies.ApplyServerState(Get("pin", 1.0f) != 0.0f);
        }

        public static string Describe() => State switch
        {
            ModState.Present => Loc.T("server: mod ok", "сервер: мод есть"),
            ModState.Missing => Loc.T("server: no mod", "сервер: без мода"),
            ModState.NoPermission => Loc.T("server: no rights", "сервер: нет прав"),
            _ => Loc.T("server: ?", "сервер: ?")
        };
    }
}
