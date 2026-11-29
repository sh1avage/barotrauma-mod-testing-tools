#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Barotrauma;

namespace ModTestingTools
{
    /// <summary>
    /// Copies the debug console's messages so the panel can show the latest results of its commands.
    /// DebugConsole.NewMessage may run on any thread and calls the handler right away, so messages are queued and
    /// moved to <see cref="Recent"/> on the game thread (<see cref="Pump"/>).
    /// </summary>
    internal static class ConsoleFeed
    {
        private const int MaxMessages = 60;
        private static readonly Identifier HandlerId = "ModTestingTools.ConsoleFeed".ToIdentifier();
        private static readonly ConcurrentQueue<ColoredText> Incoming = new ConcurrentQueue<ColoredText>();
        private static bool registered;

        public static readonly List<ColoredText> Recent = new List<ColoredText>();

        /// <summary>Changes whenever <see cref="Recent"/> changes, so the panel redraws its log only then.</summary>
        public static int Version { get; private set; }

        public static void Start()
        {
            if (registered) { return; }
            DebugConsole.MessageHandler.Register(HandlerId, msg => Incoming.Enqueue(msg));
            registered = true;
        }

        public static void Stop()
        {
            // The handler is a delegate into this plugin's assembly: it must go, or the game can't unload the plugin.
            if (registered)
            {
                DebugConsole.MessageHandler.Deregister(HandlerId);
                registered = false;
            }
            while (Incoming.TryDequeue(out _)) { }
            Recent.Clear();
        }

        public static void Pump()
        {
            bool changed = false;
            while (Incoming.TryDequeue(out ColoredText msg))
            {
                ServerBridge.OnConsoleMessage(msg.Text);
                Recent.Add(msg);
                changed = true;
            }
            if (!changed) { return; }
            if (Recent.Count > MaxMessages) { Recent.RemoveRange(0, Recent.Count - MaxMessages); }
            Version++;
        }
    }
}
