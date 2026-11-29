#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace ModTestingTools
{
    /// <summary>
    /// The developer panel: a draggable window with tabs of buttons for the game's debug commands, a spawn browser,
    /// a command line and the latest console output. Built lazily on first use and rebuilt when the resolution,
    /// the language or the player's own buttons change. Shown only on the game screen (sandbox, campaign, multiplayer,
    /// the sub editor's test mode): the game adds it to the GUI through the plugin hook
    /// PluginGameModeAddToGUIUpdateListDelegate, which GameSession calls while the HUD is visible.
    /// </summary>
    internal sealed partial class DevPanel : IDisposable
    {
        private readonly PanelSettings settings;
        private readonly Action<string, Exception> reportError;

        public bool IsOpen { get; private set; }

        private GUIFrame? frame;
        private GUIButton? devButton;
        private GUIButton? pickOverlay;
        private GUITextBlock? pickLabel;
        private GUITextBlock? cheatsLabel;
        private GUIListBox? logList;
        private GUITextBox? commandBox;
        private GUIFrame? tabContent;

        private readonly List<GUIComponent> pages = new List<GUIComponent>();
        private readonly List<GUIButton> tabButtons = new List<GUIButton>();
        private int selectedTab;

        private readonly List<ToggleButton> toggles = new List<ToggleButton>();
        private readonly List<(GUIComponent Component, Func<bool> IsAvailable)> availability = new List<(GUIComponent, Func<bool>)>();
        /// <summary>Buttons whose text follows a setting (e.g. "Choose: Crawler").</summary>
        private readonly List<(GUIButton Button, Func<string> Text)> dynamicLabels = new List<(GUIButton, Func<string>)>();
        private readonly List<SliderBinding> sliders = new List<SliderBinding>();
        private readonly List<(GUITickBox Box, Func<bool> Get)> tickBoxes = new List<(GUITickBox, Func<bool>)>();
        /// <summary>Set while the panel itself updates tick boxes, so their OnSelected doesn't run a command.</summary>
        private bool syncingTickBoxes;

        /// <summary>A multiplier slider on a logarithmic scale (1x sits where it should, 0.1x..20x stays usable).</summary>
        private sealed class SliderBinding
        {
            public readonly GUIScrollBar Bar;
            public readonly GUITextBlock Label;
            public readonly string Title;
            public readonly float Min, Max;
            public readonly Func<float> Get;
            public float? Shown;

            public SliderBinding(GUIScrollBar bar, GUITextBlock label, string title, float min, float max, Func<float> get)
            {
                Bar = bar;
                Label = label;
                Title = title;
                Min = min;
                Max = max;
                Get = get;
            }

            public float ToScroll(float value) =>
                Math.Clamp(MathF.Log(Math.Clamp(value, Min, Max) / Min) / MathF.Log(Max / Min), 0.0f, 1.0f);

            public float ToValue(float scroll)
            {
                float value = Min * MathF.Pow(Max / Min, Math.Clamp(scroll, 0.0f, 1.0f));
                // Easy to hit round values: 1 snaps, then 0.05 steps below 1, 0.1 below 10, whole numbers above.
                if (Math.Abs(value - 1.0f) < 0.04f) { return 1.0f; }
                value = value < 1.0f ? MathF.Round(value * 20.0f) / 20.0f : value < 10.0f ? MathF.Round(value * 10.0f) / 10.0f : MathF.Round(value);
                return Math.Clamp(value, Min, Max);
            }
        }

        private int shownLogVersion = -1;
        private LanguageIdentifier builtLanguage;
        private string builtCustomCommands = "";
        private Point dragOffset;

        // Cursor targeting: the panel hides, a transparent full-screen button catches the next click in the world.
        private string? pickDescription;
        private string[]? pickCommands;

        // Grid building state (see AddButton).
        private GUILayoutGroup? currentRow;
        private int currentRowCount;

        private int RowHeight => GUI.IntScale(30);

        private sealed class ToggleButton
        {
            public readonly GUIButton Button;
            public readonly string Label;
            /// <summary>null: unknown (a server-side switch on a server without this mod).</summary>
            public readonly Func<bool?> IsOn;
            public bool? ShownState;
            public bool Shown;

            public ToggleButton(GUIButton button, string label, Func<bool?> isOn)
            {
                Button = button;
                Label = label;
                IsOn = isOn;
            }
        }

        public DevPanel(PanelSettings settings, Action<string, Exception> reportError)
        {
            this.settings = settings;
            this.reportError = reportError;
        }

        // ------------------------------------------------------------------ open / close / hooks

        public void Toggle()
        {
            // With the HUD hidden the open panel isn't visible either: the key brings both back instead of closing.
            if (IsOpen && !GUI.DisableHUD) { Close(); } else { Open(); }
        }

        public void Open()
        {
            if (!DevCommands.InGame)
            {
                DebugConsole.NewMessage(Loc.T(
                    "[Dev Panel] The panel works in a round: sandbox, campaign, multiplayer or the sub editor's test mode.",
                    "[Dev Panel] Панель работает в раунде: песочница, кампания, мультиплеер или тест в редакторе подлодок."), Color.Orange);
                return;
            }
            // The panel is drawn with the HUD; bring the HUD back if it was hidden ("togglehud").
            if (GUI.DisableHUD) { DebugConsole.ExecuteCommand("togglehud"); }
            buildFailed = false;
            IsOpen = true;
            ServerBridge.RequestState();
            SoundPlayer.PlayUISound(GUISoundType.Select);
        }

        public void Close()
        {
            IsOpen = false;
            CancelPick();
            ClosePicker();
            if (commandBox != null && commandBox.Selected) { commandBox.Deselect(); }
        }

        /// <summary>Drop the built GUI (it is rebuilt on next use), e.g. after a resolution change.</summary>
        public void Invalidate()
        {
            if (frame != null) { dragOffset = frame.RectTransform.ScreenSpaceOffset; }
            if (commandBox != null && commandBox.Selected) { commandBox.Deselect(); }
            if (spawnSearch != null && spawnSearch.Selected) { spawnSearch.Deselect(); }
            // These are children of GUI.Canvas: detach them, or the canvas keeps every old copy (and, after the mod is
            // disabled, keeps delegates into this assembly alive, so the game couldn't unload it).
            Detach(frame);
            Detach(devButton);
            Detach(pickOverlay);
            frame = null;
            devButton = null;
            pickOverlay = null;
            pickLabel = null;
            cheatsLabel = null;
            logList = null;
            commandBox = null;
            tabContent = null;
            pages.Clear();
            tabButtons.Clear();
            toggles.Clear();
            availability.Clear();
            dynamicLabels.Clear();
            tickBoxes.Clear();
            sliders.Clear();
            ResetSpawnBrowser();
        }

        private static void Detach(GUIComponent? component)
        {
            if (component?.RectTransform != null) { component.RectTransform.Parent = null; }
        }

        public void Dispose()
        {
            IsOpen = false;
            pickCommands = null;
            Invalidate();
        }

        /// <summary>Esc: cancel targeting, then close the panel. Returns true when the key was used.</summary>
        public bool HandleEscape()
        {
            if (pickCommands != null)
            {
                CancelPick();
                return true;
            }
            if (IsOpen && PickerOpen)
            {
                ClosePicker();
                return true;
            }
            if (IsOpen && settings.EscCloses && DevCommands.InGame)
            {
                Close();
                return true;
            }
            return false;
        }

        /// <summary>From the plugin's GameMode GUI hook: puts the panel (or the DEV button) on the GUI update list.</summary>
        public void AddToGUIUpdateList()
        {
            if (!DevCommands.InGame) { return; }
            EnsureBuilt();
            if (pickCommands != null)
            {
                pickOverlay?.AddToGUIUpdateList(order: 1);
            }
            else if (IsOpen)
            {
                frame?.AddToGUIUpdateList(order: 1);
            }
            else if (settings.ShowButton)
            {
                devButton?.AddToGUIUpdateList(order: 1);
            }
        }

        /// <summary>From the plugin's post-update hook, every update.</summary>
        public void Update(float deltaTime)
        {
            ConsoleFeed.Pump();
            DevCommands.TrackControlledCharacter();
            if (!DevCommands.InGame)
            {
                CancelPick();
                return;
            }

            if (GameMain.WindowActive && GUI.KeyboardDispatcher.Subscriber is not GUITextBox && settings.Hotkey.IsHit())
            {
                Toggle();
            }

            if (pickCommands != null)
            {
                if (PlayerInput.SecondaryMouseButtonClicked()) { CancelPick(); }
                else if (pickLabel != null)
                {
                    pickLabel.RectTransform.AbsoluteOffset = (PlayerInput.MousePosition + new Vector2(GUI.IntScale(18), GUI.IntScale(18))).ToPoint();
                }
            }

            if (!IsOpen || frame == null) { return; }
            if (builtLanguage != GameSettings.CurrentConfig.Language || builtCustomCommands != CustomCommandsSignature())
            {
                Invalidate();
                return;
            }
            RefreshStates();
            RefreshLog();
            UpdateSpawnSearch(deltaTime);
        }

        private void RefreshStates()
        {
            foreach (ToggleButton toggle in toggles)
            {
                bool? on;
                try { on = toggle.IsOn(); }
                catch { on = null; }
                if (toggle.Shown && toggle.ShownState == on) { continue; }
                toggle.Shown = true;
                toggle.ShownState = on;
                toggle.Button.Selected = on == true;
                string state = on switch { true => Loc.T("ON", "ВКЛ"), false => Loc.T("OFF", "ВЫКЛ"), null => "?" };
                toggle.Button.Text = $"{toggle.Label}: {state}";
            }
            foreach ((GUIComponent component, Func<bool> isAvailable) in availability)
            {
                bool available;
                try { available = isAvailable(); }
                catch { available = false; }
                if (component.Enabled != available) { component.Enabled = available; }
            }
            foreach ((GUIButton button, Func<string> text) in dynamicLabels)
            {
                string value;
                try { value = text(); }
                catch { continue; }
                if (button.Text.Value != value) { button.Text = value; }
            }
            syncingTickBoxes = true;
            try
            {
                foreach ((GUITickBox box, Func<bool> get) in tickBoxes)
                {
                    bool value = get();
                    if (box.Selected != value) { box.Selected = value; }
                }
            }
            finally { syncingTickBoxes = false; }
            foreach (SliderBinding slider in sliders)
            {
                if (GUIScrollBar.DraggingBar == slider.Bar) { continue; }
                float value = slider.Get();
                if (slider.Shown == value) { continue; }
                slider.Shown = value;
                slider.Bar.BarScroll = slider.ToScroll(value);
                slider.Label.Text = $"{slider.Title}: {SpeedControls.Format(value)}";
            }
            if (cheatsLabel != null)
            {
                bool cheats = DevCommands.CheatsActive;
                string cheatsText = cheats ? Loc.T("cheats: on", "читы: вкл") : Loc.T("cheats: off", "читы: выкл");
                cheatsLabel.Text = DevCommands.Offline ? cheatsText : cheatsText + "\n" + ServerBridge.Describe();
                cheatsLabel.TextColor = cheats ? GUIStyle.Orange : GUIStyle.TextColorDim;
            }
        }

        private double nextLogRefreshTime;

        private void RefreshLog()
        {
            if (logList == null || shownLogVersion == ConsoleFeed.Version) { return; }
            // A message every frame (an error loop, say) shouldn't rebuild the list every frame.
            if (Timing.TotalTime < nextLogRefreshTime) { return; }
            nextLogRefreshTime = Timing.TotalTime + 0.25;
            shownLogVersion = ConsoleFeed.Version;
            logList.Content.ClearChildren();
            foreach (ColoredText msg in ConsoleFeed.Recent.Skip(Math.Max(0, ConsoleFeed.Recent.Count - 30)))
            {
                var textBlock = new GUITextBlock(new RectTransform(new Point(logList.Content.Rect.Width - GUI.IntScale(6), 0), logList.Content.RectTransform),
                    RichString.Rich(msg.Text), textColor: msg.Color, font: GUIStyle.SmallFont, wrap: true)
                {
                    CanBeFocused = false
                };
                textBlock.RectTransform.NonScaledSize = new Point(textBlock.RectTransform.NonScaledSize.X, Math.Max((int)textBlock.TextSize.Y, GUI.IntScale(14)));
            }
            logList.RecalculateChildren();
            logList.UpdateScrollBarSize();
            logList.BarScroll = 1.0f;
        }

        // ------------------------------------------------------------------ actions

        /// <summary>Every button goes through here: a failing action is reported, never thrown into the game loop.</summary>
        private void Safe(string what, Action action)
        {
            try { action(); }
            catch (Exception e) { reportError($"\"{what}\" failed", e); }
        }

        private void StartPick(string description, params string[] commands)
        {
            DevCommands.WithCheats(commands.Any(DevCommands.IsCheat), () =>
            {
                pickDescription = description;
                pickCommands = commands;
                if (pickLabel != null)
                {
                    pickLabel.Text = $"{description}\n{Loc.T("LMB: here  ·  Shift+LMB: several  ·  RMB/Esc: cancel", "ЛКМ: сюда  ·  Shift+ЛКМ: несколько  ·  ПКМ/Esc: отмена")}";
                }
            });
        }

        private void CancelPick()
        {
            pickCommands = null;
            pickDescription = null;
        }

        private void OnPickClicked()
        {
            string[]? commands = pickCommands;
            if (commands == null) { return; }
            Safe(pickDescription ?? "pick", () =>
            {
                foreach (string command in commands) { DebugConsole.ExecuteCommand(command); }
            });
            if (!PlayerInput.IsShiftDown()) { CancelPick(); }
        }

        private void Confirm(string header, string text, Action onYes)
        {
            var box = new GUIMessageBox(header, text, new LocalizedString[] { Loc.T("Yes", "Да"), Loc.T("Cancel", "Отмена") });
            box.Buttons[0].OnClicked = (button, obj) =>
            {
                box.Close();
                Safe(header, onYes);
                return true;
            };
            box.Buttons[1].OnClicked = box.Close;
        }

        private void RunCommandBox()
        {
            if (commandBox == null) { return; }
            string text = commandBox.Text.Trim();
            if (text.Length == 0) { return; }
            Safe(text, () => DevCommands.Run(text.Split("&&", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
            commandBox.Text = "";
        }

        private void SaveCommandBoxAsButton()
        {
            if (commandBox == null) { return; }
            string command = commandBox.Text.Trim();
            if (command.Length == 0)
            {
                DebugConsole.NewMessage(Loc.T(
                    "[Dev Panel] Type a command first, then press + to keep it as a button on the Main tab.",
                    "[Dev Panel] Сначала впишите команду, затем «+» — она станет кнопкой на вкладке «Основное»."), Color.Orange);
                return;
            }
            string label = ToolBox.SplitCommand(command.Split("&&")[0]).FirstOrDefault() ?? command;
            if (command.Length <= 24) { label = command; }
            settings.AddCustomCommand(label, command);
            commandBox.Text = "";
            DebugConsole.NewMessage(Loc.T($"[Dev Panel] Added the button \"{label}\".", $"[Dev Panel] Добавлена кнопка «{label}»."), Color.LightGreen);
        }

        /// <summary>The settings the built panel shows; when it changes, the panel is rebuilt.</summary>
        private string CustomCommandsSignature() =>
            string.Join("|", settings.CustomCommands.Select(c => c.Label + "=" + string.Join("&&", c.Commands)));

        // ------------------------------------------------------------------ building the GUI

        /// <summary>Set when building failed, so the error is reported once instead of every frame; opening the
        /// panel again retries.</summary>
        private bool buildFailed;

        private void EnsureBuilt()
        {
            if (frame != null || buildFailed) { return; }
            try
            {
                Build();
            }
            catch (Exception e)
            {
                reportError("building the panel failed", e);
                Invalidate();
                buildFailed = true;
                IsOpen = false;
            }
        }

        private void Build()
        {
            toggles.Clear();
            availability.Clear();
            dynamicLabels.Clear();
            tickBoxes.Clear();
            sliders.Clear();
            pages.Clear();
            tabButtons.Clear();
            shownLogVersion = -1;
            ResetSpawnBrowser();
            builtLanguage = GameSettings.CurrentConfig.Language;
            builtCustomCommands = CustomCommandsSignature();

            string hotkey = settings.Hotkey.ToString();

            // --- the small DEV button at the right edge
            devButton = new GUIButton(new RectTransform(new Point(GUI.IntScale(56), GUI.IntScale(28)), GUI.Canvas, Anchor.CenterRight)
            {
                AbsoluteOffset = new Point(GUI.IntScale(6), -GUI.IntScale(120))
            }, "DEV", style: "GUIButtonSmall")
            {
                ToolTip = Loc.T("Developer panel", "Панель разработчика") + (hotkey.Length > 0 ? $" ({hotkey})" : ""),
                OnClicked = (button, obj) => { Safe("open", Open); return true; }
            };

            // --- targeting overlay
            pickOverlay = new GUIButton(new RectTransform(Vector2.One, GUI.Canvas), style: null)
            {
                Color = Color.Transparent,
                HoverColor = Color.Transparent,
                PressedColor = Color.Transparent,
                SelectedColor = Color.Transparent,
                DisabledColor = Color.Transparent,
                OnClicked = (button, obj) => { OnPickClicked(); return true; }
            };
            pickLabel = new GUITextBlock(new RectTransform(new Point(GUI.IntScale(420), GUI.IntScale(50)), pickOverlay.RectTransform), "",
                textColor: GUIStyle.Yellow, font: GUIStyle.SmallFont, wrap: true, style: "InnerFrame")
            {
                CanBeFocused = false,
                Padding = new Vector4(GUI.IntScale(6))
            };

            // --- the panel
            frame = new GUIFrame(new RectTransform(new Vector2(0.28f, 0.82f), GUI.Canvas, Anchor.CenterRight)
            {
                MinSize = new Point(GUI.IntScale(440), GUI.IntScale(560)),
                AbsoluteOffset = new Point(GUI.IntScale(12), 0)
            });
            frame.RectTransform.ScreenSpaceOffset = dragOffset;

            var padded = new GUILayoutGroup(new RectTransform(new Vector2(0.94f, 0.96f), frame.RectTransform, Anchor.Center))
            {
                Stretch = true,
                AbsoluteSpacing = GUI.IntScale(5)
            };

            // header: title, cheats state, close; dragging the header moves the panel
            var header = new GUIFrame(new RectTransform(new Vector2(1.0f, 0.055f), padded.RectTransform) { MinSize = new Point(0, GUI.IntScale(30)) }, style: null);
            new GUIDragHandle(new RectTransform(Vector2.One, header.RectTransform), frame.RectTransform, style: null)
            {
                ToolTip = Loc.T("Drag to move the panel", "Перетащите, чтобы сдвинуть панель")
            };
            new GUITextBlock(new RectTransform(new Vector2(0.55f, 1.0f), header.RectTransform),
                Loc.T("Dev Panel", "Панель разработчика"), font: GUIStyle.SubHeadingFont)
            {
                CanBeFocused = false,
                AutoScaleHorizontal = true
            };
            cheatsLabel = new GUITextBlock(new RectTransform(new Vector2(0.3f, 1.0f), header.RectTransform, Anchor.TopRight) { AbsoluteOffset = new Point(GUI.IntScale(36), 0) },
                "", font: GUIStyle.SmallFont, textAlignment: Alignment.CenterRight)
            {
                CanBeFocused = false
            };
            new GUIButton(new RectTransform(new Point(GUI.IntScale(30), GUI.IntScale(30)), header.RectTransform, Anchor.CenterRight), "X", style: "GUIButtonSmall")
            {
                ToolTip = Loc.T("Close", "Закрыть") + (hotkey.Length > 0 ? $" ({hotkey})" : ""),
                OnClicked = (button, obj) => { Close(); return true; }
            };

            // tabs
            var tabRow = new GUILayoutGroup(new RectTransform(new Vector2(1.0f, 0.05f), padded.RectTransform) { MinSize = new Point(0, GUI.IntScale(28)) }, isHorizontal: true)
            {
                Stretch = true,
                AbsoluteSpacing = GUI.IntScale(2)
            };
            // The pages lie on top of each other here; only the selected one is visible.
            tabContent = new GUIFrame(new RectTransform(new Vector2(1.0f, 0.62f), padded.RectTransform), style: null)
            {
                CanBeFocused = false
            };

            AddTab(tabRow, Loc.T("Main", "Основное"), BuildMainPage);
            AddTab(tabRow, Loc.T("Sub", "Подлодка"), BuildSubmarinePage);
            AddTab(tabRow, Loc.T("Characters", "Персонажи"), BuildCharactersPage);
            AddTab(tabRow, Loc.T("Spawn", "Спавн"), null, BuildSpawnPage);
            AddTab(tabRow, Loc.T("Debug", "Отладка"), BuildDebugPage);
            SelectTab(Math.Clamp(selectedTab, 0, pages.Count - 1));

            // command line
            var commandRow = new GUILayoutGroup(new RectTransform(new Vector2(1.0f, 0.05f), padded.RectTransform) { MinSize = new Point(0, GUI.IntScale(28)) }, isHorizontal: true)
            {
                Stretch = true,
                AbsoluteSpacing = GUI.IntScale(4)
            };
            commandBox = new GUITextBox(new RectTransform(new Vector2(0.72f, 1.0f), commandRow.RectTransform), "", font: GUIStyle.SmallFont, createPenIcon: false)
            {
                ToolTip = Loc.T(
                    "Any console command (as in F3). Several: separate with &&. Enter runs it.",
                    "Любая команда консоли (как в F3). Несколько — через &&. Enter — выполнить."),
                OverflowClip = true
            };
            commandBox.OnEnterPressed = (textBox, text) => { RunCommandBox(); return true; };
            new GUIButton(new RectTransform(new Vector2(0.16f, 1.0f), commandRow.RectTransform), Loc.T("Run", "Выполнить"), style: "GUIButtonSmall")
            {
                OnClicked = (button, obj) => { RunCommandBox(); return true; }
            }.TextBlock.AutoScaleHorizontal = true;
            new GUIButton(new RectTransform(new Vector2(0.12f, 1.0f), commandRow.RectTransform), "+", style: "GUIButtonSmall")
            {
                ToolTip = Loc.T("Keep this command as a button on the Main tab", "Сохранить команду кнопкой на вкладке «Основное»"),
                OnClicked = (button, obj) => { Safe("save button", SaveCommandBoxAsButton); return true; }
            };

            // console output
            logList = new GUIListBox(new RectTransform(new Vector2(1.0f, 0.2f), padded.RectTransform), style: "InnerFrame")
            {
                OnSelected = (component, obj) => false,
                AutoHideScrollBar = false
            };

            padded.Recalculate();
            // Last child of the panel, so it lies over everything else in it.
            BuildCreaturePicker();
            RefreshStates();
            RefreshLog();
        }

        /// <summary>A tab: either a scrolling grid of buttons (<paramref name="fillList"/>) or a free layout.</summary>
        private void AddTab(GUILayoutGroup tabRow, string title, Action<GUIListBox>? fillList, Action<GUIFrame>? fillFrame = null)
        {
            int index = pages.Count;
            var tabButton = new GUIButton(new RectTransform(new Vector2(0.2f, 1.0f), tabRow.RectTransform), title, style: "GUITabButton")
            {
                OnClicked = (button, obj) => { SelectTab(index); return true; }
            };
            tabButton.TextBlock.AutoScaleHorizontal = true;
            tabButtons.Add(tabButton);

            var container = new GUIFrame(new RectTransform(Vector2.One, tabContent!.RectTransform), style: null)
            {
                Visible = false,
                CanBeFocused = false
            };
            pages.Add(container);
            currentRow = null;
            if (fillList != null)
            {
                var list = new GUIListBox(new RectTransform(Vector2.One, container.RectTransform), style: null)
                {
                    OnSelected = (component, obj) => false,
                    Spacing = GUI.IntScale(3)
                };
                fillList(list);
            }
            else
            {
                fillFrame?.Invoke(container);
            }
            currentRow = null;
        }

        private void SelectTab(int index)
        {
            selectedTab = index;
            for (int i = 0; i < pages.Count; i++)
            {
                pages[i].Visible = i == index;
                tabButtons[i].Selected = i == index;
            }
            if (commandBox != null && commandBox.Selected) { commandBox.Deselect(); }
            if (index == spawnTabIndex) { Safe("spawn list", OnSpawnTabShown); }
        }

        private void AddHeader(GUIListBox page, string text)
        {
            currentRow = null;
            new GUITextBlock(new RectTransform(new Vector2(1.0f, 0.0f), page.Content.RectTransform) { MinSize = new Point(0, GUI.IntScale(26)) },
                text, font: GUIStyle.SubHeadingFont, textColor: GUIStyle.TextColorBright, textAlignment: Alignment.BottomLeft)
            {
                CanBeFocused = false
            };
        }

        private void AddNote(GUIListBox page, string text)
        {
            currentRow = null;
            // The text block is the row itself, full width. Its height must follow the wrapped text whenever the width
            // changes: GUIListBox narrows its content when its scroll bar appears (often after this note was made), the
            // text then wraps into more lines, and with a fixed height the next buttons were drawn over it (v1.2.1 bug).
            // GUIListBox lays its rows out by their current height every update, so updating MinSize is enough.
            var block = new GUITextBlock(new RectTransform(new Vector2(1.0f, 0.0f), page.Content.RectTransform) { MinSize = new Point(0, GUI.IntScale(20)) },
                text, font: GUIStyle.SmallFont, textColor: GUIStyle.TextColorDim, wrap: true)
            {
                CanBeFocused = false,
                Padding = new Vector4(GUI.IntScale(4), GUI.IntScale(2), GUI.IntScale(4), GUI.IntScale(2))
            };
            FitNoteHeight(block);
            // GUITextBlock re-wraps on SizeChanged (subscribed in its constructor, so before this handler).
            block.RectTransform.SizeChanged += () => FitNoteHeight(block);
        }

        private static void FitNoteHeight(GUITextBlock block)
        {
            int height = (int)Math.Ceiling(block.TextSize.Y + block.Padding.Y + block.Padding.W) + GUI.IntScale(4);
            if (block.RectTransform.MinSize.Y != height) { block.RectTransform.MinSize = new Point(0, height); }
        }

        /// <summary>A button in a two-column grid (or a full-width one).</summary>
        private GUIButton AddButton(GUIListBox page, string label, string tooltip, Action onClick, Func<bool>? isAvailable = null, bool wide = false)
        {
            if (wide || currentRow == null || currentRowCount >= 2)
            {
                currentRow = new GUILayoutGroup(new RectTransform(new Vector2(1.0f, 0.0f), page.Content.RectTransform) { MinSize = new Point(0, RowHeight) }, isHorizontal: true)
                {
                    RelativeSpacing = 0.02f,
                    CanBeFocused = false
                };
                currentRowCount = 0;
            }
            var button = new GUIButton(new RectTransform(new Vector2(wide ? 1.0f : 0.49f, 1.0f), currentRow.RectTransform), label, style: "GUIButtonSmall")
            {
                ToolTip = RichString.Rich(tooltip),
                OnClicked = (b, obj) => { Safe(label, onClick); return true; }
            };
            button.TextBlock.AutoScaleHorizontal = true;
            currentRowCount = wide ? 2 : currentRowCount + 1;
            if (isAvailable != null) { availability.Add((button, isAvailable)); }
            return button;
        }

        /// <summary>A button that runs console commands; the tooltip shows them.</summary>
        private GUIButton AddCommand(GUIListBox page, string label, string description, string[] commands, Func<bool>? isAvailable = null, bool wide = false) =>
            AddButton(page, label, WithCommand(description, commands), () => DevCommands.Run(commands), isAvailable, wide);

        /// <summary>Tooltip text: the description, then the console command(s) the button runs.</summary>
        private static string WithCommand(string description, params string[] commands) =>
            description + "\n‖color:gui.orange‖> " + string.Join("  &&  ", commands).Replace("‖", "") + "‖end‖";

        /// <summary>A button showing ON/OFF; <paramref name="isOn"/> is read every frame.</summary>
        private GUIButton AddToggle(GUIListBox page, string label, string description, Func<bool?> isOn, Action onClick, string? command = null, Func<bool>? isAvailable = null)
        {
            string tooltip = command == null ? description : WithCommand(description, command);
            GUIButton button = AddButton(page, label, tooltip, onClick, isAvailable);
            toggles.Add(new ToggleButton(button, label, isOn));
            return button;
        }

        private GUIButton AddToggleCommand(GUIListBox page, string label, string description, string command, Func<bool?> isOn, Func<bool>? isAvailable = null) =>
            AddToggle(page, label, description, isOn, () => DevCommands.Run(command), command, isAvailable);

        private GUIButton AddPick(GUIListBox page, string label, string description, string pickText, params string[] commands) =>
            AddButton(page, label, WithCommand(description, commands), () => StartPick(pickText, commands));

        // ------------------------------------------------------------------ availability helpers

        private static bool HasCharacter() => Character.Controlled != null;
        private static bool HasMainSub() => Submarine.MainSub != null;
        private static bool IsCampaign() => GameMain.GameSession?.Campaign != null;
        private static bool Offline() => DevCommands.Offline;

        /// <summary>
        /// A switch that lives where the world is simulated: in single player read it here; in multiplayer the
        /// client's copy never changes (the command ran on the server), so use the server's state line, which needs
        /// the mod on the server. Without it the state is unknown and the button shows "?".
        /// </summary>
        private static Func<bool?> FromServer(string key, Func<bool> local, Func<float, bool>? map = null) => () =>
        {
            if (DevCommands.Offline) { return local(); }
            if (ServerBridge.TryGet(key, out float value)) { return map?.Invoke(value) ?? value != 0.0f; }
            return null;
        };

        /// <summary>The mod's own commands can run: single player, or a server that has the mod.</summary>
        private static bool ModOk() => ServerBridge.ModCommandsAvailable;

        private string DummySpecies => settings.DummySpecies.Trim() is { Length: > 0 } species ? species : Dummies.FallbackSpecies;

        // ------------------------------------------------------------------ quick creature / dummy buttons
        // The species is read when clicked (and shown on the "Choose" button), so a new choice applies at once.

        private void AddCreaturePick(GUIListBox page) =>
            AddButton(page, Loc.T("Creature -> cursor", "Существо -> курсор"),
                WithCommand(Loc.T("Spawns the chosen creature (or human, by job) where you click. Shift+click: several.",
                                  "Создаёт выбранное существо (или человека по профессии) там, где щёлкнете. Shift+щелчок — несколько."),
                    "spawn <creature> cursor"),
                () => StartPick(Loc.T($"Click where to spawn: {CreatureLabel(settings.CreatureSpecies)}", $"Щёлкните, где создать: {CreatureLabel(settings.CreatureSpecies)}"),
                    $"spawn {DevCommands.Quote(settings.CreatureSpecies)} cursor"));

        private void AddDummyPick(GUIListBox page) =>
            AddButton(page, Loc.T("Dummy -> cursor", "Кукла -> курсор"),
                WithCommand(Loc.T("A creature with its AI off that stays in place, for testing weapons and effects. Click a spot to place it.",
                                  "Существо без ИИ, которое стоит на месте: проверять оружие и эффекты. Щёлкните по месту, чтобы поставить."),
                    "dummy <creature> cursor"),
                () => StartPick(Loc.T($"Click where to put the dummy: {CreatureLabel(DummySpecies)}", $"Щёлкните, куда поставить куклу: {CreatureLabel(DummySpecies)}"),
                    $"dummy {DevCommands.Quote(DummySpecies)} cursor"),
                ModOk);

        private void AddCreatureChooser(GUIListBox page)
        {
            GUIButton button = AddButton(page, "",
                Loc.T("Choose the creature for the quick \"Creature\" buttons: every creature and job of the game and of your mods.",
                      "Выбрать существо для быстрых кнопок «Существо»: все существа и профессии игры и ваших модов."),
                () => OpenCreaturePicker(Loc.T("Creature to spawn", "Какое существо создавать"), settings.CreatureSpecies, entry =>
                {
                    settings.SetCreatureSpecies(entry.Id);
                    DebugConsole.NewMessage(Loc.T($"Creature for the quick buttons: {entry.Name}", $"Существо для быстрых кнопок: {entry.Name}"), Color.LightGreen);
                }));
            dynamicLabels.Add((button, () => Loc.T("Choose: ", "Выбор: ") + CreatureLabel(settings.CreatureSpecies)));
        }

        /// <summary>"Sub -> cursor": with no submarine chosen yet, the picker opens first.</summary>
        private void SpawnChosenSub()
        {
            string name = settings.SubName;
            if (name.Length == 0 || !SubmarineInfo.SavedSubmarines.Any(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                ChooseSub(spawnAfter: true);
                return;
            }
            StartPick(Loc.T($"Click where to place {SubLabel(name)}", $"Щёлкните, куда поставить: {SubLabel(name)}"),
                $"spawnsub {DevCommands.Quote(name)}");
        }

        /// <summary>"Trigger event": with no event chosen yet, the picker opens first.</summary>
        private void TriggerChosenEvent()
        {
            string id = settings.EventId;
            if (id.Length == 0 || !EventSet.GetAllEventPrefabs().Any(p => p.Identifier == id.ToIdentifier()))
            {
                ChooseEvent(triggerAfter: true);
                return;
            }
            DevCommands.Run($"{(IsTraitorEvent(id) ? "triggertraitorevent" : "triggerevent")} {DevCommands.Quote(id)}");
        }

        private void ChooseEvent(bool triggerAfter) =>
            OpenEventPicker(Loc.T("Event to trigger", "Какое событие запустить"), settings.EventId, entry =>
            {
                settings.SetEventId(entry.Id);
                DebugConsole.NewMessage(Loc.T($"Event to trigger: {EventLabel(entry.Id)}", $"Событие для запуска: {EventLabel(entry.Id)}"), Color.LightGreen);
                if (triggerAfter) { TriggerChosenEvent(); }
            });

        private void ChooseSub(bool spawnAfter) =>
            OpenSubmarinePicker(Loc.T("Submarine to spawn", "Какую подлодку создать"), settings.SubName, entry =>
            {
                settings.SetSubName(entry.Id);
                DebugConsole.NewMessage(Loc.T($"Submarine to spawn: {SubLabel(entry.Id)}", $"Подлодка для спавна: {SubLabel(entry.Id)}"), Color.LightGreen);
                if (spawnAfter) { SpawnChosenSub(); }
            });

        private void AddDummyChooser(GUIListBox page)
        {
            GUIButton button = AddButton(page, "",
                Loc.T("Choose the creature for the quick \"Dummy\" buttons: every creature and job of the game and of your mods.",
                      "Выбрать существо для быстрых кнопок «Кукла»: все существа и профессии игры и ваших модов."),
                () => OpenCreaturePicker(Loc.T("Creature for dummies", "Какое существо делать куклой"), DummySpecies, entry =>
                {
                    settings.SetDummySpecies(entry.Id);
                    DebugConsole.NewMessage(Loc.T($"Creature for the dummy buttons: {entry.Name}", $"Существо для кукол: {entry.Name}"), Color.LightGreen);
                }));
            dynamicLabels.Add((button, () => Loc.T("Choose: ", "Выбор: ") + CreatureLabel(DummySpecies)));
        }

        // ------------------------------------------------------------------ speed sliders

        /// <summary>A full-width row: "Title: x1.5", a logarithmic slider, and an "x1" reset button.
        /// Moving the slider previews the value; releasing it runs <paramref name="commandFor"/> (a console command,
        /// so the cheat prompt and the console log work as for buttons).</summary>
        private void AddSpeedSlider(GUIListBox page, string title, string tooltip, float min, float max, Func<float> get, Func<float, string> commandFor)
        {
            currentRow = null;
            var row = new GUILayoutGroup(new RectTransform(new Vector2(1.0f, 0.0f), page.Content.RectTransform) { MinSize = new Point(0, RowHeight) },
                isHorizontal: true, childAnchor: Anchor.CenterLeft)
            {
                RelativeSpacing = 0.02f,
                CanBeFocused = false
            };
            var label = new GUITextBlock(new RectTransform(new Vector2(0.38f, 1.0f), row.RectTransform), title, font: GUIStyle.SmallFont, textAlignment: Alignment.CenterLeft)
            {
                ToolTip = RichString.Rich(tooltip),
                AutoScaleHorizontal = true
            };
            var bar = new GUIScrollBar(new RectTransform(new Vector2(0.44f, 0.7f), row.RectTransform), barSize: 0.1f, style: "GUISlider")
            {
                ToolTip = RichString.Rich(tooltip)
            };
            var slider = new SliderBinding(bar, label, title, min, max, get);
            bar.OnMoved = (scrollBar, scroll) =>
            {
                label.Text = $"{title}: {SpeedControls.Format(slider.ToValue(scroll))}";
                return true;
            };
            bar.OnReleased = (scrollBar, scroll) =>
            {
                float value = slider.ToValue(scroll);
                slider.Shown = null; // show the real value again (unchanged if the cheat prompt was cancelled)
                Safe(title, () => DevCommands.Run(commandFor(value)));
                return true;
            };
            var reset = new GUIButton(new RectTransform(new Vector2(0.14f, 1.0f), row.RectTransform), "x1", style: "GUIButtonSmall")
            {
                ToolTip = Loc.T("Back to normal speed", "Вернуть обычную скорость"),
                OnClicked = (b, obj) => { Safe(title, () => DevCommands.Run(commandFor(1.0f))); return true; }
            };
            sliders.Add(slider);
            availability.Add((bar, ModOk));
            availability.Add((reset, ModOk));
        }

        /// <summary>A row of small preset buttons ("x0.5", "x2"...).</summary>
        private void AddSpeedPresets(GUIListBox page, float[] values, Func<float, string> commandFor)
        {
            currentRow = null;
            var row = new GUILayoutGroup(new RectTransform(new Vector2(1.0f, 0.0f), page.Content.RectTransform) { MinSize = new Point(0, GUI.IntScale(26)) },
                isHorizontal: true)
            {
                RelativeSpacing = 0.015f,
                CanBeFocused = false
            };
            float width = (1.0f - 0.015f * (values.Length - 1)) / values.Length;
            foreach (float value in values)
            {
                var button = new GUIButton(new RectTransform(new Vector2(width, 1.0f), row.RectTransform), SpeedControls.Format(value), style: "GUIButtonSmall")
                {
                    OnClicked = (b, obj) => { Safe("speed", () => DevCommands.Run(commandFor(value))); return true; }
                };
                availability.Add((button, ModOk));
            }
        }

        private static string CharacterSpeedCommand(float value) => $"myspeed {SpeedControls.ToArgument(value)}";

        private static string SubSpeedCommand(float horizontal, float vertical) =>
            $"subspeed {SpeedControls.ToArgument(horizontal)} {SpeedControls.ToArgument(vertical)}";

        private void AddCharacterSpeed(GUIListBox page)
        {
            AddSpeedSlider(page, Loc.T("My speed", "Моя скорость"),
                WithCommand(Loc.T(
                    "How fast your character moves: walking, running, swimming, climbing (0.1x to 20x). Only your character, not the game speed. Multiplayer: when the server has this mod. Very high speeds can carry you through thin walls.",
                    "Насколько быстро движется ваш персонаж: ходьба, бег, плавание, лестницы (от 0.1x до 20x). Только ваш персонаж, не скорость игры. В мультиплеере — если мод есть на сервере. На очень больших скоростях можно проскочить сквозь тонкую стену."),
                    "myspeed <x>"),
                SpeedControls.CharacterMin, SpeedControls.CharacterMax, () => SpeedControls.CharacterMultiplier, CharacterSpeedCommand);
            AddSpeedPresets(page, new[] { 0.1f, 0.5f, 2.0f, 5.0f, 10.0f, 20.0f }, CharacterSpeedCommand);
        }

        private void AddSubmarineSpeed(GUIListBox page)
        {
            string note = Loc.T(
                "The submarine's own movement (engines, ballast), not the game speed. Multiplayer: when the server has this mod. High speeds make collisions hard: sub god mode helps.",
                "Собственное движение подлодки (двигатели, балласт), не скорость игры. В мультиплеере — если мод есть на сервере. На больших скоростях удары о стены сильные — поможет неуязвимая лодка.");
            AddSpeedSlider(page, Loc.T("Horizontal", "По горизонтали"),
                WithCommand(Loc.T("Engine thrust and top speed left/right (0.25x to 20x). ", "Тяга двигателей и максимальная скорость влево/вправо (от 0.25x до 20x). ") + note, "subspeed <x> <y>"),
                SpeedControls.SubMin, SpeedControls.SubMax, () => SpeedControls.SubHorizontal, value => SubSpeedCommand(value, SpeedControls.SubVertical));
            AddSpeedSlider(page, Loc.T("Vertical", "По вертикали"),
                WithCommand(Loc.T("Ballast rise/dive force and top speed up/down (0.25x to 20x). ", "Сила всплытия/погружения от балласта и максимальная скорость вверх/вниз (от 0.25x до 20x). ") + note, "subspeed <x> <y>"),
                SpeedControls.SubMin, SpeedControls.SubMax, () => SpeedControls.SubVertical, value => SubSpeedCommand(SpeedControls.SubHorizontal, value));
            AddSpeedPresets(page, new[] { 0.25f, 0.5f, 2.0f, 5.0f, 10.0f, 20.0f }, value => SubSpeedCommand(value, value));
            AddTickBox(page, Loc.T("Pumps too (vertical speed)", "Насосы тоже (вертикальная скорость)"),
                WithCommand(Loc.T(
                    "The submarine's pumps (ballast and the others) pump water in and out as many times faster as the vertical speed. Multiplayer: when the server has this mod.",
                    "Насосы подлодки (балластные и остальные) откачивают и накачивают воду во столько же раз быстрее, какова вертикальная скорость. В мультиплеере — если мод есть на сервере."),
                    "subspeedpumps true/false"),
                () => SpeedControls.PumpsFollowVertical,
                value => $"subspeedpumps {value.ToString().ToLowerInvariant()}");
        }

        /// <summary>A full-width tick box bound to a state; clicking runs a console command (cheat prompt as usual).
        /// The box always shows the real state (it flips back if the cheat prompt is cancelled).</summary>
        private void AddTickBox(GUIListBox page, string label, string tooltip, Func<bool> get, Func<bool, string> commandFor)
        {
            currentRow = null;
            var row = new GUIFrame(new RectTransform(new Vector2(1.0f, 0.0f), page.Content.RectTransform) { MinSize = new Point(0, RowHeight) }, style: null)
            {
                CanBeFocused = false
            };
            var tickBox = new GUITickBox(new RectTransform(Vector2.One, row.RectTransform), label, font: GUIStyle.SmallFont)
            {
                ToolTip = RichString.Rich(tooltip)
            };
            tickBox.Selected = get();
            tickBox.OnSelected = box =>
            {
                if (syncingTickBoxes) { return true; }
                bool wanted = box.Selected;
                Safe(label, () => DevCommands.Run(commandFor(wanted)));
                return true;
            };
            tickBoxes.Add((tickBox, get));
            availability.Add((tickBox, ModOk));
        }

        // ------------------------------------------------------------------ pages

        private void AddFreecamToggle(GUIListBox page) =>
            AddToggleCommand(page, Loc.T("Freecam", "Свободная камера"),
                Loc.T("Detach the camera from the character (WASD to fly). Press again to return.", "Отвязать камеру от персонажа (полёт на WASD). Ещё раз — вернуться."),
                "freecam", () => Character.Controlled == null);

        private void AddLightingToggle(GUIListBox page) =>
            AddToggleCommand(page, Loc.T("Lighting", "Освещение"),
                Loc.T("Turn the lighting off to see everything evenly lit.", "Выключите освещение, чтобы всё было равномерно видно."),
                "lighting", () => GameMain.LightManager.LightingEnabled);

        private void AddFullRepair(GUIListBox page) =>
            AddButton(page, Loc.T("Full repair", "Полный ремонт"),
                WithCommand(
                    Loc.T("Walls, items, oxygen, pumps out the water and puts out the fires on the player submarines.",
                          "Стены, предметы, кислород, откачка воды и тушение пожаров на подлодках игрока."),
                    "fullrepair"),
                () => DevCommands.Run("fullrepair"), () => HasMainSub() && ModOk(), wide: true);

        private void BuildMainPage(GUIListBox page)
        {
            AddHeader(page, Loc.T("View", "Вид"));
            AddFreecamToggle(page);
            AddLightingToggle(page);
            AddToggleCommand(page, Loc.T("Line of sight", "Обзор (LOS)"),
                Loc.T("The line-of-sight shadow around the character.", "Тень «поля зрения» вокруг персонажа."),
                "los", () => GameMain.LightManager.LosEnabled);
            AddToggleCommand(page, Loc.T("Debug draw", "Отладочная отрисовка"),
                Loc.T("Physics bodies, hulls, waypoints, AI info.", "Физические тела, помещения, точки пути, данные ИИ."),
                "debugdraw", () => GameMain.DebugDraw);

            AddHeader(page, Loc.T("Quick cheats", "Быстрые читы"));
            AddFullRepair(page);
            AddCommand(page, Loc.T("Kill all monsters", "Убить всех монстров"),
                Loc.T("Kills every AI enemy in the level (not pets), ballast flora and wreck AI.", "Убивает всех враждебных ИИ на уровне (кроме питомцев), балластную флору и ИИ обломков."),
                new[] { "killmonsters" });
            AddCommand(page, Loc.T("Heal me", "Вылечить меня"),
                Loc.T("Removes every affliction from your character.", "Снимает с вашего персонажа все недуги."),
                new[] { "healme all" }, HasCharacter);
            AddToggleCommand(page, Loc.T("God mode", "Бессмертие"),
                Loc.T("Your character takes no damage.", "Ваш персонаж не получает урона."),
                "godmode", FromServer("god", () => Character.Controlled?.GodMode ?? false), HasCharacter);
            AddToggleCommand(page, Loc.T("Sub god mode", "Неуязвимая лодка"),
                Loc.T("The main submarine takes no damage.", "Основная подлодка не получает урона."),
                "godmode_mainsub", FromServer("subgod", () => Submarine.MainSub?.GodMode ?? false), HasMainSub);
            AddButton(page, Loc.T("Revive me", "Воскресить меня"),
                Loc.T("Revives the character you controlled last and gives you control of it.", "Воскрешает последнего вашего персонажа и возвращает управление."),
                DevCommands.ReviveLastCharacter);
            AddPick(page, Loc.T("Teleport -> cursor", "Телепорт -> курсор"),
                Loc.T("Click a spot to move your character there.", "Щёлкните по месту — персонаж переместится туда."),
                Loc.T("Click where to teleport", "Щёлкните, куда телепортироваться"), "teleport");
            AddToggleCommand(page, Loc.T("Pause", "Пауза"),
                Loc.T("Freeze the game (single player). The camera can still move.", "Заморозить игру (одиночная игра). Камера при этом двигается."),
                "pause", () => DebugConsole.Paused, Offline);
            AddCreaturePick(page);
            AddCreatureChooser(page);
            AddDummyPick(page);
            AddDummyChooser(page);

            AddHeader(page, Loc.T("Speed", "Скорость"));
            AddCharacterSpeed(page);

            AddHeader(page, Loc.T("Your buttons", "Свои кнопки"));
            var custom = settings.CustomCommands;
            if (custom.Count == 0)
            {
                AddNote(page, Loc.T(
                    "Type a command in the line below and press +, or edit the list in Settings -> Mods -> Mod Testing Tools.",
                    "Впишите команду в строку внизу и нажмите «+», или задайте список в Настройки -> Моды -> Mod Testing Tools."));
            }
            for (int i = 0; i < custom.Count; i++)
            {
                int index = i;
                (string label, string[] commands) = custom[i];
                GUIButton button = AddCommand(page, label, Loc.T("Your button. Right-click: delete.", "Ваша кнопка. ПКМ — удалить."), commands);
                button.OnSecondaryClicked = (component, obj) =>
                {
                    Confirm(Loc.T("Delete button?", "Удалить кнопку?"), $"\"{label}\"", () => settings.RemoveCustomCommand(index));
                    return true;
                };
            }
        }

        private void BuildSubmarinePage(GUIListBox page)
        {
            AddHeader(page, Loc.T("Repair", "Ремонт"));
            AddFullRepair(page);
            AddCommand(page, Loc.T("Fix walls", "Починить стены"), Loc.T("Repairs all wall damage and breaches.", "Чинит все повреждения и пробоины стен."), new[] { "fixhulls" });
            AddCommand(page, Loc.T("Fix items", "Починить предметы"), Loc.T("Restores every item to full condition.", "Восстанавливает состояние всех предметов."), new[] { "fixitems" });
            AddCommand(page, Loc.T("Oxygen 100%", "Кислород 100%"), Loc.T("Fills every room with oxygen.", "Наполняет кислородом все помещения."), new[] { "oxygen" });
            AddButton(page, Loc.T("Drain water", "Откачать воду"),
                WithCommand(Loc.T("Removes the water from the player submarines' rooms.", "Убирает воду из помещений подлодок игрока."), "drainwater"),
                () => DevCommands.Run("drainwater"), ModOk);
            AddButton(page, Loc.T("Put out fires", "Потушить пожары"),
                WithCommand(Loc.T("Removes every fire on the player submarines.", "Убирает весь огонь на подлодках игрока."), "extinguishfires"),
                () => DevCommands.Run("extinguishfires"), ModOk);
            AddCommand(page, Loc.T("Clean walls", "Очистить стены"), Loc.T("Removes dirt and paint from all rooms.", "Убирает грязь и краску во всех помещениях."), new[] { "cleanhulls" });
            AddCommand(page, Loc.T("Reactor: full power", "Реактор: полная мощность"), Loc.T("Instantly powers up the reactor.", "Мгновенно запускает реактор на полную."), new[] { "power" });

            AddHeader(page, Loc.T("Movement", "Движение"));
            AddToggleCommand(page, Loc.T("Sub god mode", "Неуязвимая лодка"), Loc.T("The main submarine takes no damage.", "Основная подлодка не получает урона."),
                "godmode_mainsub", FromServer("subgod", () => Submarine.MainSub?.GodMode ?? false), HasMainSub);
            AddToggleCommand(page, Loc.T("Lock movement", "Заблокировать движение"), Loc.T("The main submarine can't move.", "Основная подлодка не может двигаться."),
                "lock", () => FromServer("lockx", () => Submarine.LockX)() is bool x && FromServer("locky", () => Submarine.LockY)() is bool y ? x && y : null);
            AddToggleCommand(page, Loc.T("Lock X", "Блок по X"), Loc.T("No horizontal movement.", "Нет движения по горизонтали."), "lockx", FromServer("lockx", () => Submarine.LockX));
            AddToggleCommand(page, Loc.T("Lock Y", "Блок по Y"), Loc.T("No vertical movement.", "Нет движения по вертикали."), "locky", FromServer("locky", () => Submarine.LockY));

            AddHeader(page, Loc.T("Submarine speed", "Скорость подлодки"));
            AddSubmarineSpeed(page);

            AddHeader(page, Loc.T("Spawn a submarine", "Создать подлодку"));
            AddButton(page, Loc.T("Sub -> cursor", "Подлодка -> курсор"),
                WithCommand(Loc.T("Places the chosen submarine, empty (no crew), where you click. Single player: the game doesn't allow it in multiplayer.",
                                  "Ставит выбранную подлодку, пустую (без экипажа), туда, где щёлкнете. Только одиночная игра: в мультиплеере игра это запрещает."),
                    "spawnsub <name>"),
                SpawnChosenSub, Offline);
            GUIButton subChooser = AddButton(page, "",
                Loc.T("Choose the submarine: every submarine, outpost module, wreck and beacon of the game and of your mods.",
                      "Выбрать подлодку: все подлодки, модули станций, обломки и маяки игры и ваших модов."),
                () => ChooseSub(spawnAfter: false), Offline);
            dynamicLabels.Add((subChooser, () => Loc.T("Choose: ", "Выбор: ") + SubLabel(settings.SubName)));
            AddNote(page, Loc.T(
                "Wrecks come without their monsters' AI. A big sub placed into rock or another sub gets stuck; place it in open water.",
                "Обломки ставятся без ИИ их монстров. Большая подлодка, поставленная в скалу или в другую лодку, застрянет — ставьте в открытую воду."));

            AddHeader(page, Loc.T("Teleport the sub", "Телепорт подлодки"));
            AddPick(page, Loc.T("To cursor", "К курсору"), Loc.T("Click a spot to move the main submarine there.", "Щёлкните по месту — подлодка переместится туда."),
                Loc.T("Click where to move the submarine", "Щёлкните, куда переместить подлодку"), "teleportsub cursor");
            AddCommand(page, Loc.T("Level start", "Начало уровня"), Loc.T("Moves the sub to the start of the level.", "Перемещает подлодку в начало уровня."), new[] { "teleportsub start" }, HasMainSub);
            AddCommand(page, Loc.T("Level end", "Конец уровня"), Loc.T("Moves the sub to the end of the level.", "Перемещает подлодку в конец уровня."), new[] { "teleportsub end" }, HasMainSub);
            AddCommand(page, Loc.T("Dock at end outpost", "Пристыковать к станции"), Loc.T("Moves the sub to the outpost at the end and docks.", "Перемещает к станции в конце уровня и стыкует."), new[] { "teleportsub endoutpost" }, HasMainSub);

            AddHeader(page, Loc.T("Paint water and fire", "Рисовать воду и огонь"));
            AddToggleCommand(page, Loc.T("Edit water", "Редактор воды"), Loc.T("Hold LMB in a room to add water, RMB to remove it.", "Удерживайте ЛКМ в помещении — добавить воду, ПКМ — убрать."),
                "water", () => Hull.EditWater);
            AddToggleCommand(page, Loc.T("Place fire", "Ставить огонь"), Loc.T("LMB in a room starts a fire.", "ЛКМ в помещении — поджечь."), "fire", () => Hull.EditFire);

            AddHeader(page, Loc.T("Campaign", "Кампания"));
            AddCommand(page, Loc.T("Max upgrades", "Все улучшения"), Loc.T("Buys every submarine upgrade (applies next round).", "Покупает все улучшения подлодки (применятся со следующего раунда)."),
                new[] { "maxupgrades" }, IsCampaign);
            AddCommand(page, Loc.T("+10 000 marks", "+10 000 марок"), Loc.T("Adds money to the campaign wallet.", "Добавляет денег в кошелёк кампании."), new[] { "money 10000" }, IsCampaign);
        }

        private void BuildCharactersPage(GUIListBox page)
        {
            AddHeader(page, Loc.T("My character", "Мой персонаж"));
            AddCommand(page, Loc.T("Heal me", "Вылечить меня"), Loc.T("Removes every affliction from your character.", "Снимает с вашего персонажа все недуги."), new[] { "healme all" }, HasCharacter);
            AddToggleCommand(page, Loc.T("God mode", "Бессмертие"), Loc.T("Your character takes no damage.", "Ваш персонаж не получает урона."),
                "godmode", FromServer("god", () => Character.Controlled?.GodMode ?? false), HasCharacter);
            AddButton(page, Loc.T("Revive me", "Воскресить меня"),
                Loc.T("Revives the character you controlled last and gives you control of it.", "Воскрешает последнего вашего персонажа и возвращает управление."),
                DevCommands.ReviveLastCharacter);
            AddPick(page, Loc.T("Teleport -> cursor", "Телепорт -> курсор"), Loc.T("Click a spot to move your character there.", "Щёлкните по месту — персонаж переместится туда."),
                Loc.T("Click where to teleport", "Щёлкните, куда телепортироваться"), "teleport");
            AddCommand(page, Loc.T("Max skills", "Навыки на максимум"), Loc.T("Sets all your skills to the maximum.", "Все навыки вашего персонажа — на максимум."), new[] { "setskill all max" }, HasCharacter);
            AddCommand(page, Loc.T("Unlock talents", "Открыть таланты"), Loc.T("Gives your character every talent of its job.", "Даёт персонажу все таланты его профессии."), new[] { "unlocktalents all" }, HasCharacter);
            AddCommand(page, Loc.T("+5000 XP", "+5000 опыта"), Loc.T("Gives experience to your character.", "Даёт опыт вашему персонажу."), new[] { "giveexperience 5000" }, HasCharacter);
            AddCommand(page, Loc.T("Kill me", "Убить меня"), Loc.T("Kills your character (to test death).", "Убивает вашего персонажа (проверить смерть)."), new[] { "kill" }, HasCharacter);
            AddCharacterSpeed(page);

            AddHeader(page, Loc.T("Spawn a creature", "Создать существо"));
            AddCreaturePick(page);
            AddCreatureChooser(page);
            AddButton(page, Loc.T("Creature near", "Существо рядом"),
                WithCommand(Loc.T("The chosen creature at the nearest open-water point to the camera.", "Выбранное существо в ближайшей к камере точке в открытой воде."), "spawn <creature> near"),
                () => DevCommands.Run($"spawn {DevCommands.Quote(settings.CreatureSpecies)} near"));
            AddButton(page, Loc.T("Creature in the sub", "Существо в лодке"),
                WithCommand(Loc.T("The chosen creature at a random spot inside the main submarine.", "Выбранное существо в случайном месте внутри основной подлодки."), "spawn <creature> inside"),
                () => DevCommands.Run($"spawn {DevCommands.Quote(settings.CreatureSpecies)} inside"), HasMainSub);
            AddNote(page, Loc.T(
                "\"Choose\" opens the list of every creature and job (vanilla and mods) with search and a mod filter. More options (amount, join the crew): Spawn tab -> Creatures.",
                "«Выбор» открывает список всех существ и профессий (ваниль и моды) с поиском и фильтром по моду. Больше настроек (количество, в экипаж): вкладка «Спавн» -> «Существа»."));

            AddHeader(page, Loc.T("Crew", "Экипаж"));
            AddCommand(page, Loc.T("Heal crew", "Вылечить экипаж"), Loc.T("Heals every crew member fully.", "Полностью лечит весь экипаж."), new[] { "heal crew all" });
            AddCommand(page, Loc.T("God mode: crew", "Бессмертие экипажу"), Loc.T("Toggles god mode for every crew member.", "Переключает бессмертие всему экипажу."), new[] { "godmode crew" });
            AddToggle(page, Loc.T("Crew AI", "ИИ экипажа"), Loc.T("Bots of the crew think and act.", "Боты экипажа думают и действуют."),
                FromServer("crewai", () => !HumanAIController.DisableCrewAI),
                () => DevCommands.Run(HumanAIController.DisableCrewAI ? "enablecrewai" : "disablecrewai"), "disablecrewai / enablecrewai");
            AddCommand(page, Loc.T("Remove corpses", "Убрать трупы"), Loc.T("Despawns every dead character.", "Удаляет всех мёртвых персонажей."), new[] { "despawnnow" });

            AddHeader(page, Loc.T("Training dummies", "Куклы для тестов"));
            AddDummyPick(page);
            AddDummyChooser(page);
            AddButton(page, Loc.T("Dummy in front of me", "Кукла передо мной"),
                WithCommand(Loc.T("A dummy a few steps in front of your character.", "Кукла в паре шагов перед вашим персонажем."), "dummy <creature> near"),
                () => DevCommands.Run($"dummy {DevCommands.Quote(DummySpecies)} near"),
                () => HasCharacter() && ModOk());
            AddToggle(page, Loc.T("Pin dummies", "Закрепить кукол"),
                Loc.T("On: dummies in water stay exactly in place, hits don't push them. Off: no AI, but they can be pushed.",
                      "Вкл: куклы в воде стоят точно на месте, удары их не сдвигают. Выкл: ИИ нет, но их можно сдвинуть."),
                () => Dummies.Pinned, () => DevCommands.Run($"pindummies {(!Dummies.Pinned).ToString().ToLowerInvariant()}"), "pindummies", ModOk);
            AddCommand(page, Loc.T("Heal dummies", "Вылечить кукол"), Loc.T("Heals and revives every dummy.", "Лечит и воскрешает всех кукол."),
                new[] { "healdummies" }, ModOk);
            AddCommand(page, Loc.T("Remove dummies", "Убрать кукол"), Loc.T("Removes every dummy from the level.", "Удаляет всех кукол с уровня."),
                new[] { "removedummies" }, ModOk);
            AddNote(page, Loc.T(
                "Dummy: a creature with its AI off that stays in place, to test weapons and effects on. \"Choose\" picks the creature for these buttons; more options: Spawn tab -> Dummies. Console: dummy [creature] [cursor/near/inside/outside]. Multiplayer: when the server has this mod.",
                "Кукла — существо без ИИ, которое стоит на месте: проверять на нём оружие и эффекты. «Выбор» задаёт существо для этих кнопок; больше настроек: вкладка «Спавн» -> «Куклы». Консоль: dummy [существо] [cursor/near/inside/outside]. В мультиплеере — если мод есть на сервере."));

            AddHeader(page, Loc.T("Monsters", "Монстры"));
            AddCommand(page, Loc.T("Kill all monsters", "Убить всех монстров"),
                Loc.T("Kills every AI enemy in the level (not pets), ballast flora and wreck AI.", "Убивает всех враждебных ИИ на уровне (кроме питомцев), балластную флору и ИИ обломков."),
                new[] { "killmonsters" });
            AddToggle(page, Loc.T("Monster AI", "ИИ монстров"), Loc.T("Monsters think and act. Off: they float in place.", "Монстры думают и действуют. Выкл — висят на месте."),
                FromServer("enemyai", () => !EnemyAIController.DisableEnemyAI),
                () => DevCommands.Run(EnemyAIController.DisableEnemyAI ? "enableenemyai" : "disableenemyai"), "disableenemyai / enableenemyai");
            AddToggleCommand(page, Loc.T("Monsters ignore me", "Монстры не видят меня"), Loc.T("Monsters don't target player characters.", "Монстры не атакуют персонажей игроков."),
                "monstersignoreplayer", FromServer("targets", () => EnemyAIController.TargetingRestrictions.HasFlag(EnemyTargetingRestrictions.PlayerCharacters), v => ((int)v & 1) != 0));
            AddToggleCommand(page, Loc.T("Monsters ignore sub", "Монстры не видят лодку"), Loc.T("Monsters don't target player submarines.", "Монстры не атакуют подлодки игроков."),
                "monstersignoresub", FromServer("targets", () => EnemyAIController.TargetingRestrictions.HasFlag(EnemyTargetingRestrictions.PlayerSubmarines), v => ((int)v & 2) != 0));
            AddButton(page, Loc.T("Kill everyone", "Убить всех"), Loc.T("Kills every character in the level, the crew included.", "Убивает всех персонажей на уровне, включая экипаж.") + "\n‖color:gui.orange‖> killall‖end‖",
                () => Confirm(Loc.T("Kill everyone?", "Убить всех?"), Loc.T("Every character in the level dies, your crew too.", "Погибнут все персонажи на уровне, и ваш экипаж тоже."), () => DevCommands.Run("killall")));
        }

        private void BuildDebugPage(GUIListBox page)
        {
            AddHeader(page, Loc.T("Drawing", "Отрисовка"));
            AddToggleCommand(page, Loc.T("Debug draw", "Отладочная отрисовка"), Loc.T("Physics bodies, hulls, waypoints, AI info.", "Физические тела, помещения, точки пути, данные ИИ."),
                "debugdraw", () => GameMain.DebugDraw);
            AddToggleCommand(page, Loc.T("Dev mode", "Режим разработчика"), Loc.T("Dev mode: no lighting/LOS, extra debug info.", "Режим разработчика: без света и LOS, больше отладочной информации."),
                "devmode", () => GameMain.DevMode);
            AddToggleCommand(page, Loc.T("Wiring debug", "Отладка проводки"), Loc.T("Shows signal values on wires and connections.", "Показывает значения сигналов на проводах и разъёмах."),
                "debugwiring", () => ConnectionPanel.DebugWiringMode);
            AddToggleCommand(page, Loc.T("AI targets", "Цели ИИ"), Loc.T("Shows what enemies can detect (sight/sound ranges).", "Показывает, что могут заметить враги (зрение/звук)."),
                "aitargets", () => AITarget.ShowAITargets);
            AddToggleCommand(page, Loc.T("AI debug", "Отладка ИИ"), Loc.T("Shows crew AI objectives and paths (single player).", "Показывает задачи и пути ИИ экипажа (одиночная игра)."),
                "debugai", () => HumanAIController.DebugAI);
            AddToggleCommand(page, Loc.T("LOS debug", "Отладка LOS"), Loc.T("Draws the line-of-sight geometry.", "Рисует геометрию поля зрения."),
                "debugdrawlos", () => GameMain.LightManager.DebugLos);

            AddHeader(page, Loc.T("HUD and camera", "Интерфейс и камера"));
            AddFreecamToggle(page);
            AddLightingToggle(page);
            AddButton(page, Loc.T("Hide HUD", "Скрыть интерфейс"),
                Loc.T($"Hides the whole HUD, the panel too (screenshots). Press {settings.Hotkey} to bring it back.", $"Скрывает весь интерфейс вместе с панелью (для скриншотов). {settings.Hotkey} — вернуть.")
                    + "\n‖color:gui.orange‖> togglehud‖end‖",
                () => DevCommands.Run("togglehud"));
            AddToggleCommand(page, Loc.T("Upper HUD", "Верхний интерфейс"), Loc.T("Chat, crew list and buttons at the top.", "Чат, список экипажа и кнопки вверху."),
                "toggleupperhud", () => !GUI.DisableUpperHUD);
            AddToggleCommand(page, Loc.T("Item highlights", "Подсветка предметов"), Loc.T("Highlight of items under the cursor.", "Подсветка предметов под курсором."),
                "toggleitemhighlights", () => !GUI.DisableItemHighlights);
            AddToggleCommand(page, Loc.T("Character names", "Имена персонажей"), Loc.T("Names above characters.", "Имена над персонажами."),
                "togglecharacternames", () => !GUI.DisableCharacterNames);
            AddToggleCommand(page, Loc.T("Camera follows sub", "Камера за лодкой"), Loc.T("The camera follows the nearest submarine.", "Камера следует за ближайшей подлодкой."),
                "followsub", () => Camera.FollowSub);

            AddHeader(page, Loc.T("Performance", "Производительность"));
            AddToggleCommand(page, Loc.T("FPS counter", "Счётчик FPS"), Loc.T("Frames per second in the corner.", "Кадры в секунду в углу экрана."), "fpscounter", () => GameMain.ShowFPS);
            AddToggleCommand(page, Loc.T("Performance stats", "Статистика"), Loc.T("Update/draw timings per system.", "Время обновления и отрисовки по системам."), "showperf", () => GameMain.ShowPerf);

            AddHeader(page, Loc.T("Events", "События"));
            AddToggle(page, Loc.T("Event manager", "Менеджер событий"), Loc.T("Random events and monster spawns. Off: none start.", "Случайные события и появление монстров. Выкл — новые не начинаются."),
                FromServer("events", () => GameMain.GameSession?.EventManager?.Enabled ?? false), () => DevCommands.Run("eventmanager"), "eventmanager");
            AddCommand(page, Loc.T("Skip event cooldown", "Пропустить паузу событий"), Loc.T("The next event starts right away.", "Следующее событие начнётся сразу."), new[] { "skipeventcooldown" });
            AddButton(page, Loc.T("Trigger event", "Запустить событие"),
                WithCommand(Loc.T("Starts the chosen event now: scripted events, monster waves, artifacts, malfunctions, of the game and of your mods. It may not start if the level doesn't fit its conditions.",
                                  "Запускает выбранное событие сейчас: сценарии, волны монстров, артефакты, неисправности — игры и ваших модов. Может не начаться, если уровень не подходит под его условия."),
                    "triggerevent <id>"),
                TriggerChosenEvent);
            GUIButton eventChooser = AddButton(page, "",
                Loc.T("Choose the event: every event of the game and of your mods, with search and a mod filter.",
                      "Выбрать событие: все события игры и ваших модов, с поиском и фильтром по моду."),
                () => ChooseEvent(triggerAfter: false));
            dynamicLabels.Add((eventChooser, () => Loc.T("Choose: ", "Выбор: ") + EventLabel(settings.EventId)));

            AddHeader(page, Loc.T("Mod testing", "Проверка модов"));
            AddCommand(page, Loc.T("Reload my sprites", "Перезагрузить мои спрайты"), Loc.T("Reloads the limb and clothing sprites of your character from disk.", "Перечитывает с диска спрайты тела и одежды вашего персонажа."),
                new[] { "reloadwearables" }, HasCharacter);
            AddPick(page, Loc.T("Explosion -> cursor", "Взрыв -> курсор"), Loc.T("Click a spot to make an explosion there.", "Щёлкните по месту — там будет взрыв."),
                Loc.T("Click where to explode", "Щёлкните, где взорвать"), "explosion");
            AddButton(page, Loc.T("Open console (F3)", "Открыть консоль (F3)"), Loc.T("The game's debug console with the full output.", "Консоль отладки игры с полным выводом."),
                () => { if (!DebugConsole.IsOpen) { DebugConsole.Toggle(); } });

            AddNote(page, Loc.T(
                "Reload a mod's content from disk. Things in the level may keep old data; restart the round if something looks off. Single player only.",
                "Перечитать содержимое мода с диска. Объекты на уровне могут сохранить старые данные — при странностях перезапустите раунд. Только одиночная игра."));
            foreach (RegularPackage package in ContentPackageManager.EnabledPackages.Regular)
            {
                if (package.Files.Any(f => f is PluginInfoFile)) { continue; } // reloading a plugin package reloads its code, this one included
                string name = package.Name;
                AddButton(page, Loc.T("Reload: ", "Перезагрузить: ") + name, Loc.T($"Reload \"{name}\" from disk.", $"Перечитать «{name}» с диска.") + $"\n‖color:gui.orange‖> reloadpackage {DevCommands.Quote(name)} force‖end‖",
                    () => Confirm(Loc.T("Reload the mod?", "Перезагрузить мод?"), name,
                        () => DevCommands.Run($"reloadpackage {DevCommands.Quote(name)} force")),
                    Offline);
            }
        }
    }
}
