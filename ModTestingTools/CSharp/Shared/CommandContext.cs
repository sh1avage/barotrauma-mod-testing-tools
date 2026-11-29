#nullable enable
using System;
using Barotrauma;
using Barotrauma.Networking;
using Microsoft.Xna.Framework;

namespace ModTestingTools
{
    /// <summary>Facts about where the code runs, the same on the client and the server build.</summary>
    internal static class ModEnv
    {
        /// <summary>This process owns the world state: single player, or the server. A multiplayer client doesn't.</summary>
        public static bool Simulates => GameMain.NetworkMember == null || GameMain.NetworkMember.IsServer;

        /// <summary>A round is being played (on the client: and the game screen is shown).</summary>
        public static bool InRound =>
#if CLIENT
            Screen.Selected == GameMain.GameScreen && GameMain.GameSession != null;
#else
            GameMain.GameSession is { IsRunning: true };
#endif
    }

    /// <summary>
    /// Who ran one of the mod's console commands and where to answer. Single player: the local player, answers in the
    /// F3 console. Server: the player who sent it (their cursor and character; answers go to their console) or the
    /// server console itself.
    /// </summary>
    internal sealed class CommandContext
    {
        public readonly Vector2? Cursor;
        public readonly Character? Character;
#if SERVER
        public readonly Client? Client;
#endif
        private readonly Action<string, Color> reply;

        private CommandContext(Vector2? cursor, Character? character, Action<string, Color> reply)
        {
            Cursor = cursor;
            Character = character;
            this.reply = reply;
        }

#if SERVER
        private CommandContext(Vector2? cursor, Character? character, Client? client, Action<string, Color> reply) : this(cursor, character, reply)
        {
            Client = client;
        }

        public static CommandContext ServerConsole() =>
            new CommandContext(null, null, null, (text, color) => DebugConsole.NewMessage(text, color));

        public static CommandContext ForClient(Client client, Vector2 cursor) =>
            new CommandContext(cursor, client.Character, client, (text, color) => GameMain.Server?.SendConsoleMessage(text, client, color));

        /// <summary>A player on a server asked for it (so they get the state line back).</summary>
        public bool IsRemote => Client != null;
#else
        public static CommandContext Local() =>
            new CommandContext(GameMain.GameScreen?.Cam?.ScreenToWorld(PlayerInput.MousePosition), Character.Controlled,
                (text, color) => DebugConsole.NewMessage(text, color));

        public bool IsRemote => false;
#endif

        public void Reply(string text, Color color) => reply(text, color);

        public void Info(string text) => reply(text, Color.LightGreen);

        public void Error(string text) => reply(text, Color.Red);
    }
}
