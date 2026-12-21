#if CLIENT
using System;
using System.Collections.Generic;
using Barotrauma;
using XenoEnergistics.Core;
using XenoEnergistics.Display;
using Microsoft.Xna.Framework;

namespace XenoEnergistics.UI
{
    /// <summary>
    /// Reusable inline item searcher (prioritizing live XE grid stock) + drag-and-drop Ghost Marker slot.
    /// Never collapses distinct ammo or variant item identifiers.
    /// </summary>
    public sealed class XeItemPickerHelper
    {
        private readonly ushort _contextEntityId;
        private readonly Action<string> _onItemSelected;

        private GUITextBox? _searchBox;
        private GUIFrame? _ghostDropSlot;
        private GUIImage? _selectedIcon;
        private GUITextBlock? _selectedLabel;
        private GUITextBlock? _selectedStockLabel;
        private GUIListBox? _resultsList;
        private readonly Dictionary<string, int> _cachedStocks = new(StringComparer.OrdinalIgnoreCase);
        private string _selectedItemId = string.Empty;
        private string _lastQuery = "\u0001";

        public XeItemPickerHelper(ushort contextEntityId, Action<string> onItemSelected)
        {
            _contextEntityId = contextEntityId;
            _onItemSelected = onItemSelected ?? throw new ArgumentNullException(nameof(onItemSelected));
        }

        public string CurrentQuery => _searchBox?.Text ?? string.Empty;
        public float CurrentScroll => _resultsList?.BarScroll ?? 0f;

