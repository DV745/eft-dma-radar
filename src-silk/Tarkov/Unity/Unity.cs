using eft_dma_radar.Silk.DMA.ScatterAPI;
using SilkUtils = eft_dma_radar.Silk.Misc.Utils;

namespace eft_dma_radar.Silk.Tarkov.Unity
{
    // ─────────────────────────────────────────────────────────────────────────────
    // IL2CPP Unity engine constants, layout structs, and GOM resolution.
    // ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// All Unity engine offsets — both IL2CPP object layout and native transform hierarchy.
    /// Update when game patches break functionality.
    /// </summary>
    internal static class UnityOffsets
    {
        // ── GameObject ──────────────────────────────────────────────────────
        public const uint GO_ObjectClass   = 0x80;  // GameObject → ObjectClass (m_Object)
        public const uint GO_Components    = 0x48;  // GameObject → ComponentArray (Unity 6)
        public const uint GO_Name          = 0x78;
        public const uint GO_IsActive      = 0x14;  // GameObject → m_IsActive (byte/bool)

        // ── Component ───────────────────────────────────────────────────────
        public const uint Comp_ObjectClass = 0x10;  // Component → ObjectClass (Unity 6, GameObject chain +0x10)
        public const uint Comp_GameObject  = 0x48;  // Component → parent GameObject pointer (Unity 6)
        // ── ObjectClass name chain ──────────────────────────────────────────
        public static readonly uint[] ObjClass_ToNamePtr = [0x0, 0x10];

        /// <summary>
        /// 6-element pointer chain: C# object → MonoBehaviour → GameObject → Components → Transform → ObjectClass → TransformInternal.
        /// Works for any MonoBehaviour-derived object (exfils, loot items, etc.).
        /// </summary>
        public static readonly uint[] TransformChain =
        [
            0x10,               // ObjectClass → MonoBehaviour
            Comp_GameObject,    // 0x58 — Component → GameObject
            GO_Components,      // 0x58 — GameObject → ComponentArray
            0x08,               // First component (Transform)
            Comp_ObjectClass,   // Unity 6: Transform component +0x10 → native TransformAccess
        ];

        // ── ModuleBase (UnityPlayer.dll offsets) ────────────────────────────
        public const uint GomFallback        = 0x2053CB0;  // UnityPlayer.dll Unity 6 (6000.5.7f1)
        public const uint AllCameras         = 0x1F7CB00;  // AllCameras static (Unity 6)

        // ── ObjectClass helpers ──────────────────────────────────────────────
        public static class ObjectClass
        {
            /// <summary>ObjectClass + 0x10 → MonoBehaviour.</summary>
            public const uint MonoBehaviourOffset = 0x10;
        }

        // ── Camera struct offsets (sig-scanned at runtime, fallback values) ──
        public static class Camera
        {
            /// <summary>Camera + offset → 4×4 ViewProjection matrix (Matrix4x4).</summary>
            public static uint ViewMatrix = 0x118;

            /// <summary>Camera + offset → Field of View (float, degrees).</summary>
            public static uint FOV = 0x198;

            /// <summary>Camera + offset → Aspect Ratio (float).</summary>
            public static uint AspectRatio = 0x510;

            /// <summary>IsAdded offset after +0x10 dereference (DEC 2025).</summary>
            public const uint DerefIsAddedOffset = 0x35;
        }

        // ── Il2Cpp generic List<T> layout ────────────────────────────────────
        public static class List
        {
            /// <summary>Offset from List base to _items (the backing array pointer).</summary>
            public const uint ArrOffset = 0x10;

            /// <summary>Offset from the array base to the first element (element[0]).</summary>
            public const uint ArrStartOffset = 0x20;
        }

        // ── IL2CPP Managed List<T> ──────────────────────────────────────────
        public static class ManagedList
        {
            public const uint ItemsPtr = 0x10;  // Pointer to items array
            public const uint Count = 0x18;     // Count of items (_size)
        }

        // ── IL2CPP Managed Array header ─────────────────────────────────────
        public static class ManagedArray
        {
            public const uint FirstElement = 0x20;  // First element (after header)
            public const int ElementSize = 0x8;     // Size of pointer element
        }

        // ── MongoID struct layout ───────────────────────────────────────────
        public static class MongoID
        {
            public const uint TimeStamp = 0x00;     // uint
            public const uint Counter = 0x08;       // ulong
            public const uint StringID = 0x10;      // string pointer
        }

        // ── HashSet<T> with inline MongoID storage ──────────────────────────
        public static class IL2CPPHashSet
        {
            public const uint Entries = 0x18;           // Pointer to entries array
            public const uint Count = 0x1C;             // int — count
            public const int EntrySize = 0x20;          // 32 bytes per entry
            public const uint EntryValueOffset = 0x08;  // MongoID value starts here

            // Entry layout:
            //   +0x00: hashCode (int) + next (int)
            //   +0x08: MongoID value (struct inline)
            //     +0x00: _timeStamp (uint)
            //     +0x08: _counter (ulong)
            //     +0x10: _stringID (string pointer)
        }

