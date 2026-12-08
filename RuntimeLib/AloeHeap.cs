using System;
using System.Collections.Generic;
using Aloe.CommonLib;
using System.Linq;

namespace Aloe.RuntimeLib
{
    /// <summary>
    /// Physical heap used by the C# reference VM.
    /// Heap Slot is fixed at 8 bytes. ObjectId stays stable when an object moves.
    /// </summary>
    public sealed class AloeHeap
    {
        public const int HeapSlotSize = 8;

        private readonly Dictionary<long, AloeObjectTableEntry> _objects = new();
        private readonly List<AloeHeapBank> _banks = new();
        private readonly object _gate = new();
        private long _nextObjectId = 1;
        private int _nextBankId = 1;
        private long _allocationVersion;
        private long _referenceGraphVersion;
        private long _lifetimeVersion;

        public AloeHeap(int bankSlotCapacity = 128)
        {
            if (bankSlotCapacity <= 0)
                throw new ArgumentOutOfRangeException(nameof(bankSlotCapacity));

            BankSlotCapacity = bankSlotCapacity;
        }

        public int BankSlotCapacity { get; }
        public IReadOnlyDictionary<long, AloeObjectTableEntry> ObjectTable
        {
            get { lock (_gate) return new Dictionary<long, AloeObjectTableEntry>(_objects); }
        }
        public IReadOnlyList<AloeHeapBank> Banks
        {
            get { lock (_gate) return _banks.ToArray(); }
        }
        public bool ContainsObject(long objectId)
        {
            lock (_gate) return _objects.ContainsKey(objectId);
        }

        /// <summary>Total bytes occupied by live Aloe Object slots.</summary>
        public long UsedBytes { get { lock (_gate) return _objects.Values.Sum(x => (long)x.AllocatedBytes); } }

        /// <summary>Total bytes reserved by currently allocated Aloe heap Banks.</summary>
        public long ReservedBytes { get { lock (_gate) return _banks.Sum(x => (long)x.SlotCapacity * HeapSlotSize); } }
        internal object SyncRoot => _gate;
        internal long AllocationVersion { get { lock (_gate) return _allocationVersion; } }
        internal long ReferenceGraphVersion { get { lock (_gate) return _referenceGraphVersion; } }
        internal long LifetimeVersion { get { lock (_gate) return _lifetimeVersion; } }

        public long Allocate(ReadOnlySpan<byte> data, long referenceGroupId = 0, int fieldCount = 0, string? typeName = null)
        {
            lock (_gate)
            {
            if (fieldCount < 0) throw new ArgumentOutOfRangeException(nameof(fieldCount));
            var physicalBytes = Math.Max(data.Length, fieldCount * HeapSlotSize);
            var slotCount = GetRequiredSlotCount(physicalBytes);
            var bank = AcquireBank(slotCount);
            var startSlot = bank.Allocate(slotCount);
            bank.Write(startSlot, slotCount, data);

            var objectId = _nextObjectId++;
            var entry = new AloeObjectTableEntry(
                objectId,
                bank.BankId,
                startSlot,
                slotCount,
                data.Length,
                referenceGroupId,
                fieldCount,
                typeName);
            _objects.Add(objectId, entry);
            _allocationVersion++;
            _referenceGraphVersion++;
            _lifetimeVersion++;
            return objectId;
            }
        }

        public byte[] ReadObject(long objectId)
        {
            lock (_gate)
            {
            var entry = GetEntry(objectId);
            return GetBank(entry.BankId).Read(entry.StartSlot, entry.DataSizeBytes);
            }
        }

        public AloeObjectTableEntry GetEntry(long objectId)
        {
            lock (_gate)
            {
            if (!_objects.TryGetValue(objectId, out var entry))
                throw new KeyNotFoundException($"Unknown ObjectId: {objectId}.");
            return entry;
            }
        }

        public AloeValue GetField(long objectId, int fieldIndex)
        {
            lock (_gate)
            {
            var entry = GetEntry(objectId);
            return entry.GetCurrentField(fieldIndex);
            }
        }