        public void Build(GUILayoutGroup parent, float heightRatio, string initialItemId, string? initialQuery = null, float initialScroll = 0f)
        {
            _selectedItemId = (initialItemId ?? string.Empty).Trim();

            var container = new GUILayoutGroup(new RectTransform(new Vector2(1f, heightRatio), parent.RectTransform), isHorizontal: false, Anchor.TopCenter)
            {
                Stretch = true,
                RelativeSpacing = 0.036f
            };

            // Row 1: Current selected item card (icon + name + live stock badge, also accepts drag-and-drop marking)
            _ghostDropSlot = new GUIFrame(new RectTransform(new Vector2(1f, 0.13f), container.RectTransform), style: "InnerFrameDark")
            {
                OutlineColor = new Color(65, 130, 150, 175)
            };

            var selLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.86f), _ghostDropSlot.RectTransform, Anchor.Center), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };

            _selectedIcon = new GUIImage(new RectTransform(new Vector2(0.11f, 1f), selLayout.RectTransform), (Sprite?)null, scaleToFit: true)
            {
                CanBeFocused = false,
                Visible = false
            };

            _selectedLabel = new GUITextBlock(
                new RectTransform(new Vector2(0.65f, 1f), selLayout.RectTransform),
                FormatSelectedText(_selectedItemId),
                GUIStyle.TextColorBright,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            _selectedStockLabel = new GUITextBlock(
                new RectTransform(new Vector2(0.20f, 1f), selLayout.RectTransform),
                string.Empty,
                new Color(135, 240, 200, 255),
                GUIStyle.SmallFont,
                Alignment.CenterRight)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            // Row 2: Full-width search input (matches Terminal & Crafting tabs)
            var searchRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.11f), container.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true
            };

            string seedQuery = initialQuery ?? string.Empty;
            _searchBox = new GUITextBox(
                new RectTransform(Vector2.One, searchRow.RectTransform),
                seedQuery,
                null,
                null,
                Alignment.Left,
                wrap: false,
                "",
                null,
                createClearButton: true)
            {
                OverflowClip = true,
                ToolTip = TextManager.Get("xe.display.picker.search")
            };
            _searchBox.OnTextChanged += (_, text) =>
            {
                RefreshResults(text ?? string.Empty, preserveScroll: 0f);
                return true;
            };

            // Row 3: Matching items list reusing Terminal ListBoxElement rows (icon + name + right count/id)
            _resultsList = new GUIListBox(new RectTransform(new Vector2(1f, 0.72f), container.RectTransform), isHorizontal: false)
            {
                ScrollBarVisible = true,
                Spacing = 2,
                OnSelected = (component, userData) =>
                {
                    if (userData is string id && !string.IsNullOrWhiteSpace(id))
                    {
                        float prevScroll = _resultsList?.BarScroll ?? 0f;
                        SetSelectedItem(id, invokeCallback: true);
                        _lastQuery = "\u0001";
                        RefreshResults(_searchBox?.Text ?? string.Empty, prevScroll);
                    }
                    return true;
                }
            };

            _lastQuery = "\u0001";
            RefreshResults(seedQuery, Math.Clamp(initialScroll, 0f, 1f));
        }

        public int GetCachedStock(string itemId)
        {
            if (string.IsNullOrWhiteSpace(itemId)) { return 0; }
            return _cachedStocks.TryGetValue(itemId.Trim(), out int cnt) ? cnt : 0;
        }

        public void SetSelectedItem(string itemId, bool invokeCallback = false)
        {
            _selectedItemId = (itemId ?? string.Empty).Trim();
            UpdateSelectedCard(isGhostHover: false);
            if (invokeCallback && !string.IsNullOrEmpty(_selectedItemId))
            {
                _onItemSelected(_selectedItemId);
            }
        }

        public void UpdateTick()
        {
            if (_ghostDropSlot == null || _ghostDropSlot.Rect.Width <= 0 || _ghostDropSlot.Rect.Height <= 0)
            {
                return;
            }

            if (XeDragDropBridge.IsDraggingValidItem)
            {
                XeDragDropBridge.SetActiveGhostDropZone(_ghostDropSlot.Rect, id =>
                {
                    SetSelectedItem(id.Value, invokeCallback: true);
                });

                bool hover = XeDragDropBridge.IsMouseOverActiveGhostZone();
                _ghostDropSlot.Color = hover ? new Color(35, 115, 130, 235) : new Color(25, 65, 85, 220);
                _ghostDropSlot.OutlineColor = hover ? GUIStyle.Green : Color.Cyan;
                UpdateSelectedCard(isGhostHover: hover);
            }
            else
            {
                _ghostDropSlot.Color = Color.White;
                _ghostDropSlot.OutlineColor = new Color(65, 130, 150, 175);
                UpdateSelectedCard(isGhostHover: false);
            }
        }

        private void UpdateSelectedCard(bool isGhostHover)
        {
            if (_selectedLabel != null)
            {
                string expected = isGhostHover
                    ? TextManager.Get("xe.display.picker.ghostrelease").Fallback("Release to Mark ID").Value
                    : FormatSelectedText(_selectedItemId);
                if (_selectedLabel.Text != expected)
                {
                    _selectedLabel.Text = expected;
                }
            }

            ItemPrefab? prefab = null;
            if (!string.IsNullOrWhiteSpace(_selectedItemId) && ItemPrefab.Prefabs != null)
            {
                ItemPrefab.Prefabs.TryGet(new Identifier(_selectedItemId), out prefab);
            }

            if (_selectedIcon != null)
            {
                Sprite? sp = prefab?.InventoryIcon ?? prefab?.Sprite;
                _selectedIcon.Sprite = sp;
                _selectedIcon.Visible = sp != null;
                if (prefab != null)
                {
                    _selectedIcon.Color = prefab.InventoryIcon != null ? prefab.InventoryIconColor : prefab.SpriteColor;
                }
            }

            if (_selectedStockLabel != null)
            {
                if (!string.IsNullOrWhiteSpace(_selectedItemId) && _cachedStocks.TryGetValue(_selectedItemId, out int cnt) && cnt > 0)
                {
                    _selectedStockLabel.Text = $"x{cnt}";
                    _selectedStockLabel.Visible = true;
                }
                else
                {
                    _selectedStockLabel.Text = string.Empty;
                    _selectedStockLabel.Visible = false;
                }
            }
        }

        public void RefreshResults(string rawQuery, float preserveScroll = 0f)
        {
            if (_resultsList == null) { return; }
            string query = (rawQuery ?? string.Empty).Trim();
            if (string.Equals(query, _lastQuery, StringComparison.Ordinal) && _resultsList.Content.CountChildren > 0)
            {
                return;
            }
            _lastQuery = query;
            _resultsList.ClearChildren();

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var gridStocks = CollectOnlineGridStock();
            _cachedStocks.Clear();
            foreach (var kv in gridStocks)
            {
                _cachedStocks[kv.Key] = kv.Value;
            }
            UpdateSelectedCard(isGhostHover: false);

            var stockEntries = new List<(string Id, string Name, int Count)>();

            foreach (var kv in gridStocks)
            {
                string id = kv.Key;
                string name = ResolveName(id);
                if (!Matches(query, id, name)) { continue; }
                stockEntries.Add((id, name, kv.Value));
            }
            stockEntries.Sort(static (a, b) =>
            {
                int cmp = b.Count.CompareTo(a.Count);
                return cmp != 0 ? cmp : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });

            int added = 0;
            int rowWidth = Math.Max(160, _resultsList.Content.Rect.Width - 18);
            int rowH = Math.Max(26, GUI.IntScale(28f));

            for (int i = 0; i < stockEntries.Count && added < 20; i++)
            {
                var e = stockEntries[i];
                if (!seen.Add(e.Id)) { continue; }
                AddRow(e.Name, $"x{e.Count}", e.Id, isStock: true, rowWidth, rowH);
                added++;
            }

            if (ItemPrefab.Prefabs != null && added < 35)
            {
                foreach (var prefab in ItemPrefab.Prefabs)
                {
                    if (prefab == null || prefab.Identifier.IsEmpty) { continue; }
                    string id = prefab.Identifier.Value;
                    if (seen.Contains(id)) { continue; }
                    if (prefab.HideInMenus) { continue; }
                    string name = prefab.Name?.Value ?? id;
                    if (!Matches(query, id, name)) { continue; }
                    seen.Add(id);
                    AddRow(name, id, id, isStock: false, rowWidth, rowH);
                    added++;
                    if (added >= 35) { break; }
                }
            }

            if (added == 0)
            {
                new GUITextBlock(
                    new RectTransform(new Point(rowWidth, rowH), _resultsList.Content.RectTransform, isFixedSize: true),
                    TextManager.Get("xe.display.picker.noresults").Fallback("No matching items"),
                    GUIStyle.TextColorDim,
                    GUIStyle.SmallFont,
                    Alignment.Center)
                {
                    CanBeFocused = false
                };
            }
            XeUiChromeHelper.FlushListBox(_resultsList, Math.Clamp(preserveScroll, 0f, 1f));
        }

        private void AddRow(string displayName, string rightText, string itemId, bool isStock, int rowWidth, int rowH)
        {
            if (_resultsList == null) { return; }
            ItemPrefab? prefab = null;
            ItemPrefab.Prefabs?.TryGet(new Identifier(itemId), out prefab);
            bool isSel = string.Equals(_selectedItemId, itemId, StringComparison.OrdinalIgnoreCase);
            Color primaryColor = isSel
                ? GUIStyle.Yellow
                : (isStock ? GUIStyle.TextColorBright : GUIStyle.TextColorNormal);
            Color rightColor = isStock ? new Color(120, 235, 185, 255) : GUIStyle.TextColorDim;
            XeUiChromeHelper.CreateItemRow(
                _resultsList.Content.RectTransform,
                rowWidth,
                rowH,
                prefab,
                displayName,
                primaryColor,
                rightText,
                rightColor,
                itemId,
                selected: isSel);
        }

        private Dictionary<string, int> CollectOnlineGridStock()
        {
            var dict = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            if (Authority.IsServerAuthority && XeServices.Storage != null && _contextEntityId != 0)
            {
                if (Entity.FindEntityByID(_contextEntityId) is Item ctxItem)
                {
                    var grid = XeDisplayTelemetryService.ResolveGridForPanel(ctxItem);
                    if (grid != null && grid.IsOnline)
                    {
                        var counts = XeServices.Storage.GetTotalItemCountsByIdentifier(grid.GridId);
                        foreach (var kv in counts)
                        {
                            if (!kv.Key.IsEmpty && kv.Value > 0)
                            {
                                dict[kv.Key.Value] = kv.Value;
                            }
                        }
                        return dict;
                    }
                }
            }

            // Client fallback: read cached telemetry snapshots or active TerminalViewModel entries
            if (Authority.IsClientOnly)
            {
                var snap = XeDisplayTelemetryService.GetCachedTelemetry(XeDisplayClusterManager.ResolveMasterPanelId(_contextEntityId));
                if (snap != null)
                {
                    for (int i = 0; i < snap.Items.Count; i++)
                    {
                        var it = snap.Items[i];
                        if (!string.IsNullOrWhiteSpace(it.ItemId))
                        {
                            dict[it.ItemId] = Math.Max(it.UsableCount, it.TotalCount);
                        }
                    }
                }
                var vmTotals = new Dictionary<Identifier, int>();
                TerminalViewModel.Instance.GetTotalCountsByIdentifier(vmTotals);
                foreach (var kv in vmTotals)
                {
                    if (kv.Key.IsEmpty || kv.Value <= 0) { continue; }
                    string id = kv.Key.Value;
                    if (!dict.ContainsKey(id))
                    {
                        dict[id] = kv.Value;
                    }
                }
            }

            return dict;
        }

        private static bool Matches(string query, string id, string name)
        {
            if (string.IsNullOrEmpty(query)) { return true; }
            return XeSearchMatcher.Matches(query, name, id);
        }

        private static string ResolveName(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) { return "-"; }
            if (ItemPrefab.Prefabs.TryGet(new Identifier(id), out var p) && !string.IsNullOrWhiteSpace(p.Name?.Value))
            {
                return p.Name.Value;
            }
            return id;
        }

        private static string FormatSelectedText(string id)
        {
            string prefix = TextManager.Get("xe.display.picker.selected").Fallback("Target").Value;
            if (string.IsNullOrWhiteSpace(id))
            {
                return $"{prefix}: -";
            }
            return $"{prefix}: {ResolveName(id)}";
        }
    }
}
#endif