        // ── TransformInternal native layout ──────────────────────────────────
        public static class TransformAccess
        {
            /// <summary>TransformInternal + 0x60 → pointer to TransformHierarchy.</summary>
            public const uint HierarchyOffset = 0x60;

            /// <summary>TransformInternal + 0x68 → int index into the hierarchy arrays.</summary>
            public const uint IndexOffset = 0x68;
        }

        // ── TransformHierarchy native layout ─────────────────────────────────
        public static class TransformHierarchy
        {
            /// <summary>TransformHierarchy + 0x50 → pointer to indices array (int[]).</summary>
            public const uint IndicesOffset = 0x50;

            /// <summary>TransformHierarchy + 0x60 → pointer to vertices array (TrsX[]).</summary>
            public const uint VerticesOffset = 0x60;
        }

        // ── Unity Animator ────────────────────────────────────────────────────
        public static class UnityAnimator
        {
            /// <summary>Animator.m_Speed field offset.</summary>
            public const uint Speed = 0x4B0;
        }

        // ── LevelSettings pointer chain ──────────────────────────────────────
        public static class LevelSettings
        {
            /// <summary>
            /// Chain from a "---Custom_levelsettings---" GameObject to the managed LevelSettings instance.
            /// GO → ComponentArray → second component (0x18) → ObjectClass.
            /// </summary>
            public static readonly uint[] LevelSettingsChain =
            [
                GO_Components,      // 0x58 — GameObject → ComponentArray
                0x18,               // Second component (LevelSettings)
                Comp_ObjectClass,   // 0x20 — Component → ObjectClass
            ];
        }
    }

    // ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// TRS element in a Unity TransformHierarchy vertices array.
    /// Layout: Translation(Vector3) + pad(float) + Rotation(Quaternion) + Scale(Vector3) + pad(float) = 48 bytes.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct TrsX
    {
        public readonly Vector3 T;        // translation (12 bytes)
        private readonly float _pad0;     // padding (4 bytes)
        public readonly Quaternion Q;     // rotation (16 bytes)
        public readonly Vector3 S;        // scale (12 bytes)
        private readonly float _pad1;     // padding (4 bytes)

        /// <summary>
        /// Walks the transform hierarchy from pre-read vertex/index data and returns the world position.
        /// Pure math — no DMA reads. Returns the raw computed position; callers validate as needed.
        /// </summary>
        internal static Vector3 ComputeWorldPosition(
            ReadOnlySpan<TrsX> vertices,
            ReadOnlySpan<int> parentIndices,
            int index,
            int maxIterations = 4096)
        {
            var pos = vertices[index].T;
            int parent = parentIndices[index];
            int iter = 0;

            while (parent >= 0 && parent < vertices.Length && iter++ < maxIterations)
            {
                ref readonly var p = ref vertices[parent];
                pos = Vector3.Transform(pos, p.Q);
                pos *= p.S;
                pos += p.T;
                parent = parentIndices[parent];
            }

            return pos;
        }
    }

    // ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Mirrors the IL2CPP LinkedListObject struct (Sequential, Pack=8).
    /// [0x00] PreviousObjectLink
    /// [0x08] NextObjectLink
    /// [0x10] ThisObject (the actual GameObject ptr)
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal readonly struct LinkedListObject
    {
        public readonly ulong PreviousObjectLink;
        public readonly ulong NextObjectLink;
        public readonly ulong ThisObject;
    }

    // ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// IL2CPP ComponentArray layout — embedded inside a GameObject at offset <see cref="UnityOffsets.GO_Components"/>.
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    internal readonly struct ComponentArray
    {
        public readonly ulong ArrayBase;
        public readonly ulong MemLabelId;
        public readonly ulong Size;
        public readonly ulong Capacity;

        [StructLayout(LayoutKind.Explicit, Pack = 1, Size = 0x10)]
        internal readonly struct Entry
        {
            [FieldOffset(0x8)]
            public readonly ulong Component;
        }
    }

    // ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Mirrors the IL2CPP GameObject struct layout.
    /// </summary>
    [StructLayout(LayoutKind.Explicit)]
    internal readonly struct GameObject
    {
        [FieldOffset(0x08)]
        public readonly int InstanceID;

        [FieldOffset((int)UnityOffsets.GO_ObjectClass)]
        public readonly ulong ObjectClass;

        [FieldOffset((int)UnityOffsets.GO_Components)]
        public readonly ComponentArray Components;

        [FieldOffset((int)UnityOffsets.GO_Name)]
        public readonly ulong NamePtr;
    }

    // ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Mirrors the IL2CPP GameObjectManager struct.
    /// [0x20] LastActiveNode  — pointer to last LinkedListObject
    /// [0x28] ActiveNodes     — pointer to first LinkedListObject
    /// </summary>
    [StructLayout(LayoutKind.Explicit)]
    internal readonly struct GOM
    {
        private const int MaxWalkNodes = 2048;
        private const int MaxWalkMs = 2_000;

        [FieldOffset(0x18)] public readonly ulong LastActiveNode;
        [FieldOffset(0x20)] public readonly ulong ActiveNodes;

        // ── Name cache ───────────────────────────────────────────────────────
        private static readonly Dictionary<string, ulong> _nameCache = new();
        private static readonly Lock _cacheLock = new();

        public static void ClearCache()
        {
            lock (_cacheLock)
                _nameCache.Clear();
        }

        // ── Cached resolved addresses ────────────────────────────────────────
        private static ulong _cachedGomAddr;

        /// <summary>Reads the GOM struct from a resolved GOM address.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static GOM Get(ulong gomAddress)
            => Memory.ReadValue<GOM>(gomAddress, false);

        // ── GOM address resolution ────────────────────────────────────────────

        // ── Direct signatures: mov [rip+rel32] / mov reg,[rip+rel32] ─────
        // These reference the GOM global directly via a RIP-relative operand.
        // (Sig, RelOffset, InstrLen, Desc)
        private static readonly (string Sig, int RelOff, int InstrLen, string Desc)[] GomDirectSigs =
        [
            // mov [rip+rel32], rax — GOM init store
            ("48 89 05 ? ? ? ? 48 83 C4 ? C3 33 C9", 3, 7, "mov [rip+rel32],rax (GOM init store)"),
            // mov [rip+rel32], rbp — GOM store variant
            ("48 89 2D ? ? ? ? 48 8B 6C 24 ? 48 83 C4 ? 5E C3 33 ED", 3, 7, "mov [rip+rel32],rbp (GOM store)"),
            // mov rsi, [rip+rel32] — GOM read
            ("48 8B 35 ? ? ? ? 48 85 F6 0F 84 ? ? ? ? 8B 46", 3, 7, "mov rsi,[rip+rel32] (GOM read)"),
            // mov rdx, [rip+rel32] — GOM read variant
            ("48 8B 15 ? ? ? ? 48 83 C2 ? 48 3B DA", 3, 7, "mov rdx,[rip+rel32] (GOM read)"),
            // mov rcx, [rip+rel32] — GOM read variant
            ("48 8B 0D ? ? ? ? 4C 8D 4C 24 ? 4C 8D 44 24 ? 89 44 24", 3, 7, "mov rcx,[rip+rel32] (GOM read)"),
        ];

        // ── Call-site signatures: E8 rel32 → sub_180A40AB0 (GOM getter) ──
        // These are call-site patterns that invoke the GOM getter function
        // (sub_180A40AB0: mov rax, cs:qword_181A233A0; retn).
        // We resolve the E8 target, then read the getter body to find the global.
        // (Sig, RelOffset, InstrLen, Desc)
        private static readonly (string Sig, int RelOff, int InstrLen, string Desc)[] GomCallSiteSigs =
        [
            ("E8 ? ? ? ? 4C 8D 45 ? 89 5D ? 48 8D 55", 1, 5, "call GomGetter (variant 1)"),
            ("E8 ? ? ? ? 8B 48 ? ? ? ? ? ? ? ? 48 8D 77", 1, 5, "call GomGetter (variant 2)"),
            ("E8 ? ? ? ? 48 8B 58 ? 48 8D 78 ? 48 3B DF 74 ? ? ? ? 48 8B 53", 1, 5, "call GomGetter (variant 3)"),
            ("E8 ? ? ? ? 8B 48 ? ? ? ? ? ? ? ? 48 8D 6F", 1, 5, "call GomGetter (variant 4)"),
            ("E8 ? ? ? ? 48 8B 58 ? 48 8D 78 ? 48 3B DF 74 ? 66 66 66 0F 1F 84 00", 1, 5, "call GomGetter (variant 5)"),
            ("E8 ? ? ? ? 4C 8D 44 24 ? C7 44 24 ? ? ? ? ? 48 8D 54 24 ? 48 8B C8", 1, 5, "call GomGetter (variant 6)"),
            ("E8 ? ? ? ? 4C 8D 44 24 ? 89 5C 24 ? 48 8D 54 24", 1, 5, "call GomGetter (variant 7)"),
        ];

        // ── Broad signatures: short patterns that may match many sites ─────
        // Generic mov [rip+rel32] store patterns — extremely patch-resilient.
        // Will match 100+ locations, so we use FindSignatures (multi-match)
        // and validate each candidate with IsValidGomPtr().
        // (Sig, RelOffset, InstrLen, Desc)
        private static readonly (string Sig, int RelOff, int InstrLen, string Desc)[] GomBroadSigs =
        [
            // mov [rip+rel32],reg; add rsp,imm8 — generic store before epilogue
            ("48 89 05 ? ? ? ? 48 83 C4", 3, 7, "mov [rip+rel32],rax; add rsp (broad)"),
        ];

        private const int BroadSigMaxMatches = 256;

        public static ulong GetAddr(ulong unityBase)
        {
            if (SilkUtils.IsValidVirtualAddress(_cachedGomAddr))
                return _cachedGomAddr;

            // Phase 1: Try direct mov [rip+rel32] signatures — read the GOM global directly
            ulong unvalidatedGom = 0;
            foreach (var (sig, relOff, instrLen, desc) in GomDirectSigs)
            {
                try
                {
                    ulong addr = Memory.FindSignature(sig, "UnityPlayer.dll");
                    if (!SilkUtils.IsValidVirtualAddress(addr))
                        continue;

                    int rva = Memory.ReadValue<int>(addr + (ulong)relOff, false);
                    ulong ptr = Memory.ReadPtr(addr + (ulong)instrLen + (ulong)rva, false);
                    if (SilkUtils.IsValidVirtualAddress(ptr))
                    {
                        if (!IsValidGomPtr(ptr))
                        {
                            if (unvalidatedGom == 0)
                                unvalidatedGom = ptr;
                            continue;
                        }

                        Log.WriteLine($"[GOM] Located via direct sig: {desc}");
                        _cachedGomAddr = ptr;
                        return ptr;
                    }
                }
                catch { }
            }

            // Phase 2: Try E8 call-site signatures — resolve call target then read getter body
            foreach (var (sig, relOff, instrLen, desc) in GomCallSiteSigs)
            {
                try
                {
                    ulong callAddr = Memory.FindSignature(sig, "UnityPlayer.dll");
                    if (!SilkUtils.IsValidVirtualAddress(callAddr))
                        continue;

                    int callRel = Memory.ReadValue<int>(callAddr + (ulong)relOff, false);
                    ulong targetFunc = callAddr + (ulong)instrLen + (ulong)callRel;

                    if (!SilkUtils.IsValidVirtualAddress(targetFunc))
                        continue;

                    if (TryResolveGetterGlobal(targetFunc, out var globalPtr))
                    {
                        Log.WriteLine($"[GOM] Located via call-site sig: {desc}");
                        _cachedGomAddr = globalPtr;
                        return globalPtr;
                    }
                }
                catch { }
            }

            // Phase 3: Try broad/generic signatures (multi-match with validation)
            foreach (var (sig, relOff, instrLen, desc) in GomBroadSigs)
            {
                try
                {
                    var matches = Memory.FindSignatures(sig, "UnityPlayer.dll", BroadSigMaxMatches);
                    foreach (var addr in matches)
                    {
                        if (!SilkUtils.IsValidVirtualAddress(addr))
                            continue;

                        int rva = Memory.ReadValue<int>(addr + (ulong)relOff, false);
                        ulong ptr = addr + (ulong)instrLen + (ulong)rva;

                        if (!Memory.TryReadPtr(ptr, out var gomAddr, false))
                            continue;

                        if (IsValidGomPtr(gomAddr))
                        {
                            Log.WriteLine($"[GOM] Located via broad sig: {desc} (matched {matches.Length} sites)");
                            _cachedGomAddr = gomAddr;
                            return gomAddr;
                        }
                    }
                }
                catch { }
            }

            // Phase 4: Fallback — hardcoded offset
            try
            {
                ulong fallback = Memory.ReadPtr(unityBase + UnityOffsets.GomFallback, false);
                if (SilkUtils.IsValidVirtualAddress(fallback))
                {
                    Log.WriteLine("[GOM] Located via hardcoded offset");
                    _cachedGomAddr = fallback;
                    return fallback;
                }
            }
            catch { }

            if (SilkUtils.IsValidVirtualAddress(unvalidatedGom))
            {
                Log.WriteLine("[GOM] WARNING: using unvalidated direct-sig GOM (layout check failed).");
                _cachedGomAddr = unvalidatedGom;
                return unvalidatedGom;
            }

            throw new InvalidOperationException("Failed to locate GameObjectManager");
        }

        /// <summary>
        /// Reads the first 7 bytes of a getter function and checks for:
        ///   48 8B 05 XX XX XX XX  (mov rax, [rip+rel32])
        /// If matched, resolves the RIP-relative global and dereferences it.
        /// </summary>
        private static bool TryResolveGetterGlobal(ulong funcAddr, out ulong result)
        {
            result = 0;
            Span<byte> header = stackalloc byte[7];
            if (!Memory.TryReadBuffer(funcAddr, header, false))
                return false;

            // 48 8B 05 = REX.W mov rax, [rip+rel32]
            if (header[0] != 0x48 || header[1] != 0x8B || header[2] != 0x05)
                return false;

            int innerRel = BitConverter.ToInt32(header[3..]);
            ulong globalAddr = funcAddr + 7 + (ulong)innerRel;

            if (!Memory.TryReadPtr(globalAddr, out result, false))
                return false;

            return SilkUtils.IsValidVirtualAddress(result);
        }

        /// <summary>
        /// Validates that <paramref name="ptr"/> points to a plausible GOM struct.
        /// A valid GOM has readable ActiveNodes (0x28) and LastActiveNode (0x20)
        /// pointers, and the first linked-list node has a valid ThisObject.
        /// </summary>
        private static bool IsValidGomPtr(ulong ptr)
        {
            if (!SilkUtils.IsValidVirtualAddress(ptr))
                return false;

            // Read the two key fields: LastActiveNode (0x18) and ActiveNodes (0x20)
            if (!Memory.TryReadValue<ulong>(ptr + 0x18, out var lastActive, false))
                return false;
            if (!SilkUtils.IsValidVirtualAddress(lastActive))
                return false;

            if (!Memory.TryReadValue<ulong>(ptr + 0x20, out var activeNodes, false))
                return false;
            if (!SilkUtils.IsValidVirtualAddress(activeNodes))
                return false;

            // Probe the first node — it should be a valid LinkedListObject with a valid ThisObject
            if (!Memory.TryReadValue<LinkedListObject>(activeNodes, out var firstNode, false))
                return false;

            return SilkUtils.IsValidVirtualAddress(firstNode.ThisObject);
        }

        /// <summary>
        /// Resets the cached GOM / AllCameras addresses. Call on game stop.
        /// </summary>
        internal static void ResetCachedAddresses()
        {
            _cachedGomAddr = 0;
            ClearCache();
        }

        // ── Linked-list walk ──────────────────────────────────────────────────

        /// <summary>
        /// Searches the GOM active linked list for a GameObject whose name matches <paramref name="name"/>.
        /// Caches the result for faster subsequent lookups.
        /// Returns 0 if not found.
        /// </summary>
        public ulong GetGameObjectByName(string name, bool ignoreCase = true, bool useCache = true)
        {
            if (string.IsNullOrEmpty(name))
                return 0;

            if (useCache)
            {
                lock (_cacheLock)
                {
                    if (_nameCache.TryGetValue(name, out var cached) && SilkUtils.IsValidVirtualAddress(cached))
                        return cached;
                }
            }

            var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

            ulong result = ScanByNameFast(name, comparison);

            if (SilkUtils.IsValidVirtualAddress(result) && useCache)
            {
                lock (_cacheLock)
                    _nameCache[name] = result;
            }

            return result;
        }

        private const int FastMaxNodes = 2048;
        private const int FastBatch = 512;

        /// <summary>
        /// Bounded, sentinel-skipping scan: collects node addresses, then scatter-reads
        /// nodes and GameObject name pointers in batches.
        /// </summary>
        private ulong ScanByNameFast(string name, StringComparison comparison)
        {
            if (!Memory.TryReadValue<LinkedListObject>(ActiveNodes, out var head, false)) return 0;
            if (!Memory.TryReadValue<LinkedListObject>(LastActiveNode, out var tail, false)) return 0;

            var addrs = new List<ulong>(FastMaxNodes);
            ulong curr = head.NextObjectLink;
            while (SilkUtils.IsValidVirtualAddress(curr) && curr != tail.ThisObject && addrs.Count < FastMaxNodes)
            {
                addrs.Add(curr);
                if (!Memory.TryReadValue<ulong>(curr + 0x8, out curr, false))
                    break;
            }
            if (addrs.Count == 0) return 0;

            var objs = new ulong[addrs.Count];
            for (int off = 0; off < addrs.Count; off += FastBatch)
            {
                int n = Math.Min(FastBatch, addrs.Count - off);
                var entries = new ScatterReadEntry<ulong>[n];
                var batch = new IScatterEntry[n];
                for (int i = 0; i < n; i++)
                {
                    entries[i] = ScatterReadEntry<ulong>.Get(addrs[off + i] + 0x10, 0);
                    batch[i] = entries[i];
                }
                Memory.ReadScatter(batch, false);
                for (int i = 0; i < n; i++)
                    if (!entries[i].IsFailed)
                        objs[off + i] = entries[i].Result;
            }

            var namePtrs = new ulong[addrs.Count];
            for (int off = 0; off < addrs.Count; off += FastBatch)
            {
                int n = Math.Min(FastBatch, addrs.Count - off);
                var entries = new ScatterReadEntry<ulong>[n];
                var batch = new IScatterEntry[n];
                for (int i = 0; i < n; i++)
                {
                    ulong o = objs[off + i];
                    entries[i] = ScatterReadEntry<ulong>.Get(
                        SilkUtils.IsValidVirtualAddress(o) ? o + UnityOffsets.GO_Name : 0, 0);
                    batch[i] = entries[i];
                }
                Memory.ReadScatter(batch, false);
                for (int i = 0; i < n; i++)
                    if (!entries[i].IsFailed)
                        namePtrs[off + i] = entries[i].Result;
            }

            for (int i = 0; i < addrs.Count; i++)
            {
                if (!SilkUtils.IsValidVirtualAddress(namePtrs[i])) continue;
                if (Memory.TryReadString(namePtrs[i], out var s, 64, useCache: false)
                    && s is not null && string.Equals(s, name, comparison))
                    return objs[i];
            }
            return 0;
        }

        /// <summary>
        /// Walks the GOM active linked list and searches each GameObject's component array
        /// for a component whose IL2CPP klass pointer matches <paramref name="klassPtr"/>.
        /// Returns the objectClass pointer of the first matching component, or 0.
        /// Much faster than name-based search (saves ~2 DMA reads per component).
        /// </summary>
        public ulong FindBehaviourByKlassPtr(ulong klassPtr)
        {
            if (!SilkUtils.IsValidVirtualAddress(klassPtr))
                return 0;

            return ScanComponentsBatched((klass, _) => klass == klassPtr);
        }

        /// <summary>
        /// Walks the GOM active linked list and searches each GameObject's component array
        /// for a component whose IL2CPP class name matches <paramref name="className"/>.
        /// Returns the objectClass pointer of the first matching component, or 0.
        /// </summary>
        public ulong FindBehaviourByClassName(string className)
        {
            if (string.IsNullOrEmpty(className))
                return 0;

            return ScanComponentsBatched((_, objectClass) =>
            {
                var name = Il2CppClass.ReadName(objectClass, useCache: true);
                return name is not null && name.Equals(className, StringComparison.Ordinal);
            });
        }

        private const int ScanMaxNodes = 250_000;
        private const int ScanBudgetMs = 8_000;
        private const int ScanBatchNodes = 512;
        private const int ScanMaxCompsPerObject = 48;
        private const int ScanReadChunk = 2048;
        private const long ScanCompleteTtlMs = 10_000;
        private const long ScanPartialTtlMs = 120_000;

        // Walk state is shared by every lookup. The list is walked from both ends toward the middle
        // in time-boxed slices, and each slice records the component classes it saw, so repeated or
        // concurrent lookups continue the walk instead of each restarting it from the head.
        private static readonly Lock _scanLock = new();
        private static readonly Dictionary<ulong, ulong> _scanKlasses = new(); // klass -> first objectClass seen
        private static readonly HashSet<ulong> _scanSeen = new();
        private static LinkedListObject _scanFwd, _scanBwd;
        private static ulong _scanHeadAddr, _scanFwdEnd, _scanBwdEnd;
        private static bool _scanStarted, _scanComplete, _scanForwardTurn;
        private static int _scanSteps;
        private static long _scanStamp;

        private static void ResetScan()
        {
            _scanKlasses.Clear();
            _scanSeen.Clear();
            _scanStarted = false;
            _scanComplete = false;
            _scanForwardTurn = true;
            _scanSteps = 0;
        }

        /// <summary>
        /// Scans the GOM active list for a component whose klass satisfies <paramref name="match"/>.
        /// Nodes are collected in batches and each pipeline stage (component array, component
        /// pointers, object class, klass) is read with a single scatter, so a full list scan
        /// costs a handful of DMA round trips per batch instead of several per node.
        /// <paramref name="match"/> receives (klass, objectClass) and is evaluated once per distinct klass per lookup.
        /// </summary>
        private ulong ScanComponentsBatched(Func<ulong, ulong, bool> match)
        {
            lock (_scanLock)
            {
                long now = Environment.TickCount64;
                bool expired = now - _scanStamp > (_scanComplete ? ScanCompleteTtlMs : ScanPartialTtlMs);
                if (!_scanStarted || expired || _scanHeadAddr != ActiveNodes)
                    ResetScan();

                foreach (var (klass, objectClass) in _scanKlasses)
                    if (match(klass, objectClass))
                        return objectClass;

                if (_scanComplete)
                    return 0;

                if (!_scanStarted)
                {
                    if (!Memory.TryReadValue<LinkedListObject>(ActiveNodes, out var first, true)) return 0;
                    if (!Memory.TryReadValue<LinkedListObject>(LastActiveNode, out var last, true)) return 0;
                    _scanHeadAddr = ActiveNodes;
                    _scanFwd = first;
                    _scanBwd = last;
                    _scanFwdEnd = last.ThisObject;
                    _scanBwdEnd = first.ThisObject;
                    _scanStarted = true;
                    _scanStamp = now;
                }

                return WalkAndTest(match);
            }
        }

        private static ulong WalkAndTest(Func<ulong, ulong, bool> match)
        {
            var sw = Stopwatch.StartNew();
            var batch = new List<ulong>(ScanBatchNodes);

            while (true)
            {
                bool forward = _scanForwardTurn;
                _scanForwardTurn = !_scanForwardTurn;

                batch.Clear();
                bool finished = forward
                    ? CollectBatch(ref _scanFwd, true, _scanFwdEnd, batch)
                    : CollectBatch(ref _scanBwd, false, _scanBwdEnd, batch);

                var hit = TestBatch(batch, match);
                _scanStamp = Environment.TickCount64;

                if (finished)
                {
                    _scanComplete = true;
                    if (hit == 0)
                        Log.WriteLine($"[GOM] Scan complete: {_scanSeen.Count} objects, {_scanKlasses.Count} component classes, no match ({sw.ElapsedMilliseconds} ms).");
                    return hit;
                }

                if (hit != 0)
                    return hit;

                if (sw.ElapsedMilliseconds > ScanBudgetMs)
                {
                    Log.WriteLine($"[GOM] Scan paused: {_scanSeen.Count} objects walked, {_scanKlasses.Count} component classes so far (will resume).");
                    return 0;
                }
            }
        }

        /// <summary>
        /// Advances one end of the list by up to <see cref="ScanBatchNodes"/> GameObjects.
        /// Returns true once the walk is over (reached the opposite end, met the other walker, or hit a broken link).
        /// </summary>
        private static bool CollectBatch(ref LinkedListObject cursor, bool forward, ulong endObject, List<ulong> batch)
        {
            while (batch.Count < ScanBatchNodes)
            {
                ulong obj = cursor.ThisObject;
                bool valid = SilkUtils.IsValidVirtualAddress(obj);
                if (valid)
                {
                    if (!_scanSeen.Add(obj))
                        return true;
                    batch.Add(obj);
                }

                if ((valid && obj == endObject) || ++_scanSteps >= ScanMaxNodes)
                    return true;

                ulong next = forward ? cursor.NextObjectLink : cursor.PreviousObjectLink;
                if (!SilkUtils.IsValidVirtualAddress(next)
                    || !Memory.TryReadValue<LinkedListObject>(next, out cursor, true))
                    return true;
            }
            return false;
        }

        private static ulong TestBatch(List<ulong> gameObjects, Func<ulong, ulong, bool> match)
        {
            if (gameObjects.Count == 0)
                return 0;

            // Stage 1: component array base + size for every GameObject
            var arrayBaseAddrs = new ulong[gameObjects.Count];
            var sizeAddrs = new ulong[gameObjects.Count];
            for (int i = 0; i < gameObjects.Count; i++)
            {
                arrayBaseAddrs[i] = gameObjects[i] + UnityOffsets.GO_Components;
                sizeAddrs[i] = gameObjects[i] + UnityOffsets.GO_Components + 0x10;
            }
            var arrayBases = ScatterReadPtrs(arrayBaseAddrs);
            var sizes = ScatterReadPtrs(sizeAddrs);

            // Stage 2: component pointers (entry stride 0x10, pointer at +0x8)
            var compAddrs = new List<ulong>();
            for (int i = 0; i < gameObjects.Count; i++)
            {
                if (!SilkUtils.IsValidVirtualAddress(arrayBases[i]) || sizes[i] == 0)
                    continue;
                int count = (int)Math.Min(sizes[i], ScanMaxCompsPerObject);
                for (int c = 0; c < count; c++)
                    compAddrs.Add(arrayBases[i] + (ulong)c * 0x10 + 0x8);
            }
            if (compAddrs.Count == 0)
                return 0;
            var comps = ScatterReadPtrs(compAddrs);

            // Stage 3: component -> object class
            var objAddrs = new List<ulong>(comps.Length);
            foreach (var comp in comps)
                if (SilkUtils.IsValidVirtualAddress(comp))
                    objAddrs.Add(comp + UnityOffsets.Comp_ObjectClass);
            if (objAddrs.Count == 0)
                return 0;
            var objectClasses = ScatterReadPtrs(objAddrs);

            // Stage 4: object class -> klass
            var klassAddrs = new List<ulong>(objectClasses.Length);
            foreach (var oc in objectClasses)
                if (SilkUtils.IsValidVirtualAddress(oc))
                    klassAddrs.Add(oc);
            if (klassAddrs.Count == 0)
                return 0;
            var klasses = ScatterReadPtrs(klassAddrs);

            // Every new klass is recorded even after a hit so later lookups can still find it.
            ulong hit = 0;
            for (int i = 0; i < klasses.Length; i++)
            {
                var klass = klasses[i];
                if (!SilkUtils.IsValidVirtualAddress(klass) || _scanKlasses.ContainsKey(klass))
                    continue;

                _scanKlasses[klass] = klassAddrs[i];
                if (hit == 0 && match(klass, klassAddrs[i]))
                    hit = klassAddrs[i];
            }
            return hit;
        }

        /// <summary>Reads one pointer-sized value per address using chunked scatter reads. Failed reads yield 0.</summary>
        private static ulong[] ScatterReadPtrs(IReadOnlyList<ulong> addrs)
        {
            var results = new ulong[addrs.Count];
            for (int off = 0; off < addrs.Count; off += ScanReadChunk)
            {
                int n = Math.Min(ScanReadChunk, addrs.Count - off);
                var entries = new ScatterReadEntry<ulong>[n];
                var batch = new IScatterEntry[n];
                for (int i = 0; i < n; i++)
                {
                    entries[i] = ScatterReadEntry<ulong>.Get(addrs[off + i], 0);
                    batch[i] = entries[i];
                }
                Memory.ReadScatter(batch, false);
                for (int i = 0; i < n; i++)
                {
                    if (!entries[i].IsFailed)
                        results[off + i] = entries[i].Result;
                    entries[i].Dispose();
                }
            }
            return results;
        }

        /// <summary>
        /// Searches a single GameObject's component array for a component with a matching klass pointer.
        /// Returns the objectClass pointer, or 0.
        /// </summary>
        private static ulong GetComponentByKlassPtr(ulong gameObject, ulong klassPtr)
        {
            if (!Memory.TryReadValue<GameObject>(gameObject, out var go, true))
                return 0;

            ref readonly var compArr = ref go.Components;
            if (!SilkUtils.IsValidVirtualAddress(compArr.ArrayBase) || compArr.Size == 0)
                return 0;

            int count = (int)Math.Min(compArr.Size, 0x400);
            Span<ComponentArray.Entry> entries = count <= 64
                ? stackalloc ComponentArray.Entry[count]
                : new ComponentArray.Entry[count];

            if (!Memory.TryReadBuffer(compArr.ArrayBase, entries, true))
                return 0;

            for (int i = 0; i < count; i++)
            {
                var compPtr = entries[i].Component;
                if (!SilkUtils.IsValidVirtualAddress(compPtr))
                    continue;

                if (!Memory.TryReadPtr(compPtr + UnityOffsets.Comp_ObjectClass, out var objectClass, true)
                    || !SilkUtils.IsValidVirtualAddress(objectClass))
                    continue;

                if (!Memory.TryReadPtr(objectClass, out var klass, true))
                    continue;

                if (klass == klassPtr)
                    return objectClass;
            }
            return 0;
        }

        /// <summary>
        /// Searches a single GameObject's component array for a component whose IL2CPP class name matches.
        /// Returns the objectClass pointer, or 0.
        /// Uses read caching by default — class names are stable within a session and
        /// caching avoids thousands of redundant DMA reads when walking the GOM
        /// (many GameObjects share the same component types like Transform, MeshRenderer, etc.).
        /// </summary>
        private static ulong GetComponentByClassName(ulong gameObject, string className)
        {
            if (!Memory.TryReadValue<GameObject>(gameObject, out var go, true))
                return 0;

            ref readonly var compArr = ref go.Components;
            if (!SilkUtils.IsValidVirtualAddress(compArr.ArrayBase) || compArr.Size == 0)
                return 0;

            int count = (int)Math.Min(compArr.Size, 0x400);
            Span<ComponentArray.Entry> entries = count <= 64
                ? stackalloc ComponentArray.Entry[count]
                : new ComponentArray.Entry[count];

            if (!Memory.TryReadBuffer(compArr.ArrayBase, entries, true))
                return 0;

            for (int i = 0; i < count; i++)
            {
                var compPtr = entries[i].Component;
                if (!SilkUtils.IsValidVirtualAddress(compPtr))
                    continue;

                if (!Memory.TryReadPtr(compPtr + UnityOffsets.Comp_ObjectClass, out var objectClass, true)
                    || !SilkUtils.IsValidVirtualAddress(objectClass))
                    continue;

                var name = Il2CppClass.ReadName(objectClass, useCache: true);
                if (name is not null && name.Equals(className, StringComparison.Ordinal))
                    return objectClass;
            }
            return 0;
        }

        /// <summary>
        /// Given a behaviour/component pointer, navigates to its parent GameObject via
        /// <c>Comp_GameObject</c> (0x58) and then searches that single GameObject's component
        /// array for a component whose IL2CPP class name matches <paramref name="className"/>.
        /// Returns the objectClass pointer of the matching component, or 0.
        /// </summary>
        public static ulong GetComponentFromBehaviour(ulong behaviour, string className)
        {
            if (!SilkUtils.IsValidVirtualAddress(behaviour))
                return 0;

            if (!Memory.TryReadPtr(behaviour + UnityOffsets.Comp_GameObject, out var gameObject, false)
                || !SilkUtils.IsValidVirtualAddress(gameObject))
                return 0;

            return GetComponentByClassName(gameObject, className);
        }

        // ── Generic linked-list walker ───────────────────────────────────────

        /// <summary>
        /// Walks the GOM linked list from <paramref name="start"/> toward <paramref name="end"/>.
        /// For each valid node, invokes <paramref name="visitor"/>. If the visitor returns
        /// a non-zero value, the walk stops and that value is returned.
        /// </summary>
        private static ulong WalkList(
            LinkedListObject start,
            LinkedListObject end,
            bool forward,
            Func<LinkedListObject, ulong> visitor,
            bool useCache = false)
        {
            var current = start;
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < MaxWalkNodes; i++)
            {
                if (sw.ElapsedMilliseconds > MaxWalkMs)
                {
                    Log.WriteLine($"[GOM] WalkList aborted after {i} nodes ({sw.ElapsedMilliseconds} ms, forward={forward}).");
                    break;
                }

                if (!SilkUtils.IsValidVirtualAddress(current.ThisObject))
                    break;

                var hit = visitor(current);
                if (SilkUtils.IsValidVirtualAddress(hit))
                    return hit;

                if (current.ThisObject == end.ThisObject)
                    break;

                var nextLink = forward ? current.NextObjectLink : current.PreviousObjectLink;
                if (!Memory.TryReadValue<LinkedListObject>(nextLink, out current, useCache))
                    break;
            }
            return 0;
        }

        private static bool MatchName(ulong gameObject, string name, StringComparison comparison)
        {
            if (!Memory.TryReadValue<ulong>(gameObject + UnityOffsets.GO_Name, out var namePtr, false))
                return false;
            if (!SilkUtils.IsValidVirtualAddress(namePtr))
                return false;
            return Memory.TryReadString(namePtr, out var goName, 64, false)
                && goName is not null
                && goName.Contains(name, comparison);
        }
    }

    // ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Reads the IL2CPP class name from a Unity object.
    /// Chain: objectClass → [0x0, 0x10] → name C-string
    /// </summary>
    internal static class Il2CppClass
    {
        /// <summary>
        /// Returns the IL2CPP class name for <paramref name="objectClass"/>, or null on failure.
        /// </summary>
        public static string? ReadName(ulong objectClass, int maxLength = 64, bool useCache = false)
        {
            if (!Memory.TryReadPtrChain(objectClass, UnityOffsets.ObjClass_ToNamePtr, out ulong namePtr, useCache))
                return null;
            if (!SilkUtils.IsValidVirtualAddress(namePtr))
                return null;
            return Memory.TryReadString(namePtr, out var name, maxLength, useCache) ? name : null;
        }
    }
}