        public AloeValue GetCommittedField(long objectId, int fieldIndex)
        {
            lock (_gate)
            {
            var entry = GetEntry(objectId);
            return entry.GetCommittedField(fieldIndex);
            }
        }

        /// <summary>Write directly to Committed State. Used by construction and non-Tick synchronous execution.</summary>
        public void SetField(long objectId, int fieldIndex, AloeValue value)
        {
            lock (_gate)
            {
            var entry = GetEntry(objectId);
            var previous = entry.GetCommittedField(fieldIndex, allowUninitialized: true);

            if (previous.IsObject)
                RemoveReference(objectId, previous.AsObjectId);

            entry.SetCommittedField(fieldIndex, value);

            if (value.IsObject)
                AddReference(objectId, value.AsObjectId);

            _lifetimeVersion++;
            }
        }

        /// <summary>Write Tick-local Volatile State while retaining the old Committed reference until commit.</summary>
        public void SetVolatileField(long objectId, int fieldIndex, AloeValue value)
        {
            lock (_gate)
            {
            var entry = GetEntry(objectId);

            if (entry.TryGetVolatileField(fieldIndex, out var previousVolatile) && previousVolatile.IsObject)
                RemoveReference(objectId, previousVolatile.AsObjectId);

            entry.SetVolatileField(fieldIndex, value);
            if (value.IsObject)
                AddReference(objectId, value.AsObjectId);

            _lifetimeVersion++;
            }
        }

        internal void ResizeCollection(long objectId, IReadOnlyList<AloeValue> values, bool volatileState)
        {
            lock (_gate)
            {
                var entry = GetEntry(objectId);
                if (entry.TypeName is not { } typeName ||
                    !typeName.StartsWith("list:", StringComparison.Ordinal) && !typeName.StartsWith("nested:list:", StringComparison.Ordinal) &&
                    !typeName.StartsWith("set:", StringComparison.Ordinal) && !typeName.StartsWith("map:", StringComparison.Ordinal))
                    throw new InvalidOperationException("Only List, Set or Map heap objects can be resized.");
                var requiredSlots = GetRequiredSlotCount(Math.Max(entry.DataSizeBytes, checked(values.Count * HeapSlotSize)));
                if (requiredSlots != entry.SlotCount)
                {
                    var oldBank = GetBank(entry.BankId);
                    var data = oldBank.Read(entry.StartSlot, entry.DataSizeBytes);
                    if (IsDedicatedBank(oldBank) && entry.StartSlot == 0 && oldBank.UsedSlotCount == entry.SlotCount &&
                        requiredSlots > BankSlotCapacity && requiredSlots <= oldBank.SlotCapacity)
                    {
                        // A large collection alone in its dedicated Bank grows or shrinks in place.
                        oldBank.Release(0, entry.SlotCount);
                        oldBank.Reserve(0, requiredSlots);
                        oldBank.Write(0, requiredSlots, data);
                    }
                    else
                    {
                        var newBank = AcquireBank(requiredSlots);
                        var newStart = newBank.Allocate(requiredSlots);
                        newBank.Write(newStart, requiredSlots, data);
                        oldBank.Release(entry.StartSlot, entry.SlotCount);
                        entry.BankId = newBank.BankId;
                        entry.StartSlot = newStart;
                        if (IsDedicatedBank(oldBank) && oldBank.UsedSlotCount == 0)
                            _banks.Remove(oldBank);
                    }
                    entry.SlotCount = requiredSlots;
                }
                entry.ResizeFields(values, volatileState);
                SetReferences(objectId, entry.GetReferenceValues().Where(x => x.IsObject).Select(x => x.AsObjectId));
                _allocationVersion++;
                _lifetimeVersion++;
            }
        }

        /// <summary>
        /// Decision 0065: discard all dirty Volatile fields after a failed Tick, keeping Committed State and
        /// restoring Committed reference edges.
        /// </summary>
        public int DiscardVolatileFields()
        {
            lock (_gate)
            {
                var discarded = 0;
                foreach (var entry in _objects.Values)
                {
                    if (entry.HasVolatileResize)
                    {
                        discarded += entry.FieldCount;
                        entry.DiscardVolatileState();
                        SetReferences(entry.ObjectId, entry.GetCommittedReferenceValues().Where(x => x.IsObject).Select(x => x.AsObjectId));
                        continue;
                    }
                    foreach (var fieldIndex in entry.GetDirtyFieldIndices())
                    {
                        if (entry.TryGetVolatileField(fieldIndex, out var value) && value.IsObject)
                            RemoveReference(entry.ObjectId, value.AsObjectId);
                        discarded++;
                    }
                    entry.DiscardVolatileState();
                }
                if (discarded > 0)
                    _lifetimeVersion++;
                return discarded;
            }
        }

