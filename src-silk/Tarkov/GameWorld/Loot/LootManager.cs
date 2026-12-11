using System.Buffers;
using System.Collections.Frozen;
using eft_dma_radar.Silk.DMA.ScatterAPI;
using eft_dma_radar.Silk.Tarkov.GameWorld.Player;
using eft_dma_radar.Silk.Tarkov.Unity;
using VmmSharpEx;
using VmmSharpEx.Options;

namespace eft_dma_radar.Silk.Tarkov.GameWorld.Loot
{
    /// <summary>
    /// Reads loose loot from the GameWorld LootList.
    /// Also scans corpses for dogtag identity data and equipment.
    /// </summary>
    internal sealed class LootManager(ulong localGameWorld)
    {
        private readonly ulong _lgw = localGameWorld;
        private volatile IReadOnlyList<LootItem> _loot = [];
        private volatile IReadOnlyList<LootCorpse> _corpses = [];
        private volatile IReadOnlyList<LootContainer> _containers = [];
        private volatile IReadOnlyList<LootAirdrop> _airdrops = [];
        private long _lastRefreshTimestamp;
        private int _consecutiveScatterFailures;
        private static readonly long RefreshIntervalTicks = (long)(Stopwatch.Frequency * 5); // 5 seconds
        private static readonly long FailureBackoffTicks = (long)(Stopwatch.Frequency * 1); // 1 second base backoff

        // Track corpses we've already read dogtags from (by interactiveClass address)
        private readonly HashSet<ulong> _processedCorpses = [];
        private readonly HashSet<ulong> _killfeedPushed = [];
        private readonly Dictionary<ulong, int> _killfeedAttempts = [];

        // interactiveClass → timestamp (Stopwatch ticks) when gear may be re-read
        private readonly Dictionary<ulong, long> _corpseGearNextReadAt = new();
        private const double CorpseGearRefreshSeconds = 30.0;

        // interactiveClass
        private readonly Dictionary<ulong, string> _corpseNicknames = new();

        // Slot names to skip when reading corpse equipment
        private static readonly FrozenSet<string> _skipSlots =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Compass", "ArmBand", "SecuredContainer" }
                .ToFrozenSet(StringComparer.OrdinalIgnoreCase);

        /// <summary>Current loot snapshot (thread-safe read).</summary>
        public IReadOnlyList<LootItem> Loot => _loot;

        /// <summary>Current corpse snapshot (thread-safe read).</summary>
        public IReadOnlyList<LootCorpse> Corpses => _corpses;

        /// <summary>Current static container snapshot (thread-safe read).</summary>
        public IReadOnlyList<LootContainer> Containers => _containers;

        /// <summary>Current airdrop snapshot (thread-safe read).</summary>
        public IReadOnlyList<LootAirdrop> Airdrops => _airdrops;

        /// <summary>
        /// Refreshes loot from memory. Rate-limited to once per <see cref="RefreshInterval"/>.
        /// Call from the registration worker thread.
        /// </summary>
        public void Refresh()
        {
            var now = Stopwatch.GetTimestamp();
            if (now - _lastRefreshTimestamp < RefreshIntervalTicks)
                return;
            _lastRefreshTimestamp = now;

            // Read the LootList pointer array once — shared by all phases.
            // If the read fails (transient pointer update mid-raid), keep stale snapshots
            // rather than blanking the radar — same policy as scatter failures below.
            if (!TryReadLootListPtrs(out var ptrs))
                return;

            // ── Unified scatter pass: identifies loot + corpses + containers in one batched read ──
            // This eliminates hundreds of serial Il2CppClass.ReadName() calls that were
            // previously needed to filter corpses from the LootList.
            List<LootItem> lootResult = [];
            List<LootCorpse> corpseResult = [];
            List<LootContainer> containerResult = [];
            List<LootAirdrop> airdropResult = [];

            bool scatterOk = false;
            try
            {
                ReadLootAndCorpses(ptrs, out lootResult, out corpseResult, out containerResult, out airdropResult);
                lootResult = RetainUnresolvedLoot(ptrs, lootResult);
                corpseResult = RetainUnresolvedCorpses(ptrs, corpseResult);
                scatterOk = true;
            }
            catch (Exception ex)
            {
                Log.WriteRateLimited(AppLogLevel.Warning, "loot_scatter_fail", TimeSpan.FromSeconds(5),
                    $"[LootManager] Unified loot/corpse/container scatter failed: {ex.Message}");
                // Back off instead of hammering immediately. Exponential up to the normal refresh interval,
                // so a transient bad LootList entry doesn't generate scatter spam every tick.
                int fails = Math.Min(++_consecutiveScatterFailures, 6);
                long backoff = Math.Min(FailureBackoffTicks << (fails - 1), RefreshIntervalTicks);
                _lastRefreshTimestamp = now - (RefreshIntervalTicks - backoff);
            }
            finally
            {
                ptrs.Dispose();
            }

            // Only overwrite cached snapshots on a successful read — stale data is better than blank
            if (scatterOk)
            {
                _consecutiveScatterFailures = 0;
                ApplyLootRetrySchedule(now);
                _loot = lootResult;
                _containers = containerResult;
                _airdrops = airdropResult;
            }
            else
            {
                // Keep previous snapshots; skip corpse merge and gear reads for this tick
                return;
            }

            // Carry over previously-read gear/name data to new corpse objects
            var oldCorpses = _corpses;
            if (oldCorpses.Count > 0 && corpseResult.Count > 0)
            {
                // Carry over only the resolved display name — equipment is always re-read fresh
                // so looted/removed items are reflected every refresh cycle.
                Dictionary<ulong, string>? oldNames = null;
                foreach (var oc in oldCorpses)
                {
                    if (oc.Name != "Corpse")
                        (oldNames ??= new(oldCorpses.Count))[oc.InteractiveClass] = oc.Name;
                }

                if (oldNames is not null)
                {
                    foreach (var nc in corpseResult)
                    {
                        if (oldNames.TryGetValue(nc.InteractiveClass, out var name))
                            nc.Name = name;
                    }
                }
            }

            _corpses = corpseResult;

            // Prune per-corpse state for corpses that are no longer in the LootList.
            // Without this, entries grow unbounded across a raid and — worse — IL2CPP can
            // recycle heap addresses, so a NEW corpse at an old address would inherit the
            // "processed" flag and skip dogtag/gear reads.
            PruneCorpseState(corpseResult);

            // Dogtag + equipment reads — now iterate only known corpses (typically 0-5),
            // not the entire LootList (hundreds of items).
            try
            {
                ReadCorpseDogtags();
            }
            catch (Exception ex)
            {
                Log.WriteLine($"[LootManager] Corpse dogtag scan failed: {ex.Message}");
            }

            // Resolve corpse display names from dogtag nicknames + read equipment.
            // Equipment re-reads are throttled per-corpse (every CorpseGearRefreshSeconds)
            // so looted/removed items eventually reflect without drowning the scatter pass.
            var nowTs = Stopwatch.GetTimestamp();
            foreach (var corpse in _corpses)
            {
                if (_corpseNicknames.TryGetValue(corpse.InteractiveClass, out var nickname))
                    corpse.Name = nickname;
                else if (corpse.Name == "Corpse" && CorpseOwnerRegistry.TryGetOwner(corpse.InteractiveClass, out var ownerName))
                    corpse.Name = ownerName;

                if (!_corpseGearNextReadAt.TryGetValue(corpse.InteractiveClass, out var nextAt) || nowTs >= nextAt)
                {
                    ReadCorpseEquipment(corpse);
                    _corpseGearNextReadAt[corpse.InteractiveClass] =
                        nowTs + (long)(Stopwatch.Frequency * CorpseGearRefreshSeconds);
                }
            }
        }

        #region LootList Helper

        // Consecutive refreshes an item may fail to resolve while still present in the LootList
        // before it is dropped (~1 minute at the 5s refresh interval).
        private const int MaxLootResolveMisses = 12;
        private readonly Dictionary<ulong, int> _lootResolveMisses = [];

        // Loot retry policy: while items fail to resolve, refresh again sooner than the normal
        // interval (1s, 2s, 5s, ...) for up to MaxLootRetryAttempts consecutive passes.
        private const int MaxLootRetryAttempts = 20;
        private int _lootRetryAttempts;
        private static int s_lootTransientFailures;

        private static long LootRetryDelayTicks(int completedAttempts) => (long)(Stopwatch.Frequency * completedAttempts switch
        {
            1 => 1,
            2 => 2,
            3 => 5,
            4 => 10,
            _ => 15,
        });

