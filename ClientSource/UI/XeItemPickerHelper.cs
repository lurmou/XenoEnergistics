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
        private GUITextBlock? _ghostSlotLabel;
        private GUITextBlock? _selectedLabel;
        private GUIListBox? _resultsList;
        private string _selectedItemId = string.Empty;
        private string _lastQuery = "\u0001";

        public XeItemPickerHelper(ushort contextEntityId, Action<string> onItemSelected)
        {
            _contextEntityId = contextEntityId;
            _onItemSelected = onItemSelected ?? throw new ArgumentNullException(nameof(onItemSelected));
        }

        public void Build(GUILayoutGroup parent, float heightRatio, string initialItemId)
        {
            _selectedItemId = (initialItemId ?? string.Empty).Trim();

            var container = new GUILayoutGroup(new RectTransform(new Vector2(1f, heightRatio), parent.RectTransform), isHorizontal: false, Anchor.TopCenter)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };

            // Row 1: Current selected + Ghost Drop slot
            var topRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.20f), container.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };

            _selectedLabel = new GUITextBlock(
                new RectTransform(new Vector2(0.56f, 1f), topRow.RectTransform),
                FormatSelectedText(_selectedItemId),
                GUIStyle.TextColorBright,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            _ghostDropSlot = new GUIFrame(new RectTransform(new Vector2(0.44f, 1f), topRow.RectTransform), style: "InnerFrame")
            {
                Color = new Color(25, 55, 72, 210),
                OutlineColor = Color.Cyan * 0.75f
            };
            _ghostSlotLabel = new GUITextBlock(
                new RectTransform(new Vector2(0.94f, 0.90f), _ghostDropSlot.RectTransform, Anchor.Center),
                TextManager.Get("xe.display.picker.ghostdrop").Fallback("Drop Item Here to Mark"),
                Color.LightCyan,
                GUIStyle.SmallFont,
                Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            // Row 2: Search input
            var searchRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.16f), container.RectTransform), isHorizontal: true, Anchor.CenterLeft)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };

            new GUITextBlock(
                new RectTransform(new Vector2(0.22f, 1f), searchRow.RectTransform),
                TextManager.Get("xe.display.picker.search").Fallback("Search"),
                GUIStyle.TextColorNormal,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            _searchBox = new GUITextBox(
                new RectTransform(new Vector2(0.78f, 1f), searchRow.RectTransform),
                string.Empty,
                null,
                null,
                Alignment.Left,
                wrap: false,
                "",
                null,
                createClearButton: true)
            {
                OverflowClip = true
            };
            _searchBox.OnTextChanged += (_, text) =>
            {
                RefreshResults(text ?? string.Empty);
                return true;
            };

            // Row 3: Matching items list (online grid stock first, then catalog)
            _resultsList = new GUIListBox(new RectTransform(new Vector2(1f, 0.60f), container.RectTransform), isHorizontal: false)
            {
                ScrollBarVisible = true,
                OnSelected = (component, userData) =>
                {
                    if (userData is string id && !string.IsNullOrWhiteSpace(id))
                    {
                        SetSelectedItem(id, invokeCallback: true);
                    }
                    return true;
                }
            };

            _lastQuery = "\u0001";
            RefreshResults(_searchBox.Text ?? string.Empty);
        }

        public void SetSelectedItem(string itemId, bool invokeCallback = false)
        {
            _selectedItemId = (itemId ?? string.Empty).Trim();
            if (_selectedLabel != null)
            {
                _selectedLabel.Text = FormatSelectedText(_selectedItemId);
            }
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
                if (_ghostSlotLabel != null)
                {
                    _ghostSlotLabel.Text = hover
                        ? TextManager.Get("xe.display.picker.ghostrelease").Fallback("Release to Mark ID")
                        : TextManager.Get("xe.display.picker.ghostdrop").Fallback("Drop Item Here to Mark");
                }
            }
            else
            {
                _ghostDropSlot.Color = new Color(22, 36, 48, 200);
                _ghostDropSlot.OutlineColor = Color.Cyan * 0.55f;
                if (_ghostSlotLabel != null)
                {
                    _ghostSlotLabel.Text = TextManager.Get("xe.display.picker.ghostdrop").Fallback("Drop Item Here to Mark");
                }
            }
        }

        public void RefreshResults(string rawQuery)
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
            const int rowH = 24;

            for (int i = 0; i < stockEntries.Count && added < 20; i++)
            {
                var e = stockEntries[i];
                if (!seen.Add(e.Id)) { continue; }
                AddRow($"{e.Name}  [{e.Count}]", e.Id, isStock: true, rowWidth, rowH);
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
                    AddRow($"{name}  ({id})", id, isStock: false, rowWidth, rowH);
                    added++;
                    if (added >= 35) { break; }
                }
            }

            if (added == 0)
            {
                new GUITextBlock(
                    new RectTransform(new Point(rowWidth, rowH), _resultsList.Content.RectTransform),
                    TextManager.Get("xe.display.picker.noresults").Fallback("No matching items"),
                    GUIStyle.TextColorDim,
                    GUIStyle.SmallFont,
                    Alignment.Center)
                {
                    CanBeFocused = false
                };
            }
        }

        private void AddRow(string text, string itemId, bool isStock, int rowWidth, int rowH)
        {
            if (_resultsList == null) { return; }
            var tb = new GUITextBlock(
                new RectTransform(new Point(rowWidth, rowH), _resultsList.Content.RectTransform),
                text,
                isStock ? new Color(135, 240, 200, 255) : GUIStyle.TextColorNormal,
                GUIStyle.SmallFont,
                Alignment.CenterLeft)
            {
                UserData = itemId,
                AutoScaleHorizontal = true
            };
            if (string.Equals(_selectedItemId, itemId, StringComparison.OrdinalIgnoreCase))
            {
                tb.TextColor = GUIStyle.Yellow;
            }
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