        /// <summary>Commit all dirty Volatile fields. The Volatile reference edge becomes the Committed edge.</summary>
        public int CommitVolatileFields()
        {
            lock (_gate)
            {
            var committed = 0;
            foreach (var entry in _objects.Values)
            {
                if (entry.HasVolatileResize)
                {
                    entry.CommitVolatileResize();
                    SetReferences(entry.ObjectId, entry.GetCommittedReferenceValues().Where(x => x.IsObject).Select(x => x.AsObjectId));
                    committed += entry.FieldCount;
                    continue;
                }
                foreach (var fieldIndex in entry.GetDirtyFieldIndices())
                {
                    var previousCommitted = entry.GetCommittedField(fieldIndex, allowUninitialized: true);
                    if (previousCommitted.IsObject)
                        RemoveReference(entry.ObjectId, previousCommitted.AsObjectId);

                    entry.CommitVolatileField(fieldIndex);
                    committed++;
                }
            }

            if (committed > 0)
                _lifetimeVersion++;
            return committed;
            }
        }

        public void SetDestructionCandidate(long objectId, bool value = true)
        {
            lock (_gate)
            {
            var entry = GetEntry(objectId);
            if (entry.IsDestructionCandidate == value) return;
            entry.IsDestructionCandidate = value;
            _lifetimeVersion++;
            }
        }

        public void SetExternalReferenceCount(long objectId, int count)
        {
            lock (_gate)
            {
            if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
            var entry = GetEntry(objectId);
            if (entry.ExternalReferenceCount == count) return;
            entry.ExternalReferenceCount = count;
            _lifetimeVersion++;
            }
        }

        public void SetCallBufferStrongReferenceCount(long objectId, int count)
        {
            lock (_gate)
            {
            if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
            var entry = GetEntry(objectId);
            if (entry.CallBufferStrongReferenceCount == count) return;
            entry.CallBufferStrongReferenceCount = count;
            _lifetimeVersion++;
            }
        }

        /// <summary>Add one strong Object Reference edge from source to target.</summary>
        public void AddReference(long sourceObjectId, long targetObjectId)
        {
            lock (_gate)
            {
            var source = GetEntry(sourceObjectId);
            _ = GetEntry(targetObjectId);
            source.AddOutgoingReference(targetObjectId);
            source.ReferenceDirty = true;
            GetEntry(targetObjectId).ReferenceDirty = true;
            _referenceGraphVersion++;
            _lifetimeVersion++;
            }
        }

        /// <summary>Remove one strong Object Reference edge from source to target.</summary>
        public bool RemoveReference(long sourceObjectId, long targetObjectId)
        {
            lock (_gate)
            {
            var source = GetEntry(sourceObjectId);
            if (!source.RemoveOutgoingReference(targetObjectId))
                return false;
            source.ReferenceDirty = true;
            if (_objects.TryGetValue(targetObjectId, out var target))
                target.ReferenceDirty = true;
            _referenceGraphVersion++;
            _lifetimeVersion++;
            return true;
            }
        }