        private void ApplyLootRetrySchedule(long now)
        {
            if (s_lootTransientFailures == 0)
            {
                _lootRetryAttempts = 0;
                return;
            }

            if (_lootRetryAttempts >= MaxLootRetryAttempts)
                return;

            long delay = LootRetryDelayTicks(++_lootRetryAttempts);
            if (delay < RefreshIntervalTicks)
                _lastRefreshTimestamp = now - (RefreshIntervalTicks - delay);
        }

        /// <summary>
        /// Direct re-read of a MongoID field when the batched read returned nothing usable.
        /// String pointer at +0x10, Unity string length must be 24,
        /// and all 24 characters must be hex.
        /// </summary>
        private static bool TryReadBsgIdFallback(ulong mongoIdField, out string bsgId)
        {
            bsgId = string.Empty;
            if (!mongoIdField.IsValidVirtualAddress() ||
                !Memory.TryReadPtr(mongoIdField + 0x10, out var stringPtr, false) ||
                !Memory.TryReadValue<int>(stringPtr + 0x10, out var length, false) || length != 24 ||
                !Memory.TryReadUnityString(stringPtr, out var id, 48, false) || id is null)
                return false;

            int nt = id.IndexOf('\0');
            if (nt >= 0)
                id = id[..nt];
            if (id.Length != 24)
                return false;
            foreach (var ch in id)
            {
                if (!Uri.IsHexDigit(ch))
                    return false;
            }

            bsgId = id;
            return true;
        }

        private readonly Dictionary<ulong, int> _corpseResolveMisses = [];

        /// <summary>
        /// Corpses that resolved previously but fail this pass (transient scatter/transform failure) are
        /// carried over while the game still lists them, so they don't flicker off the map.
        /// </summary>
        private List<LootCorpse> RetainUnresolvedCorpses(MemList<ulong> ptrs, List<LootCorpse> fresh)
        {
            var previous = _corpses;
            if (previous.Count == 0)
            {
                _corpseResolveMisses.Clear();
                return fresh;
            }

            var resolved = new HashSet<ulong>(fresh.Count);
            foreach (var f in fresh)
                resolved.Add(f.InteractiveClass);

            HashSet<ulong>? listed = null;
            var misses = new Dictionary<ulong, int>();
            foreach (var old in previous)
            {
                var key = old.InteractiveClass;
                if (key == 0 || resolved.Contains(key))
                    continue;

                if (listed is null)
                {
                    listed = new HashSet<ulong>(ptrs.Count);
                    for (int i = 0; i < ptrs.Count; i++)
                        listed.Add(ptrs[i]);
                }
                if (!listed.Contains(key))
                    continue; // gone from the LootList

                _corpseResolveMisses.TryGetValue(key, out var missCount);
                if (++missCount > MaxLootResolveMisses)
                    continue;

                misses[key] = missCount;
                fresh.Add(old);
            }

            _corpseResolveMisses.Clear();
            foreach (var kv in misses)
                _corpseResolveMisses[kv.Key] = kv.Value;

            return fresh;
        }

        /// <summary>
        /// A single transient DMA/scatter failure used to make a still-present item vanish until the next
        /// refresh. Items that resolved previously but fail this pass are carried over as long as the game
        /// still lists them, up to <see cref="MaxLootResolveMisses"/> consecutive misses.
        /// </summary>
        private List<LootItem> RetainUnresolvedLoot(MemList<ulong> ptrs, List<LootItem> fresh)
        {
            var previous = _loot;
            if (previous.Count == 0)
            {
                _lootResolveMisses.Clear();
                return fresh;
            }

            var resolved = new HashSet<ulong>(fresh.Count);
            foreach (var f in fresh)
                resolved.Add(f.InteractiveClass);

            HashSet<ulong>? listed = null;
            var misses = new Dictionary<ulong, int>();
            int retained = 0;
            foreach (var old in previous)
            {
                var key = old.InteractiveClass;
                if (key == 0 || resolved.Contains(key))
                    continue;

                if (listed is null)
                {
                    listed = new HashSet<ulong>(ptrs.Count);
                    for (int i = 0; i < ptrs.Count; i++)
                        listed.Add(ptrs[i]);
                }
                if (!listed.Contains(key))
                    continue; // gone from the LootList (picked up)

                _lootResolveMisses.TryGetValue(key, out var missCount);
                if (++missCount > MaxLootResolveMisses)
                    continue;

                misses[key] = missCount;
                fresh.Add(old);
                retained++;
            }

            _lootResolveMisses.Clear();
            foreach (var kv in misses)
                _lootResolveMisses[kv.Key] = kv.Value;

            if (retained > 0)
                Log.WriteRateLimited(AppLogLevel.Debug, "loot_retained", TimeSpan.FromSeconds(10),
                    $"[LootManager] Retained {retained} previously resolved item(s) that failed to resolve this pass.");

            return fresh;
        }

        /// <summary>
        /// Removes cached per-corpse state for corpses no longer present in the LootList.
        /// Prevents unbounded growth across a raid and — critically — prevents IL2CPP
        /// heap-address recycling from carrying stale "processed" flags onto a newly
        /// spawned corpse, which would otherwise skip dogtag reads and never resolve a name.
        /// </summary>
        private void PruneCorpseState(IReadOnlyList<LootCorpse> currentCorpses)
        {
            if (_processedCorpses.Count == 0
                && _killfeedPushed.Count == 0
                && _killfeedAttempts.Count == 0
                && _corpseGearNextReadAt.Count == 0
                && _corpseNicknames.Count == 0)
                return;

            var alive = new HashSet<ulong>(currentCorpses.Count);
            foreach (var c in currentCorpses)
                alive.Add(c.InteractiveClass);

            _processedCorpses.RemoveWhere(k => !alive.Contains(k));
            _killfeedPushed.RemoveWhere(k => !alive.Contains(k));

            if (_killfeedAttempts.Count > 0)
            {
                List<ulong>? stale = null;
                foreach (var kv in _killfeedAttempts)
                    if (!alive.Contains(kv.Key))
                        (stale ??= new()).Add(kv.Key);
                if (stale is not null)
                    foreach (var k in stale)
                        _killfeedAttempts.Remove(k);
            }

            if (_corpseGearNextReadAt.Count > 0)
            {
                List<ulong>? stale = null;
                foreach (var kv in _corpseGearNextReadAt)
                    if (!alive.Contains(kv.Key))
                        (stale ??= new()).Add(kv.Key);
                if (stale is not null)
                    foreach (var k in stale)
                        _corpseGearNextReadAt.Remove(k);
            }

            if (_corpseNicknames.Count > 0)
            {
                List<ulong>? stale = null;
                foreach (var kv in _corpseNicknames)
                    if (!alive.Contains(kv.Key))
                        (stale ??= new()).Add(kv.Key);
                if (stale is not null)
                    foreach (var k in stale)
                        _corpseNicknames.Remove(k);
            }
        }

        /// <summary>
        /// Reads the LootList pointer array once, shared by loot, corpse, and dogtag phases.
        /// </summary>
        private bool TryReadLootListPtrs(out MemList<ulong> list)
        {
            list = null!;

            if (!Memory.TryReadPtr(_lgw + Offsets.ClientLocalGameWorld.LootList, out var lootListAddr))
                return false;

            try
            {
                list = MemList<ulong>.Get(lootListAddr, false);
            }
            catch
            {
                return false;
            }

            return list.Count > 0;
        }

        #endregion

