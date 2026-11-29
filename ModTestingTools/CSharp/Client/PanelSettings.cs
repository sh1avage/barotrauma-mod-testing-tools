#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Barotrauma.Plugins;
using System.Reflection;

namespace ModTestingTools
{
    /// <summary>
    /// The mod's settings, shown by the game in Settings → Mods → Mod Testing Tools and saved in
    /// &lt;save folder&gt;/ModData/Mod Testing Tools/. Values are read on use: the game loads the saved values after
    /// <see cref="IBarotraumaPlugin.Init"/>, and the player can change them at any time.
    /// </summary>
    internal sealed class PanelSettings
    {
        private readonly ISettingsService service;
        private readonly StringSetting hotkey;
        private readonly BooleanSetting showButton;
        private readonly BooleanSetting escCloses;
        private readonly StringSetting customCommands;
        private readonly StringSetting dummySpecies;
        private readonly StringSetting creatureSpecies;
        private readonly StringSetting subName;
        private readonly StringSetting eventId;

        private string parsedHotkeyText = "";
        private Hotkey parsedHotkey;

        public PanelSettings(ISettingsService service)
        {
            this.service = service;
            hotkey = new StringSetting("hotkey".ToIdentifier(), "F2", Loc.T("Panel hotkey", "Клавиша панели"))
            {
                ToolTip = Loc.T(
                    "Key that opens and closes the panel, e.g. F2, F7, Ctrl+D, Shift+F1. On macOS Ctrl means Cmd (Cmd+D also works), and F keys may need Fn. Empty: no hotkey (use the DEV button or the \"devpanel\" console command).",
                    "Клавиша, открывающая и закрывающая панель: F2, F7, Ctrl+D, Shift+F1… На macOS Ctrl — это Cmd (можно писать Cmd+D), а F-клавиши могут требовать Fn. Пусто — без клавиши (кнопка DEV или команда консоли \"devpanel\")."),
                MaxSize = 32,
                ShowInUI = true,
                SyncMode = SettingSyncMode.NoSync
            };
            showButton = new BooleanSetting("showbutton".ToIdentifier(), true, Loc.T("Show the DEV button on screen", "Показывать кнопку DEV на экране"))
            {
                ToolTip = Loc.T("A small button at the right edge of the screen that opens the panel.", "Маленькая кнопка у правого края экрана, открывающая панель."),
                ShowInUI = true,
                SyncMode = SettingSyncMode.NoSync
            };
            escCloses = new BooleanSetting("esccloses".ToIdentifier(), true, Loc.T("Esc closes the panel", "Esc закрывает панель"))
            {
                ShowInUI = true,
                SyncMode = SettingSyncMode.NoSync
            };
            customCommands = new StringSetting("customcommands".ToIdentifier(), "", Loc.T("Your command buttons", "Свои кнопки-команды"))
            {
                ToolTip = Loc.T(
                    "Buttons on the Main tab, separated by ';' as Label=command. Several commands in one button: separate them with '&&'. Example: Crate=spawnitem metalcrate cursor; Night=lighting && los",
                    "Кнопки на вкладке «Основное» через ';' в виде Название=команда. Несколько команд в одной кнопке — через '&&'. Пример: Ящик=spawnitem metalcrate cursor; Ночь=lighting && los"),
                MaxSize = 4000,
                ShowInUI = true,
                SyncMode = SettingSyncMode.NoSync
            };
            dummySpecies = new StringSetting("dummyspecies".ToIdentifier(), "Crawler", Loc.T("Default dummy creature", "Существо для куклы по умолчанию"))
            {
                ToolTip = Loc.T(
                    "Creature (or job, for a human) that the quick \"Dummy\" buttons spawn, e.g. Crawler, Mudraptor, Husk, mechanic. Any creature can also be picked in the Spawn tab.",
                    "Существо (или профессия — для человека), которое создают быстрые кнопки «Кукла»: Crawler, Mudraptor, Husk, mechanic… Любое существо можно выбрать и на вкладке «Спавн»."),
                MaxSize = 64,
                ShowInUI = true,
                SyncMode = SettingSyncMode.NoSync
            };
            creatureSpecies = new StringSetting("creaturespecies".ToIdentifier(), "Crawler", Loc.T("Default creature", "Существо по умолчанию"))
            {
                ToolTip = Loc.T(
                    "Creature (or job) that the quick \"Creature\" buttons spawn. Easier: the \"Choose\" button next to them in the panel.",
                    "Существо (или профессия), которое создают быстрые кнопки «Существо». Проще — кнопка «Выбор» рядом с ними на панели."),
                MaxSize = 64,
                ShowInUI = true,
                SyncMode = SettingSyncMode.NoSync
            };
            subName = new StringSetting("subname".ToIdentifier(), "", Loc.T("Submarine to spawn", "Подлодка для спавна"))
            {
                ToolTip = Loc.T(
                    "File name of the submarine the \"Spawn sub\" button places. Easier: the \"Choose\" button next to it in the panel.",
                    "Имя файла подлодки, которую ставит кнопка «Создать подлодку». Проще — кнопка «Выбор» рядом с ней на панели."),
                MaxSize = 128,
                ShowInUI = true,
                SyncMode = SettingSyncMode.NoSync
            };
            service.RegisterSetting(hotkey);
            service.RegisterSetting(showButton);
            service.RegisterSetting(escCloses);
            service.RegisterSetting(creatureSpecies);
            eventId = new StringSetting("eventid".ToIdentifier(), "", Loc.T("Event to trigger", "Событие для запуска"))
            {
                ToolTip = Loc.T("Identifier of the event the \"Trigger event\" button starts. Easier: the \"Choose\" button next to it in the panel.",
                                "Идентификатор события для кнопки «Запустить событие». Проще — кнопка «Выбор» рядом с ней на панели."),
                MaxSize = 128,
                ShowInUI = true,
                SyncMode = SettingSyncMode.NoSync
            };
            service.RegisterSetting(subName);
            service.RegisterSetting(eventId);
            service.RegisterSetting(dummySpecies);
            service.RegisterSetting(customCommands);
        }

