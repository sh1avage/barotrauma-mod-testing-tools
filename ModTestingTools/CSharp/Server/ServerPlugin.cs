#nullable enable
using System;
using Barotrauma;
using Barotrauma.Networking;
using Barotrauma.Plugins;

namespace ModTestingTools
{
    /// <summary>
    /// Server side of Mod Testing Tools (DedicatedServer.exe, also when a player hosts from the game). It registers the
    /// mod's console commands (dummies, character and submarine speed, water, fire, full repair) so that the panel can
    /// use them in multiplayer: the client relays them here, they run for the player who sent them. Players need the
    /// permission to use those console commands (the host has it; others: "givecommandperm"), and cheats enabled.
    /// </summary>
    public sealed class ModTestingToolsServerPlugin : IBarotraumaPlugin
    {
        private IDebugConsole? console;
        private SelfTest? selfTest;

        public void Init()
        {
            console = PluginServiceProvider.GetService<IDebugConsole>();
            ModCommands.Register(console);

            var hooks = PluginServiceProvider.GetService<ISimpleHookService>();
            hooks.RegisterHook<PluginOnPostUpdateDelegate>(OnPostUpdate);
            hooks.RegisterHook<PluginClientDisconnectedDelegate>(OnClientDisconnected);

            selfTest = SelfTest.CreateIfRequested();
            DebugConsole.NewMessage("Mod Testing Tools: server commands ready.", Microsoft.Xna.Framework.Color.LightGreen);
        }

        public void OnContentLoaded() { }

        public void Dispose()
        {
            SpeedControls.Reset();
            Dummies.Clear();
            selfTest = null;
        }

        private void OnPostUpdate(float deltaTime)
        {
            try
            {
                Dummies.Update();
                SpeedControls.Update();
                selfTest?.Update(deltaTime);
            }
            catch (Exception e)
            {
                console?.ThrowError("Mod Testing Tools: update failed", e);
            }
        }

        private void OnClientDisconnected(Client client)
        {
            try { SpeedControls.ForgetClient(client); }
            catch (Exception e) { console?.ThrowError("Mod Testing Tools: client cleanup failed", e); }
        }
    }
}