        /// <summary>
        /// Unified scatter pass — reads ALL LootList entries in one batched operation,
        /// routing items to loot or corpse lists based on class name (resolved in round 3).
        /// <para>
        /// <b>Two-phase design:</b>
        /// <list type="number">
        ///   <item><b>Phase 1</b> — 6-round ScatterReadMap resolves pointer chains and collects
        ///     <c>transformInternal</c> + <c>mongoId</c> for each item into pending lists.</item>
        ///   <item><b>Phase 2</b> — batched VmmScatter reads resolve all transform positions
        ///     and BSG ID strings in ~3 DMA round-trips instead of serial reads per item.</item>
        /// </list>
        /// </para>
        /// </summary>
        private static void ReadLootAndCorpses(MemList<ulong> ptrs, out List<LootItem> lootResult, out List<LootCorpse> corpseResult, out List<LootContainer> containerResult, out List<LootAirdrop> airdropResult)
        {
            lootResult = [];
            corpseResult = [];
            containerResult = [];
            airdropResult = [];

            // Pending items collected during Phase 1 scatter callbacks
            var pendingLoot = new List<PendingLoot>(ptrs.Count);
            var pendingCorpses = new List<PendingCorpse>();
            var pendingContainers = new List<PendingContainer>();
            var pendingAirdrops = new List<PendingAirdrop>();

            // ── Phase 1: 6-round scatter to resolve pointer chains ──────────────
            using (var map = ScatterReadMap.Get())
            {
                var round1 = map.AddRound();
                var round2 = map.AddRound();
                var round3 = map.AddRound();
                var round4 = map.AddRound();
                var round5 = map.AddRound();
                var round6 = map.AddRound();

                for (int ix = 0; ix < ptrs.Count; ix++)
                {
                    var i = ix;
                    var lootBase = ptrs[i];
                    if (!Utils.IsValidVirtualAddress(lootBase))
                        continue;

                    // ROUND 1: MonoBehaviour (LootItemPositionClass + 0x10) + class name chain start
                    round1[i].AddEntry<MemPointer>(0, lootBase + 0x10);
                    round1[i].AddEntry<MemPointer>(1, lootBase);

                    round1[i].Callbacks += x1 =>
                    {
                        if (!x1.TryGetResult<MemPointer>(0, out var monoBehaviour) ||
                            !x1.TryGetResult<MemPointer>(1, out var c1))
                            return;

                        // ROUND 2: InteractiveClass, GameObject, class name ptr
                        round2[i].AddEntry<MemPointer>(3, monoBehaviour + UnityOffsets.Comp_GameObject);
                        round2[i].AddEntry<MemPointer>(4, c1 + 0x10);

                        round2[i].Callbacks += x2 =>
                        {
                            ulong interactiveClass = lootBase;
                            if (!x2.TryGetResult<MemPointer>(3, out var gameObject) ||
                                !x2.TryGetResult<MemPointer>(4, out var classNamePtr))
                                return;

                            // ROUND 3: Components array, class name string, GameObject name pointer
                            round3[i].AddEntry<MemPointer>(5, gameObject + UnityOffsets.GO_Components);
                            round3[i].AddEntry<UTF8String>(6, classNamePtr, 64);
                            round3[i].AddEntry<MemPointer>(15, gameObject + UnityOffsets.GO_Name);

                            round3[i].Callbacks += x3 =>
                            {
                                if (!x3.TryGetResult<MemPointer>(5, out var components) ||
                                    !x3.TryGetResult<UTF8String>(6, out var classNameRaw))
                                    return;

                                string? className = classNameRaw;
                                if (string.IsNullOrEmpty(className))
                                    return;

                                if (className.Equals("ObservedLootItem", StringComparison.OrdinalIgnoreCase))
                                    CollectLootItem(round4, round5, round6, i, interactiveClass, components, pendingLoot);
                                else if (className.Contains("Corpse", StringComparison.OrdinalIgnoreCase))
                                    CollectCorpseItem(round4, round5, round6, i, interactiveClass, components, pendingCorpses);
                                else if (className.Equals("LootableContainer", StringComparison.OrdinalIgnoreCase))
                                {
                                    // Read objectName to distinguish airdrops ("loot_collider") from normal containers
                                    x3.TryGetResult<MemPointer>(15, out var goNamePtr);
                                    CollectContainerItem(round4, round5, round6, i, interactiveClass, components, goNamePtr, pendingContainers, pendingAirdrops);
                                }
                            };
                        };
                    };
                }

                try
                {
                    map.Execute();
                }
                catch (Exception ex)
                {
                    // Phase 1 resolves the pointer chains; if it fails the pending lists are
                    // typically incomplete. Log and fall through so any partially-collected
                    // items can still be resolved in Phase 2 — better than blanking the radar.
                    Log.WriteRateLimited(AppLogLevel.Warning, "loot_phase1_fail", TimeSpan.FromSeconds(5),
                        $"[LootManager] Phase1 scatter failed: {ex.Message}");
                }
                }

                Log.WriteRateLimited(AppLogLevel.Info, "loot_phase1", TimeSpan.FromSeconds(10),
                    $"[LootManager] Phase1: list={ptrs.Count} loot={pendingLoot.Count} corpses={pendingCorpses.Count} containers={pendingContainers.Count} airdrops={pendingAirdrops.Count}");

                // ── Phase 2: Batched transform + BSG ID resolution ──────────────────
            // Each category is resolved independently; a transient scatter failure in one
            // category must NOT blank the others. Exceptions from any single Resolve* call
            // are swallowed so partial snapshots can still be returned to the caller.
            try { lootResult = ResolveLootBatched(pendingLoot); }
            catch (Exception ex)
            {
                Log.WriteRateLimited(AppLogLevel.Warning, "loot_resolve_phase_fail", TimeSpan.FromSeconds(5),
                    $"[LootManager] Loot resolve phase failed: {ex.Message}");
            }
            try { corpseResult = ResolveCorpsesBatched(pendingCorpses); }
            catch (Exception ex)
            {
                Log.WriteRateLimited(AppLogLevel.Warning, "corpse_resolve_phase_fail", TimeSpan.FromSeconds(5),
                    $"[LootManager] Corpse resolve phase failed: {ex.Message}\n{ex.StackTrace}");
            }
            try { containerResult = ResolveContainersBatched(pendingContainers); }
            catch (Exception ex)
            {
                Log.WriteRateLimited(AppLogLevel.Warning, "container_resolve_phase_fail", TimeSpan.FromSeconds(5),
                    $"[LootManager] Container resolve phase failed: {ex.Message}");
            }
            try { airdropResult = ResolveAirdropsBatched(pendingAirdrops); }
            catch (Exception ex)
            {
                Log.WriteRateLimited(AppLogLevel.Warning, "airdrop_resolve_phase_fail", TimeSpan.FromSeconds(5),
                    $"[LootManager] Airdrop resolve phase failed: {ex.Message}");
            }

            Log.WriteRateLimited(AppLogLevel.Info, "loot_phase2", TimeSpan.FromSeconds(10),
                $"[LootManager] Phase2: loot={lootResult.Count}/{pendingLoot.Count} corpses={corpseResult.Count}/{pendingCorpses.Count} containers={containerResult.Count}/{pendingContainers.Count} airdrops={airdropResult.Count}/{pendingAirdrops.Count}");
        }

        #region Phase 1 — Scatter Callbacks (collect pending items, no serial reads)

        /// <summary>
        /// Intermediate loot data collected during Phase 1 scatter — no serial DMA reads here.
        /// </summary>
        private readonly record struct PendingLoot(
            ulong InteractiveClass,
            ulong TransformInternal,
            ulong BsgIdStringAddr,
            ulong TemplateAddr,
            bool IsQuestItem,
            ulong ShortNameUnityString);

        /// <summary>
        /// Intermediate corpse data collected during Phase 1 scatter — no serial DMA reads here.
        /// </summary>
        private readonly record struct PendingCorpse(ulong InteractiveClass, ulong TransformInternal);

        /// <summary>
        /// Intermediate container data collected during Phase 1 scatter — no serial DMA reads here.
        /// Stores transform + template address (MongoID resolved in Phase 2) + opened state.
        /// </summary>
        private readonly record struct PendingContainer(ulong TransformInternal, ulong TemplateAddr, bool Searched);

        /// <summary>
        /// Intermediate airdrop data collected during Phase 1 scatter — transform only.
        /// </summary>
        private readonly record struct PendingAirdrop(ulong TransformInternal);

        /// <summary>
        /// Scatter callback for loose loot — resolves transform + BSG ID pointers (rounds 4-6),
        /// then adds to pending list. No serial reads.
        /// </summary>
        private static void CollectLootItem(
            ScatterReadRound round4, ScatterReadRound round5, ScatterReadRound round6,
            int i, ulong interactiveClass, ulong components, List<PendingLoot> pending)
        {
            round4[i].AddEntry<MemPointer>(7, components + 0x08);
            round4[i].AddEntry<MemPointer>(8, interactiveClass + Offsets.InteractiveLootItem.Item);

            round4[i].Callbacks += x4 =>
            {
                // A transiently empty scatter result must not drop the item: fall back to a direct
                // re-read (loot transform fallback) before giving up.
                ulong t1 = x4.TryGetResult<MemPointer>(7, out var t1Scatter) ? t1Scatter : 0;
                if (!t1.IsValidVirtualAddress() && !Memory.TryReadPtr(components + 0x08, out t1, false))
                    return;

                ulong item = x4.TryGetResult<MemPointer>(8, out var itemScatter) ? itemScatter : 0;
                if (!item.IsValidVirtualAddress() && !Memory.TryReadPtr(interactiveClass + Offsets.InteractiveLootItem.Item, out item, false))
                    return;

                round5[i].AddEntry<MemPointer>(10, item + Offsets.LootItem.Template);

                round5[i].Callbacks += x5 =>
                {
                    ulong template = x5.TryGetResult<MemPointer>(10, out var templateScatter) ? templateScatter : 0;
                    if (!template.IsValidVirtualAddress() && !Memory.TryReadPtr(item + Offsets.LootItem.Template, out template, false))
                        return;

                    round6[i].AddEntry<Types.MongoID>(12, template + Offsets.ItemTemplate._id);
                    round6[i].AddEntry<bool>(17, template + Offsets.ItemTemplate.QuestItem);
                    round6[i].AddEntry<MemPointer>(18, template + Offsets.ItemTemplate.ShortName);

                    round6[i].Callbacks += x6 =>
                    {
                        // The id string pointer may be missing here; Phase 2 re-reads it directly from TemplateAddr.
                        ulong stringId = x6.TryGetResult<Types.MongoID>(12, out var mongoId) ? mongoId.StringID : 0;

                        x6.TryGetResult<bool>(17, out var isQuestItem);
                        x6.TryGetResult<MemPointer>(18, out var shortNamePtr);

                        pending.Add(new PendingLoot(interactiveClass, t1, stringId, template, isQuestItem, shortNamePtr));
                    };
                };
            };
        }