        public string DummySpecies => dummySpecies.Value ?? "";

        public string CreatureSpecies
        {
            get
            {
                string species = (creatureSpecies.Value ?? "").Trim();
                return species.Length > 0 ? species : "Crawler";
            }
        }

        public void SetDummySpecies(string species)
        {
            dummySpecies.Value = species;
            service.Save();
        }

        public void SetCreatureSpecies(string species)
        {
            creatureSpecies.Value = species;
            service.Save();
        }

        public string SubName => (subName.Value ?? "").Trim();

        public string EventId => (eventId.Value ?? "").Trim();

        public void SetEventId(string id)
        {
            eventId.Value = id;
            service.Save();
        }

        public void SetSubName(string name)
        {
            subName.Value = name;
            service.Save();
        }

        public bool ShowButton => showButton.Value;
        public bool EscCloses => escCloses.Value;

        public Hotkey Hotkey
        {
            get
            {
                string text = hotkey.Value ?? "";
                if (text != parsedHotkeyText)
                {
                    parsedHotkeyText = text;
                    parsedHotkey = Hotkey.Parse(text);
                }
                return parsedHotkey;
            }
        }

        /// <summary>Label → command lines, in the order the player wrote them.</summary>
        public IReadOnlyList<(string Label, string[] Commands)> CustomCommands
        {
            get
            {
                var result = new List<(string, string[])>();
                foreach (string entry in (customCommands.Value ?? "").Split(';'))
                {
                    if (string.IsNullOrWhiteSpace(entry)) { continue; }
                    int separator = entry.IndexOf('=');
                    string label = separator > 0 ? entry[..separator].Trim() : entry.Trim();
                    string commandText = separator > 0 ? entry[(separator + 1)..] : entry;
                    string[] commands = commandText.Split("&&", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (commands.Length == 0 || label.Length == 0) { continue; }
                    result.Add((label, commands));
                }
                return result;
            }
        }

        public void AddCustomCommand(string label, string command)
        {
            label = label.Replace(";", ",").Replace("=", "-").Trim();
            command = command.Replace(";", ",").Trim();
            if (label.Length == 0 || command.Length == 0) { return; }
            string current = (customCommands.Value ?? "").Trim().TrimEnd(';');
            customCommands.Value = current.Length == 0 ? $"{label}={command}" : $"{current}; {label}={command}";
            service.Save();
        }

        public void RemoveCustomCommand(int index)
        {
            var entries = (customCommands.Value ?? "").Split(';').Where(e => !string.IsNullOrWhiteSpace(e)).ToList();
            // Indices follow CustomCommands, which skips malformed entries; map back by recomputing the valid ones.
            int valid = -1;
            for (int i = 0; i < entries.Count; i++)
            {
                string entry = entries[i];
                int separator = entry.IndexOf('=');
                string label = separator > 0 ? entry[..separator].Trim() : entry.Trim();
                string commandText = separator > 0 ? entry[(separator + 1)..] : entry;
                if (label.Length == 0 || commandText.Split("&&", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length == 0) { continue; }
                valid++;
                if (valid != index) { continue; }
                entries.RemoveAt(i);
                customCommands.Value = string.Join("; ", entries.Select(e => e.Trim()));
                service.Save();
                return;
            }
        }
    }

    /// <summary>
    /// A key with optional Ctrl/Shift/Alt, parsed from text such as "F2" or "Ctrl+D".
    ///
    /// The game's Keys enum lives in a MonoGame assembly whose name depends on the platform
    /// (MonoGame.Framework.Windows.NetStandard / .Linux. / .MacOS.); naming the type here would tie this DLL to
    /// Windows. So it is found by reflection, from the parameter of PlayerInput.KeyHit(Keys), and the key is kept
    /// boxed. Everything else the plugin uses comes from platform-neutral assemblies (Barotrauma, BarotraumaCore,
    /// XNATypes, Farseer), so one DLL runs on Windows, Linux and macOS.
    /// </summary>
    internal readonly struct Hotkey
    {
        private static readonly MethodInfo? KeyHitMethod = typeof(PlayerInput)
            .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            .FirstOrDefault(m => m.Name == nameof(PlayerInput.KeyHit) && m.GetParameters() is { Length: 1 } p &&
                                 p[0].ParameterType.IsEnum && p[0].ParameterType.Name == "Keys");

        private static Type? KeysType => KeyHitMethod?.GetParameters()[0].ParameterType;

        /// <summary>A boxed value of the game's Keys enum, or null.</summary>
        public readonly object? Key;
        public readonly bool Ctrl, Shift, Alt;

        private Hotkey(object? key, bool ctrl, bool shift, bool alt)
        {
            Key = key;
            Ctrl = ctrl;
            Shift = shift;
            Alt = alt;
        }

        public bool IsSet => Key != null && Convert.ToInt32(Key) != 0;

        public static Hotkey Parse(string text)
        {
            bool ctrl = false, shift = false, alt = false;
            object? key = null;
            foreach (string rawPart in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string part = rawPart.ToLowerInvariant();
                switch (part)
                {
                    // On macOS the game reads Cmd as Ctrl (PlayerInput.IsCtrlDown), so "Cmd+D" is the same as "Ctrl+D".
                    case "ctrl":
                    case "control":
                    case "cmd":
                    case "command":
                        ctrl = true;
                        break;
                    case "shift":
                        shift = true;
                        break;
                    case "alt":
                    case "option":
                    case "opt":
                        alt = true;
                        break;
                    default:
                        // Single digits are D0..D9 in XNA's Keys.
                        string name = part.Length == 1 && char.IsDigit(part[0]) ? "D" + part : rawPart;
                        if (KeysType == null || !Enum.TryParse(KeysType, name, ignoreCase: true, out key)) { return default; }
                        break;
                }
            }
            return new Hotkey(key, ctrl, shift, alt);
        }

        public bool IsHit()
        {
            if (!IsSet || KeyHitMethod == null) { return false; }
            if (KeyHitMethod.Invoke(null, new[] { Key }) is not true) { return false; }
            return (!Ctrl || PlayerInput.IsCtrlDown()) && (!Shift || PlayerInput.IsShiftDown()) && (!Alt || PlayerInput.IsAltDown());
        }

        public override string ToString()
        {
            if (!IsSet) { return ""; }
            string text = Key!.ToString() ?? "";
            if (Alt) { text = "Alt+" + text; }
            if (Shift) { text = "Shift+" + text; }
            if (Ctrl) { text = "Ctrl+" + text; }
            return text;
        }
    }
}
