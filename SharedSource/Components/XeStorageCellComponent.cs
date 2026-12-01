using System;
using System.Xml.Linq;
using Barotrauma;
using XenoEnergistics.Storage;

namespace Barotrauma.Items.Components
{
    /// <summary>
    /// Portable AE2-style digital storage cell item component storing quantized item counts
    /// and persisting compact state across campaign saves via SerializedPayload.
    /// </summary>
    public sealed class XeStorageCellComponent : ItemComponent
    {
        private readonly XeVirtualCellStore _store = new();

        [Serialize(1024, IsPropertySaveable.No, description: "Maximum storage bytes supported by this cell.")]
        public int MaxBytes { get; set; } = 1024;

        [Serialize(63, IsPropertySaveable.No, description: "Maximum distinct (Identifier, Quality) item types stored in this cell.")]
        public int MaxTypes { get; set; } = 63;

        [Serialize(8, IsPropertySaveable.No, description: "Byte overhead per distinct item type stored in this cell.")]
        public int BytesPerType { get; set; } = 8;

        [Serialize(false, IsPropertySaveable.No, description: "If true, this cell acts as an Armory Cell optimized for stateful equipment and containers.")]
        public bool IsArmoryCell { get; set; }

        [Serialize("", IsPropertySaveable.Yes, description: "Compact persisted digital cell payload.")]
        public string SerializedPayload { get; set; } = string.Empty;

        public XeVirtualCellStore Store => _store;
        public int UsedBytes => _store.UsedBytes;
        public int UsedTypes => _store.UsedTypes;
        public int StoredItemCount => _store.StoredItemCount;
        public bool IsCellEmpty => _store.IsEmpty;
        public bool IsPayloadDirty { get; private set; }

        public XeStorageCellComponent(Item item, ContentXElement element)
            : base(item, element)
        {
            _store.Configure(MaxBytes, MaxTypes, BytesPerType, IsArmoryCell);
            if (!string.IsNullOrEmpty(SerializedPayload))
            {
                _store.Deserialize(SerializedPayload);
            }
        }

        public void MarkPayloadDirty()
        {
            IsPayloadDirty = true;
        }

        public void SyncPayloadFromStore(bool force = false)
        {
            if (!force && !IsPayloadDirty)
            {
                return;
            }
            SerializedPayload = _store.Serialize();
            IsPayloadDirty = false;
        }

        public override void OnItemLoaded()
        {
            base.OnItemLoaded();
            _store.Configure(MaxBytes, MaxTypes, BytesPerType, IsArmoryCell);
            _store.Deserialize(SerializedPayload);
            IsPayloadDirty = false;
        }

        public override void Load(ContentXElement componentElement, bool usePrefabValues, IdRemap idRemap, bool isItemSwap)
        {
            base.Load(componentElement, usePrefabValues, idRemap, isItemSwap);
            _store.Configure(MaxBytes, MaxTypes, BytesPerType, IsArmoryCell);
            _store.Deserialize(SerializedPayload);
            IsPayloadDirty = false;
        }

        public override XElement Save(XElement parentElement)
        {
            SyncPayloadFromStore(force: true);
            return base.Save(parentElement);
        }
    }
}
