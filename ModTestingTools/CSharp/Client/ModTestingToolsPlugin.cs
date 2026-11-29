#nullable enable
using System;
using Barotrauma;
using Barotrauma.Plugins;

namespace ModTestingTools
{
    /// <summary>
    /// Client entry point of Mod Testing Tools (Barotrauma 1.15+ loads it from PluginInfo.xml; the server side is
    /// ModTestingToolsServerPlugin). Uses only the game's plugin services: hooks for the update loop, the GUI and the
    /// Esc key, a settings page, console commands. No Harmony patches. The game loads the plugin with the mod (from
    /// the main menu on) and unloads it when the mod is disabled; hooks and commands are removed by the game, the rest
    /// in <see cref="Dispose"/>.
    /// </summary>
    public sealed class ModTestingToolsPlugin : IBarotraumaPlugin
    {
        private static readonly Identifier ResolutionEventId = "ModTestingTools.Resolution".ToIdentifier();

        private IDebugConsole? console;
        private IGameScreen? gameScreen;
        private DevPanel? panel;

        public void Init()
        {
            console = PluginServiceProvider.GetService<IDebugConsole>();
            var settings = new PanelSettings(PluginServiceProvider.GetService<ISettingsService>());
            panel = new DevPanel(settings, ReportError);
            ConsoleFeed.Start();

            var hooks = PluginServiceProvider.GetService<ISimpleHookService>();
            hooks.RegisterHook<PluginOnPostUpdateDelegate>(OnPostUpdate);
            hooks.RegisterHook<PluginGameModeAddToGUIUpdateListDelegate>(OnGameModeAddToGUIUpdateList);
            hooks.RegisterHook<PluginHandleEscapeKeyDelegate>(OnEscapeKey);

            gameScreen = PluginServiceProvider.GetService<IGameScreen>();
            gameScreen.RegisterResolutionChangeEvent(ResolutionEventId, () => panel?.Invalidate());

            console.RegisterCommand("devpanel|mtt",
                "devpanel: open or close the developer panel of Mod Testing Tools (default hotkey F2, see Settings > Mods).",
                CommandFlags.DoNotRelayToServer,
                args => panel?.Toggle());
            ModCommands.Register(console);
        }

        public void OnContentLoaded() { }

        public void Dispose()
        {
            gameScreen?.DeregisterResolutionChangeEvent(ResolutionEventId);
            SpeedControls.Reset();
            Dummies.Clear();
            ConsoleFeed.Stop();
            panel?.Dispose();
            panel = null;
        }

        private void OnPostUpdate(float deltaTime)
        {
            try
            {
                panel?.Update(deltaTime);
                ServerBridge.Update();
                Dummies.Update();
                SpeedControls.Update();
            }
            catch (Exception e) { ReportError("update failed", e); }
        }

        private void OnGameModeAddToGUIUpdateList(GameMode mode)
        {
            try { panel?.AddToGUIUpdateList(); }
            catch (Exception e) { ReportError("GUI update failed", e); }
        }

        private bool OnEscapeKey()
        {
            try { return panel?.HandleEscape() ?? false; }
            catch (Exception e)
            {
                ReportError("Esc handling failed", e);
                return false;
            }
        }

        private bool reportedError;

        /// <summary>Errors go to the F3 console; the first one also opens it, so a broken button isn't silent.</summary>
        private void ReportError(string what, Exception e)
        {
            console?.ThrowError($"Dev Panel: {what}", e);
            if (!reportedError)
            {
                reportedError = true;
                if (!DebugConsole.IsOpen) { DebugConsole.Toggle(); }
            }
        }
    }
}