        /// <summary>
        /// Scatter callback for corpse items — resolves transform pointer (rounds 4-6),
        /// then adds to pending list. No serial reads.
        /// </summary>
        private static void CollectCorpseItem(
            ScatterReadRound round4, ScatterReadRound round5, ScatterReadRound round6,
            int i, ulong interactiveClass, ulong components, List<PendingCorpse> pending)
        {
            round4[i].AddEntry<MemPointer>(7, components + 0x08);

            round4[i].Callbacks += x4 =>
            {
                // A transiently empty scatter result must not drop the corpse: fall back to a direct re-read.
                ulong t1 = x4.TryGetResult<MemPointer>(7, out var t1Scatter) ? t1Scatter : 0;
                if (!t1.IsValidVirtualAddress() && !Memory.TryReadPtr(components + 0x08, out t1, false))
                    return;

                if (!t1.IsValidVirtualAddress())
                    return;

                pending.Add(new PendingCorpse(interactiveClass, t1));
            };
        }

        /// <summary>
        /// Scatter callback for static containers — resolves transform + BSG ID pointers (rounds 4-6),
        /// plus InteractingPlayer for opened state. Routes airdrops to a separate pending list.
        /// </summary>
        private static void CollectContainerItem(
            ScatterReadRound round4, ScatterReadRound round5, ScatterReadRound round6,
            int i, ulong interactiveClass, ulong components, ulong goNamePtr,
            List<PendingContainer> pending, List<PendingAirdrop> pendingAirdrops)
        {
            // Round 4: transform chain start + ItemOwner + InteractingPlayer + objectName string
            round4[i].AddEntry<MemPointer>(7, components + 0x08);
            round4[i].AddEntry<MemPointer>(8, interactiveClass + Offsets.LootableContainer.ItemOwner);
            round4[i].AddEntry<ulong>(13, interactiveClass + Offsets.LootableContainer.InteractingPlayer);
            if (goNamePtr.IsValidVirtualAddress())
                round4[i].AddEntry<UTF8String>(16, goNamePtr, 64);

            round4[i].Callbacks += x4 =>
            {
                if (!x4.TryGetResult<MemPointer>(7, out var t1))
                    return;

                // Check if this is an airdrop by objectName
                if (x4.TryGetResult<UTF8String>(16, out var objectNameRaw))
                {
                    string? objectName = objectNameRaw;
                    if (!string.IsNullOrEmpty(objectName) &&
                        objectName.Equals("loot_collider", StringComparison.OrdinalIgnoreCase))
                    {
                        // Airdrop — only need transform chain, skip BSG ID resolution
                        round5[i].AddEntry<MemPointer>(9, t1 + UnityOffsets.Comp_ObjectClass);

                        round5[i].Callbacks += x5 =>
                        {
                            if (!x5.TryGetResult<MemPointer>(9, out var t2))
                                return;

                            round6[i].AddEntry<MemPointer>(11, t1 + UnityOffsets.Comp_ObjectClass);

                            round6[i].Callbacks += x6 =>
                            {
                                var transformInternal = t1;
                                if (!((ulong)transformInternal).IsValidVirtualAddress())
                                    return;

                                pendingAirdrops.Add(new PendingAirdrop(transformInternal));
                            };
                        };
                        return;
                    }
                }

                // Normal container path
                if (!x4.TryGetResult<MemPointer>(8, out var itemOwner))
                    return;

                x4.TryGetResult<ulong>(13, out var interactingPlayer);
                bool searched = interactingPlayer != 0;

                // Round 5: transform chain + RootItem from ItemOwner
                round5[i].AddEntry<MemPointer>(9, t1 + UnityOffsets.Comp_ObjectClass);
                round5[i].AddEntry<MemPointer>(10, itemOwner + Offsets.LootableContainerItemOwner.RootItem);

                round5[i].Callbacks += x5 =>
                {
                    if (!x5.TryGetResult<MemPointer>(9, out var t2) ||
                        !x5.TryGetResult<MemPointer>(10, out var rootItem))
                        return;

                    // Round 6: transformInternal + Template from RootItem
                    round6[i].AddEntry<MemPointer>(11, t1 + UnityOffsets.Comp_ObjectClass);
                    round6[i].AddEntry<MemPointer>(14, rootItem + Offsets.LootItem.Template);

                    round6[i].Callbacks += x6 =>
                    {
                        var transformInternal = t1;
                        if (!x6.TryGetResult<MemPointer>(14, out var template))
                            return;

                        if (!((ulong)template).IsValidVirtualAddress())
                            return;

                        if (!((ulong)transformInternal).IsValidVirtualAddress())
                            return;

                        pending.Add(new PendingContainer(transformInternal, (ulong)template, searched));
                    };
                };
            };
        }

        #endregion

        #region Phase 2 — Batched Transform + BSG ID Resolution

        /// <summary>
        /// Resolves all pending loot items in batched DMA operations:
        /// <list type="number">
        ///   <item>Batch 1: Read hierarchy + index + BSG ID strings for all items</item>
        ///   <item>Batch 2: Read verticesPtr + indicesPtr from hierarchies</item>
        ///   <item>Batch 3: Read vertices + indices arrays for all valid items</item>
        ///   <item>Compute positions locally (pure math, no DMA)</item>
        /// </list>
        /// </summary>
        private static bool ReadHierarchy(VmmSharpEx.Scatter.VmmScatter s, ulong vertsAddr, ulong idxAddr, Span<TrsX> vertices, Span<int> parents)
        {
            if (s.ReadSpan<TrsX>(vertsAddr, vertices) && s.ReadSpan<int>(idxAddr, parents))
                return true;

            var v = Memory.ReadArray<TrsX>(vertsAddr, vertices.Length, false);
            var ix = Memory.ReadArray<int>(idxAddr, parents.Length, false);
            if (v is null || ix is null || v.Length < vertices.Length || ix.Length < parents.Length)
                return false;

            v.AsSpan(0, vertices.Length).CopyTo(vertices);
            ix.AsSpan(0, parents.Length).CopyTo(parents);
            return true;
        }