        /// <summary>Replace all strong outgoing references for an Object.</summary>
        public void SetReferences(long sourceObjectId, IEnumerable<long> targetObjectIds)
        {
            lock (_gate)
            {
            if (targetObjectIds == null) throw new ArgumentNullException(nameof(targetObjectIds));
            var source = GetEntry(sourceObjectId);
            var counts = new Dictionary<long, int>();
            foreach (var targetObjectId in targetObjectIds)
            {
                _ = GetEntry(targetObjectId);
                counts.TryGetValue(targetObjectId, out var count);
                counts[targetObjectId] = count + 1;
            }

            if (source.OutgoingReferences.Count == counts.Count &&
                source.OutgoingReferences.All(x => counts.TryGetValue(x.Key, out var c) && c == x.Value))
                return;

            var affectedTargets = source.OutgoingReferences.Keys.Concat(counts.Keys).Distinct().ToArray();
            source.ReplaceOutgoingReferences(counts);
            source.ReferenceDirty = true;
            foreach (var targetId in affectedTargets)
            {
                if (_objects.TryGetValue(targetId, out var target))
                    target.ReferenceDirty = true;
            }
            _referenceGraphVersion++;
            _lifetimeVersion++;
            }
        }

        /// <summary>
        /// Replaces the runtime-temporary root counts used for the next GC step.
        /// Duplicate ObjectIds are counted as multiple temporary references.
        /// </summary>
        public void SetRuntimeTemporaryRoots(IEnumerable<long> objectIds)
        {
            lock (_gate)
            {
            if (objectIds == null) throw new ArgumentNullException(nameof(objectIds));
            var next = new Dictionary<long, int>();
            foreach (var objectId in objectIds)
            {
                if (_objects.ContainsKey(objectId))
                {
                    next.TryGetValue(objectId, out var count);
                    next[objectId] = count + 1;
                }
            }

            var changed = false;
            foreach (var entry in _objects.Values)
            {
                next.TryGetValue(entry.ObjectId, out var count);
                if (entry.RuntimeTemporaryReferenceCount != count)
                {
                    entry.RuntimeTemporaryReferenceCount = count;
                    changed = true;
                }
            }

            if (changed) _lifetimeVersion++;
            }
        }

        internal static int GetRequiredSlotCount(int dataSizeBytes)
        {
            if (dataSizeBytes < 0) throw new ArgumentOutOfRangeException(nameof(dataSizeBytes));
            return Math.Max(1, (dataSizeBytes + HeapSlotSize - 1) / HeapSlotSize);
        }

        internal AloeHeapBank GetBank(int bankId)
        {
            lock (_gate)
                return _banks.FirstOrDefault(x => x.BankId == bankId)
                    ?? throw new KeyNotFoundException($"Unknown BankId: {bankId}.");
        }

        internal AloeHeapBank CreateBank() => CreateBank(BankSlotCapacity);

        private AloeHeapBank CreateBank(int slotCapacity)
        {
            lock (_gate)
            {
            var bank = new AloeHeapBank(_nextBankId++, slotCapacity);
            _banks.Add(bank);
            return bank;
            }
        }

        internal void Sweep(long objectId)
        {
            lock (_gate)
            {
            var entry = GetEntry(objectId);
            GetBank(entry.BankId).Release(entry.StartSlot, entry.SlotCount);
            _objects.Remove(objectId);
            _referenceGraphVersion++;
            _lifetimeVersion++;
            }
        }

        internal void Move(long objectId, int targetBankId, int targetStartSlot)
        {
            lock (_gate)
            {
            var entry = GetEntry(objectId);
            var source = GetBank(entry.BankId);
            var target = GetBank(targetBankId);

            if (!target.CanReserve(targetStartSlot, entry.SlotCount))
                throw new InvalidOperationException(
                    $"Target Bank {targetBankId} slot {targetStartSlot} is no longer available.");

            var bytes = source.ReadRaw(entry.StartSlot, entry.SlotCount);
            target.Reserve(targetStartSlot, entry.SlotCount);
            target.WriteRaw(targetStartSlot, entry.SlotCount, bytes);
            source.Release(entry.StartSlot, entry.SlotCount);

            entry.BankId = targetBankId;
            entry.StartSlot = targetStartSlot;
            }
        }

        internal bool FreeBankIfEmpty(int bankId)
        {
            lock (_gate)
            {
            var bank = GetBank(bankId);
            if (bank.UsedSlotCount != 0)
                return false;

            _banks.Remove(bank);
            return true;
            }
        }

        private AloeHeapBank? FindBankWithCapacity(int slotCount)
            => _banks.FirstOrDefault(x => !IsDedicatedBank(x) && x.TryFindFreeRange(slotCount, out _));

