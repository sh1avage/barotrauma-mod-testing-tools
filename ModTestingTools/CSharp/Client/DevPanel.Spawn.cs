#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace ModTestingTools
{
    /// <summary>
    /// The Spawn tab (items, creatures, training dummies) and the creature picker window used by the quick
    /// "Creature" and "Dummy" buttons. Both list every entry of the vanilla game and the enabled mods.
    ///
    /// A list holds one row per entry (a couple of thousand items with mods). Rows are made once, when the list is
    /// first shown; search and the mod filter only hide rows. GUIListBox puts only the rows inside its frame on the GUI
    /// update list, so a long list costs little per frame.
    /// </summary>
    internal sealed partial class DevPanel
    {
        private enum SpawnMode { Items, Creatures, Dummies }

        private sealed class SpawnEntry
        {
            public readonly string Id;
            public readonly string Name;
            public readonly string PackageName;
            public readonly Sprite? Icon;
            public readonly string SearchText;

            public SpawnEntry(string id, string name, string packageName, Sprite? icon)
            {
                Id = id;
                Name = name;
                PackageName = packageName;
                Icon = icon;
                SearchText = (id + " " + name).ToLowerInvariant();
            }
        }

        private SpawnMode spawnMode;
        private List<SpawnEntry>? itemIndex;
        private List<SpawnEntry>? creatureIndex;
        private List<SpawnEntry>? subIndex;
        private List<SpawnEntry>? eventIndex;
        /// <summary>Traitor events start with "triggertraitorevent", the rest with "triggerevent".</summary>
        private readonly HashSet<string> traitorEventIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>The list whose rows are in the picker window now (it shows creatures or submarines).</summary>
        private List<SpawnEntry>? pickerSource;
        private List<string> packageNames = new List<string>();
        private SpawnEntry? spawnSelected;
        private string? packageFilter;
        private float searchTimer = -1.0f;
        private int spawnTabIndex = -1;
        /// <summary>Whether <see cref="spawnResults"/> holds item rows (true), creature rows (false) or none yet.</summary>
        private bool? rowsAreItems;
        private int shownCount;

        private GUITextBox? spawnSearch;
        private GUIListBox? spawnResults;
        private GUITextBlock? spawnEmptyRow;
        private GUITextBlock? spawnSelectedLabel;
        private GUINumberInput? spawnAmount;
        private GUITickBox? spawnAsCrew;
        private readonly List<GUIButton> spawnModeButtons = new List<GUIButton>();
        private readonly List<GUILayoutGroup> spawnActionRows = new List<GUILayoutGroup>();

        // Creature picker window (over the panel).
        private GUIFrame? pickerFrame;
        private GUITextBlock? pickerTitle;
        private GUITextBox? pickerSearch;
        private GUIListBox? pickerList;
        private GUITextBlock? pickerEmptyRow;
        private GUITextBlock? pickerLabel;
        private string? pickerPackage;
        private SpawnEntry? pickerSelected;
        private Action<SpawnEntry>? pickerCallback;
        private float pickerSearchTimer = -1.0f;
        private int pickerShown;

        private bool PickerOpen => pickerFrame is { Visible: true };

        private void ResetSpawnBrowser()
        {
            itemIndex = null;
            creatureIndex = null;
            subIndex = null;
            eventIndex = null;
            traitorEventIds.Clear();
            pickerSource = null;
            packageNames = new List<string>();
            spawnSelected = null;
            searchTimer = -1.0f;
            rowsAreItems = null;
            shownCount = 0;
            spawnSearch = null;
            spawnResults = null;
            spawnEmptyRow = null;
            spawnSelectedLabel = null;
            spawnAmount = null;
            spawnAsCrew = null;
            spawnModeButtons.Clear();
            spawnActionRows.Clear();
            pickerFrame = null;
            pickerTitle = null;
            pickerSearch = null;
            pickerList = null;
            pickerEmptyRow = null;
            pickerLabel = null;
            pickerSelected = null;
            pickerCallback = null;
            pickerSearchTimer = -1.0f;
        }

        // ------------------------------------------------------------------ entries

        private void BuildSpawnIndex()
        {
            itemIndex = new List<SpawnEntry>();
            foreach (ItemPrefab prefab in ItemPrefab.Prefabs)
            {
                string id = prefab.Identifier.Value;
                string name = prefab.Name.Value;
                if (string.IsNullOrWhiteSpace(name)) { name = id; }
                itemIndex.Add(new SpawnEntry(id, name, prefab.ContentPackage?.Name ?? "", prefab.InventoryIcon ?? prefab.Sprite));
            }
            itemIndex.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));

            creatureIndex = new List<SpawnEntry>();
            foreach (CharacterPrefab prefab in CharacterPrefab.Prefabs)
            {
                string id = prefab.Identifier.Value;
                creatureIndex.Add(new SpawnEntry(id, CreatureDisplayName(id), prefab.ContentPackage?.Name ?? "", null));
            }
            string humanPrefix = Loc.T("Human: ", "Человек: ");
            foreach (JobPrefab job in JobPrefab.Prefabs)
            {
                if (job.HiddenJob) { continue; }
                string id = job.Identifier.Value;
                string name = job.Name.Value;
                creatureIndex.Add(new SpawnEntry(id, humanPrefix + (string.IsNullOrWhiteSpace(name) ? id : name), job.ContentPackage?.Name ?? "", null));
            }
            creatureIndex.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));

            subIndex = new List<SpawnEntry>();
            foreach (SubmarineInfo info in SubmarineInfo.SavedSubmarines)
            {
                if (info == null || string.IsNullOrWhiteSpace(info.Name)) { continue; }
                string name = info.DisplayName.Value;
                if (string.IsNullOrWhiteSpace(name)) { name = info.Name; }
                subIndex.Add(new SpawnEntry(info.Name, $"{name}  [{SubTypeName(info.Type)}]", info.FindPackage()?.Name ?? "", null));
            }
            subIndex.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));

            eventIndex = new List<SpawnEntry>();
            traitorEventIds.Clear();
            var seenEvents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (EventPrefab prefab in EventSet.GetAllEventPrefabs())
            {
                if (prefab == null || prefab.Identifier.IsEmpty) { continue; }
                string id = prefab.Identifier.Value;
                if (!seenEvents.Add(id)) { continue; }
                if (prefab is TraitorEventPrefab) { traitorEventIds.Add(id); }
                string name = prefab.Name?.Value ?? "";
                if (string.IsNullOrWhiteSpace(name)) { name = id; }
                eventIndex.Add(new SpawnEntry(id, $"{name}  [{EventTypeName(prefab)}]", prefab.ContentPackage?.Name ?? "", null));
            }
            eventIndex.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));

            packageNames = itemIndex.Concat(creatureIndex).Concat(subIndex).Concat(eventIndex).Select(e => e.PackageName).Where(n => n.Length > 0).Distinct()
                .OrderBy(n => n == GameMain.VanillaContent?.Name ? 1 : 0).ThenBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>The creature's name in the game's language ("Ползун"), or its identifier when it has none.</summary>
        private static string CreatureDisplayName(string speciesId)
        {
            string tag = $"Character.{speciesId}";
            if (!TextManager.ContainsTag(tag)) { return speciesId; }
            string name = TextManager.Get(tag).Value;
            return string.IsNullOrWhiteSpace(name) || name.Equals(speciesId, StringComparison.OrdinalIgnoreCase) ? speciesId : name;
        }

        /// <summary>Display name for a creature or job identifier (from the index when it's built).</summary>
        private string CreatureLabel(string id) =>
            creatureIndex?.FirstOrDefault(e => e.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.Name ?? id;

        /// <summary>Display name of a saved submarine (by its file name), without the type tag.</summary>
        private string SubLabel(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) { return Loc.T("(none)", "(не выбрана)"); }
            SubmarineInfo? info = SubmarineInfo.SavedSubmarines.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            string display = info?.DisplayName.Value ?? "";
            return string.IsNullOrWhiteSpace(display) ? name : display;
        }

        private static string EventTypeName(EventPrefab prefab)
        {
            if (prefab is TraitorEventPrefab) { return Loc.T("traitor", "предатель"); }
            return prefab.EventType?.Name switch
            {
                "ScriptedEvent" => Loc.T("scripted", "сценарий"),
                "MonsterEvent" => Loc.T("monsters", "монстры"),
                "ArtifactEvent" => Loc.T("artifact", "артефакт"),
                "MalfunctionEvent" => Loc.T("malfunction", "неисправность"),
                { } other => other.EndsWith("Event") ? other[..^5] : other,
                null => "?"
            };
        }

        /// <summary>Display name of an event (by identifier), without the type tag.</summary>
        private string EventLabel(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) { return Loc.T("(none)", "(не выбрано)"); }
            EventPrefab? prefab = EventSet.GetAllEventPrefabs().FirstOrDefault(p => p.Identifier == id.ToIdentifier());
            string name = prefab?.Name?.Value ?? "";
            return string.IsNullOrWhiteSpace(name) ? id : name;
        }

        private bool IsTraitorEvent(string id) => traitorEventIds.Contains(id);

        private static string SubTypeName(SubmarineType type) => type switch
        {
            SubmarineType.Player => Loc.T("submarine", "подлодка"),
            SubmarineType.Outpost => Loc.T("outpost", "станция"),
            SubmarineType.OutpostModule => Loc.T("outpost module", "модуль станции"),
            SubmarineType.Wreck => Loc.T("wreck", "обломки"),
            SubmarineType.BeaconStation => Loc.T("beacon", "маяк"),
            SubmarineType.AIControlled => Loc.T("AI-controlled", "под управлением ИИ"),
            SubmarineType.Ruin => Loc.T("ruin", "руины"),
            _ => type.ToString()
        };

        // ------------------------------------------------------------------ shared list code

        private GUIDropDown CreatePackageFilter(RectTransform rectTransform, string? current, Action<string?> onSelected)
        {
            var dropDown = new GUIDropDown(rectTransform, Loc.T("All mods", "Все моды"), elementCount: 14)
            {
                ToolTip = Loc.T("Show only what one mod adds", "Показать только то, что добавляет один мод")
            };
            dropDown.AddItem(Loc.T("All mods", "Все моды"), userData: null);
            foreach (string packageName in packageNames)
            {
                dropDown.AddItem(packageName, userData: packageName);
            }
            if (current != null && packageNames.Contains(current)) { dropDown.SelectItem(current); }
            else { dropDown.Select(0); }
            dropDown.OnSelected = (component, obj) =>
            {
                Safe("filter", () => onSelected(obj as string));
                return true;
            };
            return dropDown;
        }

        /// <summary>One row per entry, plus a hidden "nothing found" row (returned).</summary>
        private static GUITextBlock FillRows(GUIListBox list, List<SpawnEntry> entries, bool withIcons)
        {
            list.Content.ClearChildren();
            list.Deselect();
            int rowHeight = GUI.IntScale(withIcons ? 34 : 26);
            int iconSize = rowHeight - GUI.IntScale(4);
            int textOffset = withIcons ? rowHeight + GUI.IntScale(4) : GUI.IntScale(4);
            string? vanillaName = GameMain.VanillaContent?.Name;
            foreach (SpawnEntry entry in entries)
            {
                var row = new GUIFrame(new RectTransform(new Vector2(1.0f, 0.0f), list.Content.RectTransform) { MinSize = new Point(0, rowHeight) }, style: "ListBoxElement")
                {
                    UserData = entry,
                    ToolTip = $"{entry.Name}\n{entry.Id}\n{entry.PackageName}"
                };
                if (withIcons && entry.Icon != null)
                {
                    new GUIImage(new RectTransform(new Point(iconSize, iconSize), row.RectTransform, Anchor.CenterLeft) { AbsoluteOffset = new Point(GUI.IntScale(2), 0) },
                        entry.Icon, scaleToFit: true)
                    {
                        CanBeFocused = false
                    };
                }
                string packageNote = entry.PackageName.Length > 0 && entry.PackageName != vanillaName
                    ? $"  ‖color:gui.orange‖[{entry.PackageName.Replace("‖", "")}]‖end‖" : "";
                string idNote = entry.Name.Equals(entry.Id, StringComparison.OrdinalIgnoreCase)
                    ? "" : $"  ‖color:gui.textcolordim‖{entry.Id.Replace("‖", "")}‖end‖";
                new GUITextBlock(new RectTransform(Vector2.One, row.RectTransform, Anchor.CenterLeft) { AbsoluteOffset = new Point(textOffset, 0) },
                    RichString.Rich($"{entry.Name.Replace("‖", "")}{idNote}{packageNote}"),
                    font: GUIStyle.SmallFont, textAlignment: Alignment.CenterLeft)
                {
                    CanBeFocused = false
                };
            }
            return new GUITextBlock(new RectTransform(new Vector2(1.0f, 0.0f), list.Content.RectTransform) { MinSize = new Point(0, GUI.IntScale(24)) },
                Loc.T("Nothing found.", "Ничего не найдено."), font: GUIStyle.SmallFont, textColor: GUIStyle.TextColorDim)
            {
                CanBeFocused = false,
                Visible = false
            };
        }

        /// <summary>Shows the rows matching the search and the mod filter; returns how many are shown.</summary>
        private static int FilterRows(GUIListBox list, GUITextBlock? emptyRow, string search, string? package)
        {
            string query = search.Trim().ToLowerInvariant();
            int count = 0;
            foreach (GUIComponent row in list.Content.Children)
            {
                if (row.UserData is not SpawnEntry entry) { continue; }
                bool visible = (package == null || entry.PackageName == package) && (query.Length == 0 || entry.SearchText.Contains(query));
                row.Visible = visible;
                if (visible) { count++; }
            }
            if (emptyRow != null) { emptyRow.Visible = count == 0; }
            list.RecalculateChildren();
            list.UpdateScrollBarSize();
            list.BarScroll = 0.0f;
            return count;
        }

        private static bool IsRowShown(GUIListBox list, SpawnEntry entry) =>
            list.Content.Children.Any(c => c.Visible && c.UserData == entry);

        // ------------------------------------------------------------------ Spawn tab

        private void BuildSpawnPage(GUIFrame container)
        {
            spawnTabIndex = pages.Count - 1;
            BuildSpawnIndex();

            var layout = new GUILayoutGroup(new RectTransform(Vector2.One, container.RectTransform))
            {
                Stretch = true,
                AbsoluteSpacing = GUI.IntScale(4)
            };

            var modeRow = new GUILayoutGroup(new RectTransform(new Vector2(1.0f, 0.075f), layout.RectTransform) { MinSize = new Point(0, GUI.IntScale(26)) }, isHorizontal: true)
            {
                Stretch = true,
                AbsoluteSpacing = GUI.IntScale(4)
            };
            AddSpawnModeButton(modeRow, SpawnMode.Items, Loc.T("Items", "Предметы"));
            AddSpawnModeButton(modeRow, SpawnMode.Creatures, Loc.T("Creatures", "Существа"));
            AddSpawnModeButton(modeRow, SpawnMode.Dummies, Loc.T("Dummies", "Куклы"));

            var searchRow = new GUILayoutGroup(new RectTransform(new Vector2(1.0f, 0.075f), layout.RectTransform) { MinSize = new Point(0, GUI.IntScale(26)) }, isHorizontal: true)
            {
                Stretch = true,
                AbsoluteSpacing = GUI.IntScale(4)
            };
            spawnSearch = new GUITextBox(new RectTransform(new Vector2(0.58f, 1.0f), searchRow.RectTransform), "", font: GUIStyle.SmallFont, createClearButton: true)
            {
                ToolTip = Loc.T("Search by name or identifier", "Поиск по названию или идентификатору")
            };
            spawnSearch.OnTextChanged += (textBox, text) => { searchTimer = 0.15f; return true; };
            CreatePackageFilter(new RectTransform(new Vector2(0.42f, 1.0f), searchRow.RectTransform), packageFilter, package =>
            {
                packageFilter = package;
                ApplySpawnFilter();
            });
            if (packageFilter != null && !packageNames.Contains(packageFilter)) { packageFilter = null; }

            spawnResults = new GUIListBox(new RectTransform(new Vector2(1.0f, 0.6f), layout.RectTransform))
            {
                OnSelected = (component, obj) =>
                {
                    if (obj is not SpawnEntry entry) { return false; }
                    SelectSpawnEntry(entry);
                    return true;
                }
            };

            spawnSelectedLabel = new GUITextBlock(new RectTransform(new Vector2(1.0f, 0.06f), layout.RectTransform) { MinSize = new Point(0, GUI.IntScale(20)) },
                "", font: GUIStyle.SmallFont, textColor: GUIStyle.TextColorBright)
            {
                CanBeFocused = false
            };

            var optionsRow = new GUILayoutGroup(new RectTransform(new Vector2(1.0f, 0.075f), layout.RectTransform) { MinSize = new Point(0, GUI.IntScale(26)) }, isHorizontal: true, childAnchor: Anchor.CenterLeft)
            {
                Stretch = true,
                AbsoluteSpacing = GUI.IntScale(6)
            };
            new GUITextBlock(new RectTransform(new Vector2(0.2f, 1.0f), optionsRow.RectTransform), Loc.T("Amount", "Кол-во"), font: GUIStyle.SmallFont, textAlignment: Alignment.CenterRight)
            {
                CanBeFocused = false
            };
            spawnAmount = new GUINumberInput(new RectTransform(new Vector2(0.3f, 1.0f), optionsRow.RectTransform), NumberType.Int)
            {
                MinValueInt = 1,
                MaxValueInt = 100,
                IntValue = 1,
                ToolTip = Loc.T("Items: up to 100 at once. Creatures and dummies: up to 20.", "Предметы: до 100 за раз. Существа и куклы: до 20.")
            };
            spawnAsCrew = new GUITickBox(new RectTransform(new Vector2(0.5f, 1.0f), optionsRow.RectTransform), Loc.T("Join my crew", "В мой экипаж"), font: GUIStyle.SmallFont)
            {
                ToolTip = Loc.T("Humans and creatures join your team and crew.", "Люди и существа вступают в вашу команду и экипаж.")
            };

            // One action row per mode, on top of each other; the mode decides which one is visible.
            var actionArea = new GUIFrame(new RectTransform(new Vector2(1.0f, 0.08f), layout.RectTransform) { MinSize = new Point(0, GUI.IntScale(28)) }, style: null)
            {
                CanBeFocused = false
            };

            GUILayoutGroup itemActions = AddSpawnActionRow(actionArea);
            AddSpawnAction(itemActions, Loc.T("To inventory", "В инвентарь"), Loc.T("Into your character's inventory.", "В инвентарь вашего персонажа."),
                () => DevCommands.Run($"spawnitem {DevCommands.Quote(spawnSelected!.Id)} inventory {SpawnAmount(100)}"), () => Character.Controlled != null);
            AddSpawnAction(itemActions, Loc.T("At cursor", "У курсора"), Loc.T("Click a spot to drop it there. Shift+click: several times.", "Щёлкните по месту, чтобы положить туда. Shift+щелчок — несколько раз."),
                () => StartPick(Loc.T($"Click where to spawn {spawnSelected!.Name}", $"Щёлкните, где создать: {spawnSelected!.Name}"),
                    $"spawnitem {DevCommands.Quote(spawnSelected!.Id)} cursor {SpawnAmount(100)}"), null);
            AddSpawnAction(itemActions, Loc.T("Sub cargo", "В трюм"), Loc.T("At a cargo spawn point of the main submarine.", "В точку груза основной подлодки."),
                () => DevCommands.Run($"spawnitem {DevCommands.Quote(spawnSelected!.Id)} cargo {SpawnAmount(100)}"), () => Submarine.MainSub != null);

            GUILayoutGroup creatureActions = AddSpawnActionRow(actionArea);
            AddCreatureActions(creatureActions, dummy: false);
            GUILayoutGroup dummyActions = AddSpawnActionRow(actionArea);
            AddCreatureActions(dummyActions, dummy: true);

            SetSpawnMode(spawnMode);
        }

        private void AddSpawnModeButton(GUILayoutGroup row, SpawnMode mode, string label)
        {
            var button = new GUIButton(new RectTransform(new Vector2(0.33f, 1.0f), row.RectTransform), label, style: "GUITabButton")
            {
                UserData = mode,
                OnClicked = (b, obj) => { Safe("spawn mode", () => SetSpawnMode(mode)); return true; }
            };
            button.TextBlock.AutoScaleHorizontal = true;
            if (mode == SpawnMode.Dummies)
            {
                button.ToolTip = Loc.T("Training dummies: creatures with their AI off that stay in place. Multiplayer: when the server has this mod.",
                                       "Куклы для тестов: существа без ИИ, которые стоят на месте. В мультиплеере — если мод есть на сервере.");
            }
            spawnModeButtons.Add(button);
        }

        private GUILayoutGroup AddSpawnActionRow(GUIFrame area)
        {
            var row = new GUILayoutGroup(new RectTransform(Vector2.One, area.RectTransform), isHorizontal: true) { Stretch = true, AbsoluteSpacing = GUI.IntScale(4) };
            spawnActionRows.Add(row);
            return row;
        }

        private void AddCreatureActions(GUILayoutGroup row, bool dummy)
        {
            Func<bool>? offline = dummy ? ModOk : null;
            string pickText = dummy ? Loc.T("Click where to put the dummy", "Щёлкните, куда поставить куклу") : Loc.T("Click where to spawn", "Щёлкните, где создать");
            AddSpawnAction(row, Loc.T("At cursor", "У курсора"), Loc.T("Click a spot to spawn it there. Shift+click: several times.", "Щёлкните по месту, чтобы создать там. Shift+щелчок — несколько раз."),
                () => StartPick($"{pickText}: {spawnSelected!.Name}", CreatureCommands("cursor", dummy)), offline);
            AddSpawnAction(row, Loc.T("Inside sub", "В лодке"), Loc.T("At a random spot inside the main submarine.", "В случайном месте внутри основной подлодки."),
                () => DevCommands.Run(CreatureCommands("inside", dummy)), () => Submarine.MainSub != null && (offline?.Invoke() ?? true));
            AddSpawnAction(row, Loc.T("Outside", "Снаружи"), Loc.T("At a random enemy spawn point in the level.", "В случайной точке появления врагов на уровне."),
                () => DevCommands.Run(CreatureCommands("outside", dummy)), offline);
            AddSpawnAction(row, dummy ? Loc.T("In front of me", "Передо мной") : Loc.T("Near", "Рядом"),
                dummy ? Loc.T("A few steps in front of your character (or at the camera).", "В паре шагов перед вашим персонажем (или у камеры).")
                      : Loc.T("At the nearest open-water point to the camera.", "В ближайшей к камере точке в открытой воде."),
                () => DevCommands.Run(CreatureCommands("near", dummy)), offline);
        }

        private void AddSpawnAction(GUILayoutGroup row, string label, string tooltip, Action action, Func<bool>? extraCondition)
        {
            var button = new GUIButton(new RectTransform(new Vector2(1.0f, 1.0f), row.RectTransform), label, style: "GUIButtonSmall")
            {
                ToolTip = tooltip,
                OnClicked = (b, obj) =>
                {
                    if (spawnSelected != null) { Safe(label, action); }
                    return true;
                }
            };
            button.TextBlock.AutoScaleHorizontal = true;
            availability.Add((button, () => spawnSelected != null && (extraCondition?.Invoke() ?? true)));
        }

        private int SpawnAmount(int max) => Math.Clamp(spawnAmount?.IntValue ?? 1, 1, max);

        private string[] CreatureCommands(string where, bool dummy)
        {
            string id = DevCommands.Quote(spawnSelected!.Id);
            string command = dummy
                ? $"dummy {id} {where}"
                : $"spawn {id} {where}{(spawnAsCrew?.Selected == true ? " 1 true" : "")}";
            return Enumerable.Repeat(command, SpawnAmount(20)).ToArray();
        }

        private void SetSpawnMode(SpawnMode mode)
        {
            spawnMode = mode;
            foreach (GUIButton button in spawnModeButtons) { button.Selected = button.UserData is SpawnMode m && m == mode; }
            for (int i = 0; i < spawnActionRows.Count; i++) { spawnActionRows[i].Visible = i == (int)mode; }
            if (spawnAsCrew != null) { spawnAsCrew.Visible = mode == SpawnMode.Creatures; }
            if (spawnResults != null && rowsAreItems == (mode == SpawnMode.Items) && spawnSelected != null && IsRowShown(spawnResults, spawnSelected))
            {
                // Creatures <-> dummies: same list, keep the selection.
                UpdateSpawnLabel();
            }
            else
            {
                spawnResults?.Deselect();
                SelectSpawnEntry(null);
            }
            // Rows are made only when the tab is on screen: building the panel (at round start) stays cheap.
            if (selectedTab == spawnTabIndex) { EnsureSpawnRows(); }
        }

        /// <summary>Called when the Spawn tab is selected.</summary>
        private void OnSpawnTabShown() => EnsureSpawnRows();

        private void EnsureSpawnRows()
        {
            bool wantItems = spawnMode == SpawnMode.Items;
            if (spawnResults == null || rowsAreItems == wantItems) { return; }
            List<SpawnEntry>? entries = wantItems ? itemIndex : creatureIndex;
            if (entries == null) { return; }
            spawnEmptyRow = FillRows(spawnResults, entries, withIcons: wantItems);
            rowsAreItems = wantItems;
            ApplySpawnFilter();
        }

        private void UpdateSpawnSearch(float deltaTime)
        {
            if (searchTimer >= 0.0f)
            {
                searchTimer -= deltaTime;
                if (searchTimer <= 0.0f)
                {
                    searchTimer = -1.0f;
                    ApplySpawnFilter();
                }
            }
            if (pickerSearchTimer >= 0.0f)
            {
                pickerSearchTimer -= deltaTime;
                if (pickerSearchTimer <= 0.0f)
                {
                    pickerSearchTimer = -1.0f;
                    ApplyPickerFilter();
                }
            }
        }

        private void ApplySpawnFilter()
        {
            if (spawnResults == null || rowsAreItems != (spawnMode == SpawnMode.Items)) { return; }
            shownCount = FilterRows(spawnResults, spawnEmptyRow, spawnSearch?.Text ?? "", packageFilter);
            if (spawnSelected != null && !IsRowShown(spawnResults, spawnSelected))
            {
                spawnResults.Deselect();
                SelectSpawnEntry(null);
            }
            UpdateSpawnLabel();
        }

        private void SelectSpawnEntry(SpawnEntry? entry)
        {
            spawnSelected = entry;
            UpdateSpawnLabel();
        }

        private void UpdateSpawnLabel()
        {
            if (spawnSelectedLabel == null) { return; }
            string count = Loc.T($"Shown: {shownCount}", $"Показано: {shownCount}");
            spawnSelectedLabel.Text = spawnSelected == null
                ? $"{count}  ·  {Loc.T("select something in the list", "выберите что-нибудь в списке")}"
                : $"{count}  ·  {spawnSelected.Name}  ({spawnSelected.Id})";
        }

        // ------------------------------------------------------------------ creature picker window

        /// <summary>Made at the end of <see cref="Build"/>, so it lies over the whole panel.</summary>
        private void BuildCreaturePicker()
        {
            if (frame == null) { return; }
            // Opaque, so the panel's buttons don't show through.
            pickerFrame = new GUIFrame(new RectTransform(Vector2.One, frame.RectTransform, Anchor.Center), style: null, color: new Color(16, 20, 24, 252))
            {
                Visible = false,
                CanBeFocused = true,
                OutlineColor = new Color(90, 100, 110)
            };
            var layout = new GUILayoutGroup(new RectTransform(new Vector2(0.94f, 0.96f), pickerFrame.RectTransform, Anchor.Center))
            {
                Stretch = true,
                AbsoluteSpacing = GUI.IntScale(5)
            };
            pickerTitle = new GUITextBlock(new RectTransform(new Vector2(1.0f, 0.055f), layout.RectTransform) { MinSize = new Point(0, GUI.IntScale(30)) },
                "", font: GUIStyle.SubHeadingFont)
            {
                CanBeFocused = false,
                AutoScaleHorizontal = true
            };
            var searchRow = new GUILayoutGroup(new RectTransform(new Vector2(1.0f, 0.05f), layout.RectTransform) { MinSize = new Point(0, GUI.IntScale(26)) }, isHorizontal: true)
            {
                Stretch = true,
                AbsoluteSpacing = GUI.IntScale(4)
            };
            pickerSearch = new GUITextBox(new RectTransform(new Vector2(0.58f, 1.0f), searchRow.RectTransform), "", font: GUIStyle.SmallFont, createClearButton: true)
            {
                ToolTip = Loc.T("Search by name or identifier", "Поиск по названию или идентификатору")
            };
            pickerSearch.OnTextChanged += (textBox, text) => { pickerSearchTimer = 0.15f; return true; };
            CreatePackageFilter(new RectTransform(new Vector2(0.42f, 1.0f), searchRow.RectTransform), pickerPackage, package =>
            {
                pickerPackage = package;
                ApplyPickerFilter();
            });
            if (pickerPackage != null && !packageNames.Contains(pickerPackage)) { pickerPackage = null; }

            pickerList = new GUIListBox(new RectTransform(new Vector2(1.0f, 0.72f), layout.RectTransform))
            {
                OnSelected = (component, obj) =>
                {
                    if (obj is not SpawnEntry entry) { return false; }
                    // A second click on the same creature picks it.
                    if (entry == pickerSelected && PlayerInput.PrimaryMouseButtonClicked()) { Safe("pick", ConfirmPicker); return true; }
                    pickerSelected = entry;
                    UpdatePickerLabel();
                    return true;
                }
            };
            pickerLabel = new GUITextBlock(new RectTransform(new Vector2(1.0f, 0.05f), layout.RectTransform) { MinSize = new Point(0, GUI.IntScale(20)) },
                "", font: GUIStyle.SmallFont, textColor: GUIStyle.TextColorBright)
            {
                CanBeFocused = false
            };
            var buttonRow = new GUILayoutGroup(new RectTransform(new Vector2(1.0f, 0.06f), layout.RectTransform) { MinSize = new Point(0, GUI.IntScale(28)) }, isHorizontal: true)
            {
                Stretch = true,
                AbsoluteSpacing = GUI.IntScale(6)
            };
            var chooseButton = new GUIButton(new RectTransform(new Vector2(0.5f, 1.0f), buttonRow.RectTransform), Loc.T("Choose", "Выбрать"), style: "GUIButtonSmall")
            {
                OnClicked = (b, obj) => { Safe("pick", ConfirmPicker); return true; }
            };
            availability.Add((chooseButton, () => pickerSelected != null));
            new GUIButton(new RectTransform(new Vector2(0.5f, 1.0f), buttonRow.RectTransform), Loc.T("Cancel", "Отмена"), style: "GUIButtonSmall")
            {
                OnClicked = (b, obj) => { ClosePicker(); return true; }
            };
        }

        /// <summary>Opens the picker over the panel; <paramref name="onPicked"/> gets the chosen creature or job.</summary>
        private void OpenCreaturePicker(string title, string currentId, Action<SpawnEntry> onPicked) =>
            OpenPicker(title, creatureIndex, currentId, onPicked);

        private void OpenSubmarinePicker(string title, string currentId, Action<SpawnEntry> onPicked) =>
            OpenPicker(title, subIndex, currentId, onPicked);

        private void OpenEventPicker(string title, string currentId, Action<SpawnEntry> onPicked) =>
            OpenPicker(title, eventIndex, currentId, onPicked);

        /// <summary>Opens the picker over the panel with <paramref name="entries"/>; <paramref name="onPicked"/> gets the choice.</summary>
        private void OpenPicker(string title, List<SpawnEntry>? entries, string currentId, Action<SpawnEntry> onPicked)
        {
            if (pickerFrame == null || pickerList == null || entries == null) { return; }
            if (pickerSource != entries)
            {
                pickerEmptyRow = FillRows(pickerList, entries, withIcons: false);
                pickerSource = entries;
                pickerSelected = null;
            }
            pickerCallback = onPicked;
            if (pickerTitle != null) { pickerTitle.Text = title; }
            pickerFrame.Visible = true;
            ApplyPickerFilter();
            SpawnEntry? current = entries.FirstOrDefault(e => e.Id.Equals(currentId, StringComparison.OrdinalIgnoreCase));
            pickerSelected = null;
            pickerList.Deselect();
            if (current != null && IsRowShown(pickerList, current))
            {
                pickerList.Select(current, GUIListBox.Force.Yes);
                pickerSelected = current;
            }
            UpdatePickerLabel();
            pickerSearch?.Select();
        }

        private void ApplyPickerFilter()
        {
            if (pickerList == null || !PickerOpen) { return; }
            pickerShown = FilterRows(pickerList, pickerEmptyRow, pickerSearch?.Text ?? "", pickerPackage);
            if (pickerSelected != null && !IsRowShown(pickerList, pickerSelected))
            {
                pickerList.Deselect();
                pickerSelected = null;
            }
            UpdatePickerLabel();
        }

        private void UpdatePickerLabel()
        {
            if (pickerLabel == null) { return; }
            string count = Loc.T($"Shown: {pickerShown}", $"Показано: {pickerShown}");
            pickerLabel.Text = pickerSelected == null
                ? $"{count}  ·  {Loc.T("click a line, then Choose (or click it again)", "щёлкните строку, затем «Выбрать» (или щёлкните ещё раз)")}"
                : $"{count}  ·  {pickerSelected.Name}  ({pickerSelected.Id})";
        }

        private void ConfirmPicker()
        {
            SpawnEntry? entry = pickerSelected;
            Action<SpawnEntry>? callback = pickerCallback;
            ClosePicker();
            if (entry != null) { callback?.Invoke(entry); }
        }

        private void ClosePicker()
        {
            if (pickerFrame != null) { pickerFrame.Visible = false; }
            if (pickerSearch != null && pickerSearch.Selected) { pickerSearch.Deselect(); }
            pickerCallback = null;
        }
    }
}