        private static List<LootItem> ResolveLootBatched(List<PendingLoot> pending)
        {
            s_lootTransientFailures = 0;
            if (pending.Count == 0)
                return [];

            int transientFailures = 0;
            var result = new List<LootItem>(pending.Count);

            // Arrays to hold intermediate state across batches
            var hierarchies = new ulong[pending.Count];
            var indices = new int[pending.Count];
            var bsgIds = new string?[pending.Count];
            var shortNames = new string?[pending.Count];
            var verticesPtrs = new ulong[pending.Count];
            var indicesPtrs = new ulong[pending.Count];

            // ── Batch 1: hierarchy + index + BSG ID strings ─────────────────────
            using (var s1 = Memory.GetScatter(VmmFlags.NOCACHE))
            {
                for (int i = 0; i < pending.Count; i++)
                {
                    var ti = pending[i].TransformInternal;
                    if (!((ulong)ti).IsValidVirtualAddress())
                        continue;
                    s1.PrepareReadValue<ulong>(ti + UnityOffsets.TransformAccess.HierarchyOffset);
                    s1.PrepareReadValue<int>(ti + UnityOffsets.TransformAccess.IndexOffset);
                    // Unity string: length at +0x10 (int), chars at +0x14 (UTF-16)
                    if (pending[i].BsgIdStringAddr.IsValidVirtualAddress())
                        s1.PrepareRead(pending[i].BsgIdStringAddr + 0x14, 128);

                    // Quest items rarely exist in the market database — read ShortName
                    // so we can synthesize a display name for them.
                    if (pending[i].IsQuestItem && pending[i].ShortNameUnityString.IsValidVirtualAddress())
                        s1.PrepareRead(pending[i].ShortNameUnityString + 0x14, 128);
                }
                s1.Execute();

                for (int i = 0; i < pending.Count; i++)
                {
                    var ti = pending[i].TransformInternal;
                    s1.ReadValue<ulong>(ti + UnityOffsets.TransformAccess.HierarchyOffset, out hierarchies[i]);
                    s1.ReadValue<int>(ti + UnityOffsets.TransformAccess.IndexOffset, out indices[i]);
                    if (pending[i].BsgIdStringAddr.IsValidVirtualAddress())
                        bsgIds[i] = s1.ReadString(pending[i].BsgIdStringAddr + 0x14, 128, Encoding.Unicode);
                    if (pending[i].IsQuestItem && pending[i].ShortNameUnityString.IsValidVirtualAddress())
                        shortNames[i] = s1.ReadString(pending[i].ShortNameUnityString + 0x14, 128, Encoding.Unicode);
                }
            }

            // ── Batch 2: verticesPtr + indicesPtr from hierarchies ──────────────
            using (var s2 = Memory.GetScatter(VmmFlags.NOCACHE))
            {
                for (int i = 0; i < pending.Count; i++)
                {
                    if (!hierarchies[i].IsValidVirtualAddress() || indices[i] < 0 || indices[i] > 150_000)
                        continue;
                    s2.PrepareReadValue<ulong>(hierarchies[i] + UnityOffsets.TransformHierarchy.VerticesOffset);
                    s2.PrepareReadValue<ulong>(hierarchies[i] + UnityOffsets.TransformHierarchy.IndicesOffset);
                }
                s2.Execute();

                for (int i = 0; i < pending.Count; i++)
                {
                    if (!hierarchies[i].IsValidVirtualAddress() || indices[i] < 0 || indices[i] > 150_000)
                        continue;
                    s2.ReadValue<ulong>(hierarchies[i] + UnityOffsets.TransformHierarchy.VerticesOffset, out verticesPtrs[i]);
                    s2.ReadValue<ulong>(hierarchies[i] + UnityOffsets.TransformHierarchy.IndicesOffset, out indicesPtrs[i]);
                }
            }

            // ── Batch 3: vertices + indices arrays ──────────────────────────────
            using (var s3 = Memory.GetScatter(VmmFlags.NOCACHE))
            {
                for (int i = 0; i < pending.Count; i++)
                {
                    if (!verticesPtrs[i].IsValidVirtualAddress() || !indicesPtrs[i].IsValidVirtualAddress())
                        continue;
                    int vertCount = indices[i] + 1;
                    s3.PrepareReadArray<TrsX>(verticesPtrs[i], vertCount);
                    s3.PrepareReadArray<int>(indicesPtrs[i], vertCount);
                }
                s3.Execute();

                // Compute positions and create LootItems
                for (int i = 0; i < pending.Count; i++)
                {
                    try
                    {
                        // Validate BSG ID
                        var rawId = bsgIds[i];

                        // Trim null terminator if present
                        string bsgId = string.Empty;
                        if (!string.IsNullOrEmpty(rawId))
                        {
                            int nt = rawId.IndexOf('\0');
                            bsgId = nt >= 0 ? rawId[..nt] : rawId;
                        }

                        // Scatter id read came back empty: retry directly (loot id fallback).
                        if (bsgId.Length == 0 && !TryReadBsgIdFallback(pending[i].TemplateAddr + Offsets.ItemTemplate._id, out bsgId))
                        {
                            transientFailures++;
                            continue;
                        }

                        bool isQuestItem = pending[i].IsQuestItem;
                        bool isPickedUp = false;

                        TarkovMarketItem? marketItem;
                        if (!EftDataManager.AllItems.TryGetValue(bsgId, out marketItem))
                        {
                            if (!isQuestItem)
                                continue;

                            // Quest items are typically absent from the market DB. Synthesize a
                            // minimal TarkovMarketItem from the short name we already scattered.
                            var rawShort = shortNames[i];
                            string shortName = "Quest Item";
                            if (!string.IsNullOrEmpty(rawShort))
                            {
                                int snt = rawShort.IndexOf('\0');
                                var s = snt >= 0 ? rawShort[..snt] : rawShort;
                                if (s.Length > 0) shortName = s;
                            }
                            marketItem = new TarkovMarketItem
                            {
                                BsgId = bsgId,
                                Name = shortName,
                                ShortName = $"Q_{shortName}",
                            };
                        }

                        if (!verticesPtrs[i].IsValidVirtualAddress() || !indicesPtrs[i].IsValidVirtualAddress())
                        {
                            transientFailures++;
                            continue;
                        }

                        int vertCount = indices[i] + 1;
                        var rentedV = ArrayPool<TrsX>.Shared.Rent(vertCount);
                        var rentedI = ArrayPool<int>.Shared.Rent(vertCount);
                        try
                        {
                            var vertices = rentedV.AsSpan(0, vertCount);
                            var parentIndices = rentedI.AsSpan(0, vertCount);
                            if (!ReadHierarchy(s3, verticesPtrs[i], indicesPtrs[i], vertices, parentIndices))
                            {
                                transientFailures++;
                                continue;
                            }

                            var pos = ComputeTransformPosition(vertices, parentIndices, indices[i]);
                            if (pos == Vector3.Zero)
                            {
                                transientFailures++;
                                continue;
                            }

                            var item = new LootItem(marketItem, pos) { IsQuestItem = isQuestItem, IsPickedUp = isPickedUp, InteractiveClass = pending[i].InteractiveClass };
                            item.RefreshImportance();
                            result.Add(item);
                        }
                        finally
                        {
                            ArrayPool<TrsX>.Shared.Return(rentedV);
                            ArrayPool<int>.Shared.Return(rentedI);
                        }
                    }
                    catch (Exception ex)
                    {
                        transientFailures++;
                        Log.WriteRateLimited(AppLogLevel.Debug, "loot_resolve_fail", TimeSpan.FromSeconds(10),
                            $"[LootManager] Loot resolve failed: {ex.Message}");
                    }
                }
            }

            s_lootTransientFailures = transientFailures;
            return result;
        }