        /// <summary>
        /// CR-2026-12-08: an object that fits in BankSlotCapacity slots uses the ordinary Banks as before. A larger
        /// object (a List, Set, Map or array of more than BankSlotCapacity elements) gets a Bank of its own whose
        /// capacity is the next power of two, so a growing collection can resize in place. There is no size limit
        /// other than .NET array limits.
        /// </summary>
        private AloeHeapBank AcquireBank(int slotCount)
        {
            if (slotCount <= BankSlotCapacity)
                return FindBankWithCapacity(slotCount) ?? CreateBank();
            var capacity = slotCount <= 1 << 30 ? (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)slotCount) : slotCount;
            return CreateBank(capacity);
        }

        /// <summary>A Bank larger than BankSlotCapacity, created for one large object.</summary>
        private bool IsDedicatedBank(AloeHeapBank bank) => bank.SlotCapacity > BankSlotCapacity;

        /// <summary>
        /// Removes dedicated Banks that no longer hold any object (called after the safepoint reclaim). Ordinary
        /// Banks stay until GC.require() frees them.
        /// </summary>
        internal int FreeEmptyDedicatedBanks()
        {
            lock (_gate)
            {
                var removed = _banks.RemoveAll(x => IsDedicatedBank(x) && x.UsedSlotCount == 0);
                if (removed > 0)
                    _allocationVersion++;
                return removed;
            }
        }
    }

    public sealed class AloeObjectTableEntry
    {
        internal AloeObjectTableEntry(
            long objectId,
            int bankId,
            int startSlot,
            int slotCount,
            int dataSizeBytes,
            long referenceGroupId,
            int fieldCount,
            string? typeName)
        {
            ObjectId = objectId;
            BankId = bankId;
            StartSlot = startSlot;
            SlotCount = slotCount;
            DataSizeBytes = dataSizeBytes;
            ReferenceGroupId = referenceGroupId;
            TypeName = typeName;
            _committedFields = Enumerable.Repeat(AloeValue.Null, fieldCount).ToArray();
            _volatileFields = Enumerable.Repeat(AloeValue.Null, fieldCount).ToArray();
            _volatileDirty = new bool[fieldCount];
        }

        private readonly Dictionary<long, int> _outgoingReferences = new();
        private AloeValue[] _committedFields;
        private AloeValue[] _volatileFields;
        private bool[] _volatileDirty;
        private bool _volatileResize;

        public long ObjectId { get; }
        public int BankId { get; internal set; }
        public int StartSlot { get; internal set; }
        public int SlotCount { get; internal set; }
        public int DataSizeBytes { get; }
        public int AllocatedBytes => SlotCount * AloeHeap.HeapSlotSize;
        public int FieldCount => _volatileResize ? _volatileFields.Length : _committedFields.Length;
        public int CommittedFieldCount => _committedFields.Length;
        internal bool HasVolatileResize => _volatileResize;
        public string? TypeName { get; }
        public long ReferenceGroupId { get; internal set; }
        public bool ReferenceDirty { get; internal set; } = true;
        public IReadOnlyDictionary<long, int> OutgoingReferences => _outgoingReferences;
        public int ReferenceCount { get; internal set; }
        /// <summary>Strong references entering this Object from outside the Aloe heap (host/native).</summary>
        public int ExternalReferenceCount { get; internal set; }
        public int GroupExternalReferenceCount { get; internal set; }
        public int RuntimeTemporaryReferenceCount { get; internal set; }
        public int CallBufferStrongReferenceCount { get; internal set; }
        public int GroupRuntimeTemporaryReferenceCount { get; internal set; }
        public int GroupCallBufferStrongReferenceCount { get; internal set; }
        public bool IsDestructionCandidate { get; set; }

        public bool IsReclaimable =>
            IsDestructionCandidate &&
            GroupExternalReferenceCount == 0 &&
            GroupRuntimeTemporaryReferenceCount == 0 &&
            GroupCallBufferStrongReferenceCount == 0;

        internal AloeValue GetCurrentField(int fieldIndex, bool allowUninitialized = false)
        {
            ValidateFieldIndex(fieldIndex, FieldCount);
            var value = _volatileDirty[fieldIndex]
                ? _volatileFields[fieldIndex]
                : _committedFields[fieldIndex];
            if (!allowUninitialized && value.IsNull)
                throw new InvalidOperationException($"Field {fieldIndex} of object {ObjectId} is uninitialized.");
            return value;
        }

        internal AloeValue GetCommittedField(int fieldIndex, bool allowUninitialized = false)
        {
            ValidateFieldIndex(fieldIndex, _committedFields.Length);
            var value = _committedFields[fieldIndex];
            if (!allowUninitialized && value.IsNull)
                throw new InvalidOperationException($"Field {fieldIndex} of object {ObjectId} is uninitialized.");
            return value;
        }

        internal bool TryGetVolatileField(int fieldIndex, out AloeValue value)
        {
            ValidateFieldIndex(fieldIndex, FieldCount);
            if (_volatileDirty[fieldIndex])
            {
                value = _volatileFields[fieldIndex];
                return true;
            }
            value = AloeValue.Null;
            return false;
        }

        internal void SetCommittedField(int fieldIndex, AloeValue value)
        {
            ValidateFieldIndex(fieldIndex, _committedFields.Length);
            _committedFields[fieldIndex] = value;
        }

        internal void SetVolatileField(int fieldIndex, AloeValue value)
        {
            ValidateFieldIndex(fieldIndex, FieldCount);
            _volatileFields[fieldIndex] = value;
            _volatileDirty[fieldIndex] = true;
        }

        internal IReadOnlyList<int> GetDirtyFieldIndices()
        {
            var result = new List<int>();
            for (var i = 0; i < _volatileDirty.Length; i++)
            {
                if (_volatileDirty[i]) result.Add(i);
            }
            return result;
        }

        internal void CommitVolatileField(int fieldIndex)
        {
            ValidateFieldIndex(fieldIndex, FieldCount);
            if (!_volatileDirty[fieldIndex]) return;
            _committedFields[fieldIndex] = _volatileFields[fieldIndex];
            _volatileFields[fieldIndex] = AloeValue.Null;
            _volatileDirty[fieldIndex] = false;
        }

        internal void ResizeFields(IReadOnlyList<AloeValue> values, bool volatileState)
        {
            var next = values.ToArray();
            if (volatileState)
            {
                _volatileFields = next;
                _volatileDirty = Enumerable.Repeat(true, next.Length).ToArray();
                _volatileResize = true;
            }
            else
            {
                _committedFields = next;
                _volatileFields = Enumerable.Repeat(AloeValue.Null, next.Length).ToArray();
                _volatileDirty = new bool[next.Length];
                _volatileResize = false;
            }
        }

        internal void DiscardVolatileState()
        {
            _volatileFields = Enumerable.Repeat(AloeValue.Null, _committedFields.Length).ToArray();
            _volatileDirty = new bool[_committedFields.Length];
            _volatileResize = false;
        }

        internal void CommitVolatileResize()
        {
            _committedFields = _volatileFields;
            _volatileFields = Enumerable.Repeat(AloeValue.Null, _committedFields.Length).ToArray();
            _volatileDirty = new bool[_committedFields.Length];
            _volatileResize = false;
        }

        internal IReadOnlyList<AloeValue> GetReferenceValues()
            => _volatileResize
                ? _committedFields.Concat(_volatileFields).ToArray()
                : _committedFields.Concat(_volatileFields.Where((_, i) => _volatileDirty[i])).ToArray();

        internal IReadOnlyList<AloeValue> GetCommittedReferenceValues() => _committedFields;

        private void ValidateFieldIndex(int fieldIndex, int length)
        {
            if ((uint)fieldIndex >= (uint)length)
                throw new IndexOutOfRangeException($"Field index {fieldIndex} is out of range for object {ObjectId}.");
        }

        internal void AddOutgoingReference(long targetObjectId)
        {
            _outgoingReferences.TryGetValue(targetObjectId, out var count);
            _outgoingReferences[targetObjectId] = count + 1;
        }

        internal bool RemoveOutgoingReference(long targetObjectId)
        {
            if (!_outgoingReferences.TryGetValue(targetObjectId, out var count))
                return false;
            if (count <= 1) _outgoingReferences.Remove(targetObjectId);
            else _outgoingReferences[targetObjectId] = count - 1;
            return true;
        }

        internal void ReplaceOutgoingReferences(IReadOnlyDictionary<long, int> references)
        {
            _outgoingReferences.Clear();
            foreach (var pair in references)
                _outgoingReferences.Add(pair.Key, pair.Value);
        }
    }

    public sealed class AloeHeapBank
    {
        private readonly byte[] _memory;
        private readonly bool[] _occupied;

        internal AloeHeapBank(int bankId, int slotCapacity)
        {
            BankId = bankId;
            SlotCapacity = slotCapacity;
            _memory = new byte[slotCapacity * AloeHeap.HeapSlotSize];
            _occupied = new bool[slotCapacity];
        }

        public int BankId { get; }
        public int SlotCapacity { get; }
        public int UsedSlotCount => _occupied.Count(x => x);
        public int AvailableSlotCount => SlotCapacity - UsedSlotCount;
        public double Occupancy => SlotCapacity == 0 ? 0 : (double)UsedSlotCount / SlotCapacity;

        internal int Allocate(int slotCount)
        {
            if (!TryFindFreeRange(slotCount, out var startSlot))
                throw new InvalidOperationException($"Bank {BankId} has no contiguous range of {slotCount} slots.");
            Reserve(startSlot, slotCount);
            return startSlot;
        }

        internal bool TryFindFreeRange(int slotCount, out int startSlot)
        {
            if (slotCount <= 0 || slotCount > SlotCapacity)
            {
                startSlot = -1;
                return false;
            }

            var run = 0;
            for (var i = 0; i < _occupied.Length; i++)
            {
                if (!_occupied[i])
                {
                    run++;
                    if (run == slotCount)
                    {
                        startSlot = i - slotCount + 1;
                        return true;
                    }
                }
                else
                {
                    run = 0;
                }
            }

            startSlot = -1;
            return false;
        }

        internal bool CanReserve(int startSlot, int slotCount)
        {
            if (startSlot < 0 || slotCount <= 0 || startSlot + slotCount > SlotCapacity)
                return false;

            for (var i = startSlot; i < startSlot + slotCount; i++)
            {
                if (_occupied[i]) return false;
            }
            return true;
        }

        internal void Reserve(int startSlot, int slotCount)
        {
            if (!CanReserve(startSlot, slotCount))
                throw new InvalidOperationException($"Bank {BankId} range is not available.");

            for (var i = startSlot; i < startSlot + slotCount; i++)
                _occupied[i] = true;
        }

        internal void Release(int startSlot, int slotCount)
        {
            for (var i = startSlot; i < startSlot + slotCount; i++)
                _occupied[i] = false;

            Array.Clear(_memory, startSlot * AloeHeap.HeapSlotSize, slotCount * AloeHeap.HeapSlotSize);
        }

        internal void Write(int startSlot, int slotCount, ReadOnlySpan<byte> data)
        {
            if (data.Length > slotCount * AloeHeap.HeapSlotSize)
                throw new ArgumentException("Data does not fit in allocated Heap Slots.", nameof(data));

            data.CopyTo(_memory.AsSpan(startSlot * AloeHeap.HeapSlotSize));
        }

        internal byte[] Read(int startSlot, int dataSizeBytes)
        {
            var result = new byte[dataSizeBytes];
            _memory.AsSpan(startSlot * AloeHeap.HeapSlotSize, dataSizeBytes).CopyTo(result);
            return result;
        }

        internal byte[] ReadRaw(int startSlot, int slotCount)
        {
            var result = new byte[slotCount * AloeHeap.HeapSlotSize];
            _memory.AsSpan(startSlot * AloeHeap.HeapSlotSize, result.Length).CopyTo(result);
            return result;
        }

        internal void WriteRaw(int startSlot, int slotCount, ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length != slotCount * AloeHeap.HeapSlotSize)
                throw new ArgumentException("Raw move size must match the Heap Slot allocation.", nameof(bytes));
            bytes.CopyTo(_memory.AsSpan(startSlot * AloeHeap.HeapSlotSize));
        }
    }
}