        /// <summary>
        /// Resolves all pending corpse items in batched DMA operations (same 3-batch pattern as loot).
        /// </summary>
        private static List<LootCorpse> ResolveCorpsesBatched(List<PendingCorpse> pending)
        {
            if (pending.Count == 0)
                return [];

            var result = new List<LootCorpse>(pending.Count);
            var hierarchies = new ulong[pending.Count];
            var indices = new int[pending.Count];
            var verticesPtrs = new ulong[pending.Count];
            var indicesPtrs = new ulong[pending.Count];

            // ── Batch 1: hierarchy + index ──────────────────────────────────────
            using (var s1 = Memory.GetScatter(VmmFlags.NOCACHE))
            {
                for (int i = 0; i < pending.Count; i++)
                {
                    var ti = pending[i].TransformInternal;
                    if (!((ulong)ti).IsValidVirtualAddress())
                        continue;
                    s1.PrepareReadValue<ulong>(ti + UnityOffsets.TransformAccess.HierarchyOffset);
                    s1.PrepareReadValue<int>(ti + UnityOffsets.TransformAccess.IndexOffset);
                }
                s1.Execute();

                for (int i = 0; i < pending.Count; i++)
                {
                    var ti = pending[i].TransformInternal;
                    s1.ReadValue<ulong>(ti + UnityOffsets.TransformAccess.HierarchyOffset, out hierarchies[i]);
                    s1.ReadValue<int>(ti + UnityOffsets.TransformAccess.IndexOffset, out indices[i]);
                }
            }

            // ── Batch 2: verticesPtr + indicesPtr ───────────────────────────────
            using (var s2 = Memory.GetScatter(VmmFlags.NOCACHE))
            {
                for (int i = 0; i < pending.Count; i++)
                {
                    if (!hierarchies[i].IsValidVirtualAddress() || indices[i] < 0 || indices[i] > 150_000)
                        continue;
                    s2.PrepareReadValue<ulong>(hierarchies[i] + UnityOffsets.TransformHierarchy.VerticesOffset);
                    s2.PrepareReadValue<ulong>(hierarchies[i] + UnityOffsets.TransformHierarchy.IndicesOffset);
                }
                s2.Execute();

                for (int i = 0; i < pending.Count; i++)
                {
                    if (!hierarchies[i].IsValidVirtualAddress() || indices[i] < 0 || indices[i] > 150_000)
                        continue;
                    s2.ReadValue<ulong>(hierarchies[i] + UnityOffsets.TransformHierarchy.VerticesOffset, out verticesPtrs[i]);
                    s2.ReadValue<ulong>(hierarchies[i] + UnityOffsets.TransformHierarchy.IndicesOffset, out indicesPtrs[i]);
                }
            }

            // ── Batch 3: vertices + indices arrays ──────────────────────────────
            using (var s3 = Memory.GetScatter(VmmFlags.NOCACHE))
            {
                for (int i = 0; i < pending.Count; i++)
                {
                    if (!verticesPtrs[i].IsValidVirtualAddress() || !indicesPtrs[i].IsValidVirtualAddress())
                        continue;
                    int vertCount = indices[i] + 1;
                    s3.PrepareReadArray<TrsX>(verticesPtrs[i], vertCount);
                    s3.PrepareReadArray<int>(indicesPtrs[i], vertCount);
                }
                s3.Execute();

                for (int i = 0; i < pending.Count; i++)
                {
                    try
                    {
                        if (!verticesPtrs[i].IsValidVirtualAddress() || !indicesPtrs[i].IsValidVirtualAddress())
                            continue;

                        int vertCount = indices[i] + 1;
                        var rentedV = ArrayPool<TrsX>.Shared.Rent(vertCount);
                        var rentedI = ArrayPool<int>.Shared.Rent(vertCount);
                        try
                        {
                            var vertices = rentedV.AsSpan(0, vertCount);
                            var parentIndices = rentedI.AsSpan(0, vertCount);
                            if (!ReadHierarchy(s3, verticesPtrs[i], indicesPtrs[i], vertices, parentIndices))
                                continue;

                            var pos = ComputeTransformPosition(vertices, parentIndices, indices[i]);
                            if (pos == Vector3.Zero)
                                continue;

                            result.Add(new LootCorpse(pending[i].InteractiveClass, pos));
                        }
                        finally
                        {
                            ArrayPool<TrsX>.Shared.Return(rentedV);
                            ArrayPool<int>.Shared.Return(rentedI);
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.WriteRateLimited(AppLogLevel.Debug, "corpse_resolve_fail", TimeSpan.FromSeconds(10),
                            $"[LootManager] Corpse resolve failed: {ex.Message}");
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// Pure math — computes world position from pre-read vertices + indices.
        /// No DMA reads. Shared by loot and corpse resolution.
        /// </summary>
        private static Vector3 ComputeTransformPosition(ReadOnlySpan<TrsX> vertices, ReadOnlySpan<int> parentIndices, int index)
        {
            var pos = TrsX.ComputeWorldPosition(vertices, parentIndices, index);

            if (!float.IsFinite(pos.X) || !float.IsFinite(pos.Y) || !float.IsFinite(pos.Z))
                return Vector3.Zero;

            if (pos.LengthSquared() < 16f)
                return Vector3.Zero;

            return pos;
        }

        /// <summary>
        /// Resolves all pending airdrop items in batched DMA operations.
        /// Uses the standard 3-batch transform pattern (same as corpses — position only, no BSG ID).
        /// </summary>
        private static List<LootAirdrop> ResolveAirdropsBatched(List<PendingAirdrop> pending)
        {
            if (pending.Count == 0)
                return [];

            var result = new List<LootAirdrop>(pending.Count);
            var hierarchies = new ulong[pending.Count];
            var indices = new int[pending.Count];
            var verticesPtrs = new ulong[pending.Count];
            var indicesPtrs = new ulong[pending.Count];

            using (var s1 = Memory.GetScatter(VmmFlags.NOCACHE))
            {
                for (int i = 0; i < pending.Count; i++)
                {
                    var ti = pending[i].TransformInternal;
                    if (!((ulong)ti).IsValidVirtualAddress())
                        continue;
                    s1.PrepareReadValue<ulong>(ti + UnityOffsets.TransformAccess.HierarchyOffset);
                    s1.PrepareReadValue<int>(ti + UnityOffsets.TransformAccess.IndexOffset);
                }
                s1.Execute();

                for (int i = 0; i < pending.Count; i++)
                {
                    var ti = pending[i].TransformInternal;
                    s1.ReadValue<ulong>(ti + UnityOffsets.TransformAccess.HierarchyOffset, out hierarchies[i]);
                    s1.ReadValue<int>(ti + UnityOffsets.TransformAccess.IndexOffset, out indices[i]);
                }
            }

            using (var s2 = Memory.GetScatter(VmmFlags.NOCACHE))
            {
                for (int i = 0; i < pending.Count; i++)
                {
                    if (!hierarchies[i].IsValidVirtualAddress() || indices[i] < 0 || indices[i] > 150_000)
                        continue;
                    s2.PrepareReadValue<ulong>(hierarchies[i] + UnityOffsets.TransformHierarchy.VerticesOffset);
                    s2.PrepareReadValue<ulong>(hierarchies[i] + UnityOffsets.TransformHierarchy.IndicesOffset);
                }
                s2.Execute();

                for (int i = 0; i < pending.Count; i++)
                {
                    if (!hierarchies[i].IsValidVirtualAddress() || indices[i] < 0 || indices[i] > 150_000)
                        continue;
                    s2.ReadValue<ulong>(hierarchies[i] + UnityOffsets.TransformHierarchy.VerticesOffset, out verticesPtrs[i]);
                    s2.ReadValue<ulong>(hierarchies[i] + UnityOffsets.TransformHierarchy.IndicesOffset, out indicesPtrs[i]);
                }
            }

            using (var s3 = Memory.GetScatter(VmmFlags.NOCACHE))
            {
                for (int i = 0; i < pending.Count; i++)
                {
                    if (!verticesPtrs[i].IsValidVirtualAddress() || !indicesPtrs[i].IsValidVirtualAddress())
                        continue;
                    int vertCount = indices[i] + 1;
                    s3.PrepareReadArray<TrsX>(verticesPtrs[i], vertCount);
                    s3.PrepareReadArray<int>(indicesPtrs[i], vertCount);
                }
                s3.Execute();

                for (int i = 0; i < pending.Count; i++)
                {
                    try
                    {
                        if (!verticesPtrs[i].IsValidVirtualAddress() || !indicesPtrs[i].IsValidVirtualAddress())
                            continue;

                        int vertCount = indices[i] + 1;
                        var rentedV = ArrayPool<TrsX>.Shared.Rent(vertCount);
                        var rentedI = ArrayPool<int>.Shared.Rent(vertCount);
                        try
                        {
                            var vertices = rentedV.AsSpan(0, vertCount);
                            var parentIndices = rentedI.AsSpan(0, vertCount);
                            if (!ReadHierarchy(s3, verticesPtrs[i], indicesPtrs[i], vertices, parentIndices))
                                continue;

                            var pos = ComputeTransformPosition(vertices, parentIndices, indices[i]);
                            if (pos == Vector3.Zero)
                                continue;

                            result.Add(new LootAirdrop(pos));
                        }
                        finally
                        {
                            ArrayPool<TrsX>.Shared.Return(rentedV);
                            ArrayPool<int>.Shared.Return(rentedI);
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.WriteRateLimited(AppLogLevel.Debug, "airdrop_resolve_fail", TimeSpan.FromSeconds(10),
                            $"[LootManager] Airdrop resolve failed: {ex.Message}");
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// Resolves all pending container items in batched DMA operations.
        /// Uses 4 batches: MongoID resolution, then the standard 3-batch transform pattern.
        /// </summary>
        private static List<LootContainer> ResolveContainersBatched(List<PendingContainer> pending)
        {
            if (pending.Count == 0)
                return [];

            var result = new List<LootContainer>(pending.Count);

            // Arrays to hold intermediate state across batches
            var hierarchies = new ulong[pending.Count];
            var indices = new int[pending.Count];
            var bsgIdStringAddrs = new ulong[pending.Count];
            var bsgIds = new string?[pending.Count];
            var verticesPtrs = new ulong[pending.Count];
            var indicesPtrs = new ulong[pending.Count];

            // ── Batch 0: Read MongoID from template to get StringID pointer ────
            using (var s0 = Memory.GetScatter(VmmFlags.NOCACHE))
            {
                for (int i = 0; i < pending.Count; i++)
                {
                    var tmpl = pending[i].TemplateAddr;
                    if (tmpl.IsValidVirtualAddress())
                        s0.PrepareReadValue<Types.MongoID>(tmpl + Offsets.ItemTemplate._id);
                }
                s0.Execute();

                for (int i = 0; i < pending.Count; i++)
                {
                    var tmpl = pending[i].TemplateAddr;
                    if (tmpl.IsValidVirtualAddress() &&
                        s0.ReadValue<Types.MongoID>(tmpl + Offsets.ItemTemplate._id, out var mongoId) &&
                        mongoId.StringID.IsValidVirtualAddress())
                    {
                        bsgIdStringAddrs[i] = mongoId.StringID;
                    }
                }
            }

            // ── Batch 1: hierarchy + index + BSG ID strings ─────────────────────
            using (var s1 = Memory.GetScatter(VmmFlags.NOCACHE))
            {
                for (int i = 0; i < pending.Count; i++)
                {
                    var ti = pending[i].TransformInternal;
                    if (!((ulong)ti).IsValidVirtualAddress())
                        continue;
                    s1.PrepareReadValue<ulong>(ti + UnityOffsets.TransformAccess.HierarchyOffset);
                    s1.PrepareReadValue<int>(ti + UnityOffsets.TransformAccess.IndexOffset);
                    if (bsgIdStringAddrs[i].IsValidVirtualAddress())
                        s1.PrepareRead(bsgIdStringAddrs[i] + 0x14, 128);
                }
                s1.Execute();

                for (int i = 0; i < pending.Count; i++)
                {
                    var ti = pending[i].TransformInternal;
                    s1.ReadValue<ulong>(ti + UnityOffsets.TransformAccess.HierarchyOffset, out hierarchies[i]);
                    s1.ReadValue<int>(ti + UnityOffsets.TransformAccess.IndexOffset, out indices[i]);
                    if (bsgIdStringAddrs[i].IsValidVirtualAddress())
                        bsgIds[i] = s1.ReadString(bsgIdStringAddrs[i] + 0x14, 128, Encoding.Unicode);
                }
            }

            // ── Batch 2: verticesPtr + indicesPtr from hierarchies ──────────────
            using (var s2 = Memory.GetScatter(VmmFlags.NOCACHE))
            {
                for (int i = 0; i < pending.Count; i++)
                {
                    if (!hierarchies[i].IsValidVirtualAddress() || indices[i] < 0 || indices[i] > 150_000)
                        continue;
                    s2.PrepareReadValue<ulong>(hierarchies[i] + UnityOffsets.TransformHierarchy.VerticesOffset);
                    s2.PrepareReadValue<ulong>(hierarchies[i] + UnityOffsets.TransformHierarchy.IndicesOffset);
                }
                s2.Execute();

                for (int i = 0; i < pending.Count; i++)
                {
                    if (!hierarchies[i].IsValidVirtualAddress() || indices[i] < 0 || indices[i] > 150_000)
                        continue;
                    s2.ReadValue<ulong>(hierarchies[i] + UnityOffsets.TransformHierarchy.VerticesOffset, out verticesPtrs[i]);
                    s2.ReadValue<ulong>(hierarchies[i] + UnityOffsets.TransformHierarchy.IndicesOffset, out indicesPtrs[i]);
                }
            }

            // ── Batch 3: vertices + indices arrays ──────────────────────────────
            using (var s3 = Memory.GetScatter(VmmFlags.NOCACHE))
            {
                for (int i = 0; i < pending.Count; i++)
                {
                    if (!verticesPtrs[i].IsValidVirtualAddress() || !indicesPtrs[i].IsValidVirtualAddress())
                        continue;
                    int vertCount = indices[i] + 1;
                    s3.PrepareReadArray<TrsX>(verticesPtrs[i], vertCount);
                    s3.PrepareReadArray<int>(indicesPtrs[i], vertCount);
                }
                s3.Execute();

                for (int i = 0; i < pending.Count; i++)
                {
                    try
                    {
                        var rawId = bsgIds[i];
                        string bsgId = string.Empty;
                        if (!string.IsNullOrEmpty(rawId))
                        {
                            int nt = rawId.IndexOf('\0');
                            bsgId = nt >= 0 ? rawId[..nt] : rawId;
                        }

                        if (bsgId.Length == 0 && !TryReadBsgIdFallback(pending[i].TemplateAddr + Offsets.ItemTemplate._id, out bsgId))
                            continue;

                        if (!EftDataManager.AllContainers.TryGetValue(bsgId, out var containerItem))
                            continue;

                        if (!verticesPtrs[i].IsValidVirtualAddress() || !indicesPtrs[i].IsValidVirtualAddress())
                            continue;

                        int vertCount = indices[i] + 1;
                        var rentedV = ArrayPool<TrsX>.Shared.Rent(vertCount);
                        var rentedI = ArrayPool<int>.Shared.Rent(vertCount);
                        try
                        {
                            var vertices = rentedV.AsSpan(0, vertCount);
                            var parentIndices = rentedI.AsSpan(0, vertCount);
                            if (!ReadHierarchy(s3, verticesPtrs[i], indicesPtrs[i], vertices, parentIndices))
                                continue;

                            var pos = ComputeTransformPosition(vertices, parentIndices, indices[i]);
                            if (pos == Vector3.Zero)
                                continue;

                            result.Add(new LootContainer(bsgId, containerItem.ShortName, pos, pending[i].Searched));
                        }
                        finally
                        {
                            ArrayPool<TrsX>.Shared.Return(rentedV);
                            ArrayPool<int>.Shared.Return(rentedI);
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.WriteRateLimited(AppLogLevel.Debug, "container_resolve_fail", TimeSpan.FromSeconds(10),
                            $"[LootManager] Container resolve failed: {ex.Message}");
                    }
                }
            }

            return result;
        }

        #endregion

        #region Corpse Dogtag Reading

        /// <summary>
        /// Iterates only the known corpses (from the unified scatter pass) and walks their
        /// equipment slots to find dogtag items and seed <see cref="DogtagCache"/>.
        /// This is O(corpses) not O(lootList) — typically 0-5 iterations, not hundreds.
        /// </summary>
        private void ReadCorpseDogtags()
        {
            var corpses = _corpses;
            if (corpses.Count == 0)
                return;

            foreach (var corpse in corpses)
            {
                var interactiveClass = corpse.InteractiveClass;

                // Skip only if both victim seeding AND killfeed push are done.
                // We intentionally do NOT mark as processed up-front: killer
                // dogtag fields (KillerName/KillerProfileId/WeaponName) often
                // populate a tick or two after victim fields, so we need to
                // retry this corpse until we either push a killfeed event or
                // exhaust a small retry budget.
                bool victimDone = _processedCorpses.Contains(interactiveClass);
                bool killfeedDone = _killfeedPushed.Contains(interactiveClass);
                if (victimDone && killfeedDone)
                    continue;

                // Cap killfeed retries (e.g. 10 passes ≈ a few seconds) so we
                // don't re-read corpses whose killer field never populates
                // (suicides, environment kills, etc).
                if (victimDone && !killfeedDone)
                {
                    _killfeedAttempts.TryGetValue(interactiveClass, out var attempts);
                    if (attempts >= 10)
                    {
                        _killfeedPushed.Add(interactiveClass);
                        continue;
                    }
                    _killfeedAttempts[interactiveClass] = attempts + 1;
                }

                try
                {
                    // Corpse: InteractiveLootItem.Item → base item → LootItemMod.Slots → array of slots
                    if (!Memory.TryReadPtr(interactiveClass + Offsets.InteractiveLootItem.Item, out var itemBase)
                        || !itemBase.IsValidVirtualAddress())
                        continue;

                    if (!Memory.TryReadPtr(itemBase + Offsets.LootItemMod.Slots, out var slotsArr)
                        || !slotsArr.IsValidVirtualAddress())
                        continue;

                    using var slotPtrs = MemArray<ulong>.Get(slotsArr, false);
                    if (slotPtrs.Count < 1 || slotPtrs.Count > 64)
                        continue;

                    for (int si = 0; si < slotPtrs.Count; si++)
                    {
                        var slotPtr = slotPtrs[si];
                        if (!slotPtr.IsValidVirtualAddress())
                            continue;

                        if (!Memory.TryReadPtr(slotPtr + Offsets.Slot.ContainedItem, out var slotItem)
                            || !slotItem.IsValidVirtualAddress())
                            continue;

                        // Check if this is a BarterOther (dogtag)
                        var slotClassName = Il2CppClass.ReadName(slotItem);
                        if (slotClassName is null || !slotClassName.Equals("BarterOther", StringComparison.Ordinal))
                            continue;

                        // Read DogtagComponent
                        if (!Memory.TryReadPtr(slotItem + Offsets.BarterOtherOffsets.Dogtag, out var dogtag)
                            || !dogtag.IsValidVirtualAddress())
                            continue;

                        // Read victim identity fields
                        var profileId = ReadDogtagString(dogtag + Offsets.DogtagComponent.ProfileId);
                        if (string.IsNullOrWhiteSpace(profileId))
                            continue;

                        var nickname = ReadDogtagString(dogtag + Offsets.DogtagComponent.Nickname);
                        var accountId = ReadDogtagString(dogtag + Offsets.DogtagComponent.AccountId);
                        Memory.TryReadValue<int>(dogtag + Offsets.DogtagComponent.Level, out var level);
                        Memory.TryReadValue<int>(dogtag + Offsets.DogtagComponent.Side, out var victimSideRaw);

                        DogtagCache.Seed(profileId, nickname, accountId, level);

                        // Victim seeded — mark so next pass only re-reads killer.
                        _processedCorpses.Add(interactiveClass);

                        // Store nickname for corpse name resolution
                        if (!string.IsNullOrWhiteSpace(nickname))
                            _corpseNicknames[interactiveClass] = nickname;

                        // Also seed killer identity if available
                        var killerProfileId = ReadDogtagString(dogtag + Offsets.DogtagComponent.KillerProfileId);
                        var killerAccountId = ReadDogtagString(dogtag + Offsets.DogtagComponent.KillerAccountId);
                        var killerName = ReadDogtagString(dogtag + Offsets.DogtagComponent.KillerName);
                        var killerWeapon = ReadDogtagString(dogtag + Offsets.DogtagComponent.WeaponName);

                        // Dogtag WeaponName is often a BSG template id — resolve to a readable name
                        killerWeapon = ResolveWeaponName(killerWeapon);

                        if (!string.IsNullOrWhiteSpace(killerProfileId))
                            DogtagCache.Seed(killerProfileId, killerName, killerAccountId, 0);

                        // Push killfeed event — resolve killer's and victim's PlayerType from live player list
                        if (!string.IsNullOrWhiteSpace(killerName) && !string.IsNullOrWhiteSpace(nickname))
                        {
                            var killerSide = PlayerType.Default;
                            var victimSide = PlayerType.Default;
                            var livePlayers = Memory.Players;
                            if (livePlayers is not null)
                            {
                                foreach (var lp in livePlayers)
                                {
                                    if (!string.IsNullOrWhiteSpace(killerProfileId)
                                        && string.Equals(lp.ProfileId, killerProfileId, StringComparison.OrdinalIgnoreCase))
                                        killerSide = lp.Type;

                                    if (string.Equals(lp.ProfileId, profileId, StringComparison.OrdinalIgnoreCase))
                                        victimSide = lp.Type;
                                }
                            }

                            // Fallback: derive victim side from dogtag Side field (1=USEC, 2=BEAR, 3=Savage/PScav)
                            if (victimSide == PlayerType.Default)
                            {
                                victimSide = victimSideRaw switch
                                {
                                    1 => PlayerType.USEC,
                                    2 => PlayerType.BEAR,
                                    3 => PlayerType.PScav,
                                    _ => PlayerType.Default,
                                };
                            }

                            // Replace local player's real name with "LocalPlayer" in the killfeed
                            var localPlayer = Memory.LocalPlayer;
                            if (localPlayer is not null
                                && !string.IsNullOrWhiteSpace(killerProfileId)
                                && string.Equals(localPlayer.ProfileId, killerProfileId, StringComparison.OrdinalIgnoreCase))
                            {
                                killerName = "LocalPlayer";
                            }

                            KillfeedManager.Push(killerName, nickname, killerWeapon ?? "", level, killerSide, victimSide);
                            _killfeedPushed.Add(interactiveClass);
                        }

                        break; // Only one dogtag per corpse
                    }
                }
                catch
                {
                    // Non-fatal — skip this corpse
                }
            }
        }

        /// <summary>
        /// Reads a Unity string from a dogtag component field (ptr → Unity string).
        /// </summary>
        private static string? ReadDogtagString(ulong fieldAddr)
        {
            if (!Memory.TryReadPtr(fieldAddr, out var strPtr) || !strPtr.IsValidVirtualAddress())
                return null;
            return Memory.TryReadUnityString(strPtr, out var result) ? result : null;
        }

        /// <summary>
        /// The dogtag WeaponName field stores a BSG template id (e.g. "5447a9cd4bdc2dbd208b4567").
        /// Resolve it to a readable short/long name via the item database; fall back to the raw value.
        /// </summary>
        private static string ResolveWeaponName(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return string.Empty;

            // The dogtag weapon field may be:
            //   • a BSG template id (24 hex chars), or
            //   • an unresolved localization token like "5926bb2186f7744b1c6c6e60 ShortName",
            //   • or an already-localized name.
            // Scan for a 24-char hex run and resolve it via the item database.
            if (TryExtractBsgId(raw, out var bsgId)
                && Misc.Data.EftDataManager.AllItems.TryGetValue(bsgId, out var item))
            {
                if (!string.IsNullOrWhiteSpace(item.ShortName))
                    return item.ShortName;
                if (!string.IsNullOrWhiteSpace(item.Name))
                    return item.Name;
            }
            return raw;

            static bool TryExtractBsgId(string s, out string id)
            {
                for (int i = 0; i + 24 <= s.Length; i++)
                {
                    int j = 0;
                    while (j < 24)
                    {
                        char c = s[i + j];
                        bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                        if (!ok) break;
                        j++;
                    }
                    if (j == 24)
                    {
                        // Must be a standalone token (not part of a longer hex run)
                        bool leftOk = i == 0 || !IsHex(s[i - 1]);
                        bool rightOk = i + 24 == s.Length || !IsHex(s[i + 24]);
                        if (leftOk && rightOk)
                        {
                            id = s.Substring(i, 24);
                            return true;
                        }
                    }
                }
                id = string.Empty;
                return false;
            }

            static bool IsHex(char c) =>
                (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
        }

        #endregion

        #region Corpse Equipment Reading

        /// <summary>
        /// Reads the equipment slots of a corpse and populates its <see cref="LootCorpse.Equipment"/>
        /// and <see cref="LootCorpse.TotalValue"/>. Re-read cadence is gated by
        /// <see cref="_corpseGearNextReadAt"/> in the corpse refresh loop.
        /// </summary>
        private void ReadCorpseEquipment(LootCorpse corpse)
        {
            try
            {
                // InteractiveClass → Item → Slots array
                if (!Memory.TryReadPtr(corpse.InteractiveClass + Offsets.InteractiveLootItem.Item, out var itemBase)
                    || !itemBase.IsValidVirtualAddress())
                    return;

                if (!Memory.TryReadPtr(itemBase + Offsets.LootItemMod.Slots, out var slotsArr)
                    || !slotsArr.IsValidVirtualAddress())
                    return;

                using var slotPtrs = MemArray<ulong>.Get(slotsArr, false);
                if (slotPtrs.Count < 1 || slotPtrs.Count > 128)
                    return;

                var gear = new Dictionary<string, CorpseGearItem>(slotPtrs.Count, StringComparer.OrdinalIgnoreCase);
                int totalValue = 0;

                for (int si = 0; si < slotPtrs.Count; si++)
                {
                    var slotPtr = slotPtrs[si];
                    if (!slotPtr.IsValidVirtualAddress())
                        continue;

                    try
                    {
                        // Read slot name
                        if (!Memory.TryReadPtr(slotPtr + Offsets.Slot.ID, out var namePtr)
                            || !namePtr.IsValidVirtualAddress())
                            continue;

                        if (!Memory.TryReadUnityString(namePtr, out var slotName) || slotName is null)
                            continue;

                        if (_skipSlots.Contains(slotName))
                            continue;

                        // Read contained item
                        if (!Memory.TryReadPtr(slotPtr + Offsets.Slot.ContainedItem, out var slotItem)
                            || !slotItem.IsValidVirtualAddress())
                            continue;

                        // Resolve BSG ID via template → MongoID
                        if (!TryReadBsgId(slotItem, out var bsgId))
                            continue;

                        if (!EftDataManager.AllItems.TryGetValue(bsgId, out var marketItem))
                            continue;

                        gear[slotName] = new CorpseGearItem
                        {
                            ShortName = marketItem.ShortName,
                            Name = marketItem.Name,
                            Price = marketItem.BestPrice
                        };
                        totalValue += marketItem.BestPrice;
                    }
                    catch
                    {
                        // Skip individual slot failures
                    }
                }

                corpse.Equipment = gear.Count > 0
                    ? gear.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase)
                    : FrozenDictionary<string, CorpseGearItem>.Empty;
                corpse.TotalValue = totalValue;
                corpse.GearReady = true;
            }
            catch
            {
                // Non-fatal — will retry next refresh
            }
        }

        /// <summary>
        /// Reads a BSG ID string from an item via its template → MongoID chain.
        /// </summary>
        private static bool TryReadBsgId(ulong itemAddr, out string bsgId)
        {
            bsgId = string.Empty;

            if (!Memory.TryReadPtr(itemAddr + Offsets.LootItem.Template, out var template)
                || !template.IsValidVirtualAddress())
                return false;

            if (!Memory.TryReadValue<Types.MongoID>(template + Offsets.ItemTemplate._id, out var mongoId))
                return false;

            if (!mongoId.StringID.IsValidVirtualAddress())
                return false;

            if (!Memory.TryReadUnityString(mongoId.StringID, out var id) || string.IsNullOrEmpty(id))
                return false;

            bsgId = id;
            return true;
        }

        #endregion
    }
}
