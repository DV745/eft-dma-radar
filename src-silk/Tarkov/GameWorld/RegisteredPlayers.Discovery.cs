using eft_dma_radar.Silk.Tarkov.Unity;
using eft_dma_radar.Silk.Tarkov.Unity.IL2CPP;
using eft_dma_radar.Silk.Tarkov.GameWorld.Player.Plugins;
using System.Collections.Frozen;
using static eft_dma_radar.Silk.Tarkov.Unity.UnityOffsets;
using static SDK.Offsets;

namespace eft_dma_radar.Silk.Tarkov.GameWorld
{
    internal sealed partial class RegisteredPlayers
    {
        #region Player Discovery

        /// <summary>
        /// Reads name, side, and allocates a <see cref="PlayerEntry"/> for a new player address.
        /// For observed AI players, reads voice line for boss/raider/scav classification.
        /// Returns null if the read fails or data looks invalid.
        /// </summary>
        private PlayerEntry? CreatePlayerEntry(ulong playerBase, bool isLocal)
        {
            try
            {
                var className = ReadClassName(playerBase);
                bool isObserved = !isLocal && className is not (null or "ClientPlayer" or "LocalPlayer");

                Log.Write(AppLogLevel.Debug, $"[RegisteredPlayers] CreatePlayerEntry 0x{playerBase:X} isLocal={isLocal} class='{className ?? "<null>"}' isObserved={isObserved}");

                string name;
                int sideRaw;
                PlayerType type;
                bool aiRolePending = false;
                if (isObserved)
                {

                    sideRaw = Memory.ReadValue<int>(playerBase + Offsets.ObservedPlayerView.Side, false);
                    bool isScav = sideRaw == 4; // EPlayerSide.Savage

                    if (isScav)
                    {
                        var isAI = Memory.ReadValue<bool>(playerBase + Offsets.ObservedPlayerView.IsAI, false);
                        if (isAI)
                        {
                            // AI scav — identify by voice line. An unreadable voice must not fail the
                            // whole entry: publish as a generic scav and retry the role later.
                            if (Memory.TryReadPtr(playerBase + Offsets.ObservedPlayerView.Voice, out var voicePtr, false)
                                && Memory.TryReadUnityString(voicePtr, out var voice, 64, false)
                                && !string.IsNullOrEmpty(voice))
                            {
                                var role = GetInitialAIRole(voice);
                                name = role.Name;
                                type = role.Type;
                                Log.Write(AppLogLevel.Debug, $"[RegisteredPlayers]   AI scav: voice='{voice}' → {role.Name} ({role.Type})");
                            }
                            else
                            {
                                name = "Scav";
                                type = PlayerType.AIScav;
                                aiRolePending = true;
                                Log.Write(AppLogLevel.Debug, "[RegisteredPlayers]   AI scav: voice unreadable — role will be retried");
                            }
                        }
                        else
                        {
                            // Player scav
                            var id = Memory.ReadValue<int>(playerBase + Offsets.ObservedPlayerView.Id, false);
                            name = $"PScav{id}";
                            type = PlayerType.PScav;
                            Log.Write(AppLogLevel.Debug, $"[RegisteredPlayers]   Player scav: id={id}");
                        }
                    }
                    else
                    {
                        // PMC (USEC/BEAR)
                        var id = Memory.ReadValue<int>(playerBase + Offsets.ObservedPlayerView.Id, false);
                        var side = sideRaw == 1 ? "Usec" : "Bear";
                        name = $"{side}{id}";
                        type = sideRaw == 1 ? PlayerType.USEC : PlayerType.BEAR;
                        Log.Write(AppLogLevel.Debug, $"[RegisteredPlayers]   PMC: side={sideRaw} ({side}), id={id}");
                    }
                }
                else
                {
                    // Local / Client player — read from profile
                    var profilePtr = Memory.ReadPtr(playerBase + Offsets.Player.Profile, false);
                    var infoPtr = Memory.ReadPtr(profilePtr + Offsets.Profile.Info, false);
                    var nicknamePtr = Memory.ReadPtr(infoPtr + Offsets.PlayerInfo.Nickname, false);
                    name = Memory.ReadUnityString(nicknamePtr, 64, false);
                    sideRaw = Memory.ReadValue<int>(infoPtr + Offsets.PlayerInfo.Side, false);
                    type = isLocal ? PlayerType.Default : ResolveClientPlayerType(sideRaw);
                    Log.Write(AppLogLevel.Debug, $"[RegisteredPlayers]   Client player: name='{name}' side={sideRaw} type={type}");
                }

                if (string.IsNullOrWhiteSpace(name))
                {
                    Log.Write(AppLogLevel.Warning, $"[RegisteredPlayers] Rejected player 0x{playerBase:X}: empty name (class='{className}', observed={isObserved})");
                    return null;
                }

                Player.Player player = isLocal
                    ? CreateLocalPlayer(playerBase, name, type, sideRaw)
                    : new Player.Player { Name = name, Type = type, IsAlive = true, IsActive = true };

                player.Base = playerBase;
                var entry = new PlayerEntry(playerBase, player, isObserved);

                // Assign NetworkGroupID from memory
                if (!isLocal)
                {
                    if (isObserved)
                        player.NetworkGroupID = ReadObservedNetworkGroupID(playerBase);
                    else
                        player.NetworkGroupID = ReadLocalNetworkGroupID(playerBase);
                }
                else
                {
                    // Local player — read from PlayerInfo.GroupId
                    player.NetworkGroupID = ReadLocalNetworkGroupID(playerBase);
                }

                // Promote observed squad members when they share our network group OR spawn nearby.
                // SpecialPlayer/Streamer can still be a PMC, so a confirmed group match takes priority.
                if (!isLocal && IsNetworkTeammateCandidate(type))
                {
                    var localPlayer = LocalPlayer;
                    if (localPlayer is LocalPlayer lp)
                    {
                        // Only use proximity fallback if the local player is in a group (not solo).
                        // If solo (GroupID == -1), proximity-based matching is unreliable and causes false positives.
                        bool allowProximity = lp.GroupID != -1;
                        if (IsLocalSquadMember(player, lp, allowProximity))
                        {
                            if (eft_dma_radar.Silk.Tarkov.GameWorld.Player.Plugins.TeammatesManager.PromoteAutomatically(player))
                                type = PlayerType.Teammate;
                        }
                    }
                }

                // Assign spawn group ID (proximity-based, type-compatible) for observed human players
                if (!isLocal && isObserved && (type == PlayerType.USEC || type == PlayerType.BEAR || type == PlayerType.Teammate || type == PlayerType.PScav))
                {
                    if (!IsExcludedFromSpawnGroups(_mapId))
                        player.SpawnGroupID = GetOrAssignSpawnGroup(player.Position, type);
                }

                // Track in player history (non-local, human players only — filtered inside AddOrUpdate)
                Memory.PlayerHistory.AddOrUpdate(player);

                // Promote to SpecialPlayer if on the watchlist (requires AccountId, so
                // this only works for players whose AccountId is already resolved at
                // discovery time — re-checked later when AccountId becomes available).
                if (!isLocal && player.IsHuman)
                    CheckWatchlist(player);

                // Stagger initial gear/hands refresh times so newly discovered players
                // don't all fire in the same registration tick (thundering herd).
                // Each player gets an incrementing slot that spaces out refreshes.
                int slot = _staggerIndex++;
                var now = DateTime.UtcNow;
                entry.NextGearRefresh = now.AddMilliseconds(slot * 250);
                entry.NextHandsRefresh = now.AddMilliseconds(slot * 150);
                entry.NextHealthRefresh = now.AddMilliseconds(slot * 200);
                // Trigger an early group ID re-check for all players (local and observed) so
                // teammate promotion fires quickly even if the group GUID wasn't ready at spawn.
                entry.NextGroupRefresh = now.AddSeconds(2.0);
                if (aiRolePending)
                {
                    entry.AiRolePending = true;
                    entry.NextAiRoleRefresh = now.AddSeconds(AiRoleRetryIntervalSec);
                }

                // ObservedHealthController resolution is DEFERRED off the registration-critical path.
                // It is a 3-hop DMA chain that previously ran for every newly discovered observed
                // player (20+ players on a busy map). It now runs lazily on the first health-refresh
                // tick for that player, which is already time-staggered. Health simply reads as
                // Healthy until the lazy resolve succeeds (~3s worst case).

                // Transform + rotation init is deferred to BatchInitTransformsAndRotations()
                // which runs after all new players are discovered in a single batched scatter.
                // For the local player (single init) we still do it inline.
                if (isLocal)
                {
                    TryInitTransform(playerBase, entry);
                    TryInitRotation(playerBase, entry);

                    // Cache IsAiming address for batched scatter reads (CameraManager ADS detection)
                    if (player is LocalPlayer lp2 && lp2.PWA != 0)
                        entry.IsAimingAddr = lp2.PWA + Offsets.ProceduralWeaponAnimation._isAiming;
                }

                Log.WriteLine($"[RegisteredPlayers] Discovered: {player} @ 0x{playerBase:X} (class='{className}', observed={isObserved}, " +
                    $"transformReady={entry.TransformReady}, rotationReady={entry.RotationReady}, pos={player.Position})");

                return entry;
            }
            catch (Exception ex)
            {
                // Rate-limit per-pointer — the registration worker retries failed addresses
                // on a backoff schedule and will log the same address repeatedly otherwise.
                Log.WriteRateLimited(AppLogLevel.Warning, $"create_entry_{playerBase:X}", TimeSpan.FromSeconds(5),
                    $"[RegisteredPlayers] CreatePlayerEntry FAILED 0x{playerBase:X} isLocal={isLocal}: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Retries voice-line role resolution for an observed AI that was published as a generic scav.
        /// </summary>
        private void TryRefreshAiRole(PlayerEntry entry)
        {
            entry.NextAiRoleRefresh = DateTime.UtcNow.AddSeconds(AiRoleRetryIntervalSec);

            // Something else already reclassified this player — stop retrying.
            if (entry.Player.Type != PlayerType.AIScav)
            {
                entry.AiRolePending = false;
                return;
            }

            if (!Memory.TryReadPtr(entry.Base + Offsets.ObservedPlayerView.Voice, out var voicePtr, false)
                || !Memory.TryReadUnityString(voicePtr, out var voice, 64, false)
                || string.IsNullOrEmpty(voice))
                return;

            var role = GetInitialAIRole(voice);
            entry.Player.Name = role.Name;
            entry.Player.Type = role.Type;
            entry.AiRolePending = false;
            Log.WriteLine($"[RegisteredPlayers] AI role resolved late @ 0x{entry.Base:X}: voice='{voice}' → {role.Name} ({role.Type})");
        }

        /// <summary>
        /// Checks the watchlist for a human player and promotes to <see cref="PlayerType.SpecialPlayer"/>
        /// if a match is found. Called at discovery and again when AccountId is resolved.
        /// </summary>
        private static void CheckWatchlist(Player.Player player)
        {
            if (player.Type is PlayerType.SpecialPlayer or PlayerType.Streamer or PlayerType.Teammate)
                return; // already flagged

            var match = Memory.PlayerWatchlist.Lookup(player.AccountId);
            if (match is not null)
            {
                player.Type = PlayerType.SpecialPlayer;
                Log.WriteLine($"[RegisteredPlayers] Watchlist match: {player.Name} → SpecialPlayer (reason: {match.Reason})");
            }
        }

        private static bool IsNetworkTeammateCandidate(PlayerType type) =>
            type is PlayerType.USEC or PlayerType.BEAR or PlayerType.SpecialPlayer or PlayerType.Streamer;

        #endregion

        #region Health Controller Resolution

        /// <summary>
        /// Resolves the ObservedHealthController address for an observed player.
        /// Chain: ObservedPlayerView → ObservedPlayerController → HealthController.
        /// Validates via the Player backref at ObservedHealthController.Player.
        /// </summary>
        private static void TryResolveObservedHealthController(ulong playerBase, PlayerEntry entry)
        {
            try
            {
                if (!Memory.TryReadPtr(playerBase + Offsets.ObservedPlayerView.ObservedPlayerController, out var opc, false)
                    || !opc.IsValidVirtualAddress())
                    return;

                if (!Memory.TryReadPtr(opc + Offsets.ObservedPlayerController.HealthController, out var ohc, false)
                    || !ohc.IsValidVirtualAddress())
                    return;

                // Validate: ObservedHealthController.Player should point back to the player base
                if (!Memory.TryReadValue<ulong>(ohc + Offsets.ObservedHealthController.Player, out var playerBackref, false)
                    || playerBackref != playerBase)
                    return;

                entry.ObservedHealthControllerAddr = ohc;
                Log.Write(AppLogLevel.Debug,
                    $"[RegisteredPlayers] ObservedHealthController resolved for '{entry.Player.Name}': OHC=0x{ohc:X}");
            }
            catch (Exception ex)
            {
                Log.Write(AppLogLevel.Debug,
                    $"[RegisteredPlayers] ObservedHealthController resolve failed for '{entry.Player.Name}': {ex.Message}");
            }
        }

        #endregion

        #region Local Player Factory

        /// <summary>
        /// Creates a <see cref="LocalPlayer"/> with PMC/Scav identity data for exfil eligibility.
        /// </summary>
        private static LocalPlayer CreateLocalPlayer(ulong playerBase, string name, PlayerType type, int sideRaw)
        {
            var lp = new LocalPlayer
            {
                Name = name,
                Type = type,
                IsAlive = true,
                IsActive = true,
                IsPmc = sideRaw is 1 or 2,    // USEC=1, BEAR=2
                IsScav = sideRaw == 4,          // Savage=4
            };

            try
            {
                var profilePtr = Memory.ReadPtr(playerBase + Offsets.Player.Profile, false);
                var infoPtr = Memory.ReadPtr(profilePtr + Offsets.Profile.Info, false);

                // Store profile pointer for QuestManager
                lp.ProfilePtr = profilePtr;

                // Resolve ProceduralWeaponAnimation pointer (for CameraManager scope detection)
                if (Memory.TryReadPtr(playerBase + Offsets.Player.ProceduralWeaponAnimation, out var pwa))
                {
                    lp.PWA = pwa;
                    Log.Write(AppLogLevel.Debug, $"[RegisteredPlayers] LocalPlayer PWA @ 0x{pwa:X}");
                }

                // Entry point (PMC exfil eligibility)
                if (lp.IsPmc)
                {
                    if (Memory.TryReadPtr(infoPtr + Offsets.PlayerInfo.EntryPoint, out var entryPtr)
                        && Memory.TryReadUnityString(entryPtr, out var entryPoint))
                    {
                        lp.EntryPoint = entryPoint;
                        Log.Write(AppLogLevel.Debug, $"[RegisteredPlayers] LocalPlayer entry point: '{entryPoint}'");
                    }
                }

                // Profile ID (Scav exfil eligibility)
                if (lp.IsScav)
                {
                    if (Memory.TryReadPtr(profilePtr + Offsets.Profile.Id, out var profileIdPtr)
                        && Memory.TryReadUnityString(profileIdPtr, out var profileId))
                    {
                        lp.LocalProfileId = profileId;
                        Log.Write(AppLogLevel.Debug, $"[RegisteredPlayers] LocalPlayer profile ID: '{profileId}'");
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write(AppLogLevel.Warning, $"[RegisteredPlayers] Failed to read LocalPlayer identity: {ex.Message}");
            }

            return lp;
        }

        #endregion

        #region Helpers

        private static string? ReadClassName(ulong playerBase)
        {
            try
            {
                return Unity.Il2CppClass.ReadName(playerBase, 64);
            }
            catch
            {
                return null;
            }
        }

        private static PlayerType ResolveClientPlayerType(int side)
        {
            return side switch
            {
                1 => PlayerType.USEC,
                2 => PlayerType.BEAR,
                4 => PlayerType.AIScav,
                _ => PlayerType.Default
            };
        }

        /// <summary>
        /// Reads the network group GUID from an observed player and maps it to an integer.
        /// Returns -1 on failure or when the player is solo (empty GUID).
        /// </summary>
        private static int ReadObservedNetworkGroupID(ulong playerBase)
        {
            try
            {
                var grpIdPtr = Memory.ReadPtr(playerBase + Offsets.ObservedPlayerView.GroupID, false);
                if (!grpIdPtr.IsValidVirtualAddress())
                    return -1;
                var guid = Memory.ReadUnityString(grpIdPtr, 64, false);
                if (string.IsNullOrEmpty(guid)) return -1;
                return _groupManager.GetGroup(guid);
            }
            catch
            {
                return -1;
            }
        }

        /// <summary>
        /// Reads the network group GUID from the local (ClientPlayer) and maps it to an integer.
        /// Returns -1 on failure or when the player is solo.
        /// </summary>
        private static int ReadLocalNetworkGroupID(ulong playerBase)
        {
            try
            {
                var profilePtr = Memory.ReadPtr(playerBase + Offsets.Player.Profile, false);
                var infoPtr = Memory.ReadPtr(profilePtr + Offsets.Profile.Info, false);
                var grpIdPtr = Memory.ReadPtr(infoPtr + Offsets.PlayerInfo.GroupId, false);
                if (!grpIdPtr.IsValidVirtualAddress())
                    return -1;
                var guid = Memory.ReadUnityString(grpIdPtr, 64, false);
                if (string.IsNullOrEmpty(guid)) return -1;
                return _groupManager.GetGroup(guid);
            }
            catch
            {
                return -1;
            }
        }

        /// <summary>Maps excluded from spawn-group labeling (small maps where proximity grouping is noise).</summary>
        private static readonly HashSet<string> _spawnGroupExcludedMaps = new(StringComparer.OrdinalIgnoreCase)
        {
            "factory4_day",
            "factory4_night",
            "laboratory",
            "Labyrinth",
        };

        private static bool IsExcludedFromSpawnGroups(string mapId) =>
            _spawnGroupExcludedMaps.Contains(mapId);

        /// <summary>
        /// Returns true if <paramref name="observed"/> belongs to the local player's squad.
        /// Checks NetworkGroupID first; optional spawn-proximity fallback is used for PMCs.
        /// </summary>
        private static bool IsLocalSquadMember(Player.Player observed, Player.Player local, bool allowProximityFallback)
        {
            if (observed.NetworkGroupID != -1 &&
                observed.NetworkGroupID == local.NetworkGroupID)
                return true;

            if (!allowProximityFallback)
                return false;

            // Proximity fallback — catches cases where the group GUID hasn't resolved yet.
            // Both positions must be valid (non-zero) to avoid false positives at raid start
            // when observed player transforms haven't been initialized yet (position = Vector3.Zero).
            var lpPos = local.Position;
            var obsPos = observed.Position;
            return IsValidSpawn(lpPos) &&
                   IsValidSpawn(obsPos) &&
                   Vector3.DistanceSquared(lpPos, obsPos) <= SpawnGroupDistanceSqr;
        }

        #endregion

        #region Spawn Group Assignment

        /// <summary>
        /// Tracks a spawn position associated with a group ID and the player type of the group founder.
        /// Used to segregate incompatible player types (e.g., PMCs and PScavs) into separate spawn groups.
        /// </summary>
        private sealed class SpawnGroupEntry
        {
            public int GroupId;
            public Vector3 SpawnPosition;
            public PlayerType GroupPlayerType;
        }

        /// <summary>
        /// Determines if two player types can share the same spawn group.
        /// Prevents incompatible types (e.g., PMCs and PScavs) from being grouped together visually.
        /// </summary>
        private static bool AreTypesCompatibleForSpawning(PlayerType groupType, PlayerType candidateType)
        {
            // If the candidate is the same type as the group founder, always compatible
            if (groupType == candidateType)
                return true;

            // Teammates can join any PMC group (they're promoted to squad status)
            if (candidateType == PlayerType.Teammate && (groupType == PlayerType.USEC || groupType == PlayerType.BEAR))
                return true;
            if (groupType == PlayerType.Teammate && (candidateType == PlayerType.USEC || candidateType == PlayerType.BEAR))
                return true;

            // PScavs should NOT join PMC groups or vice versa
            if ((groupType == PlayerType.PScav && (candidateType == PlayerType.USEC || candidateType == PlayerType.BEAR)) ||
                ((groupType == PlayerType.USEC || groupType == PlayerType.BEAR) && candidateType == PlayerType.PScav))
                return false;

            // PScavs should NOT join Teammate groups (unless the teammate is a Scav type)
            if (groupType == PlayerType.PScav && candidateType == PlayerType.Teammate)
                return false;
            if (groupType == PlayerType.Teammate && candidateType == PlayerType.PScav)
                return false;

            // AI types (AIScav, AIRaider, AIBoss) are mostly isolated and shouldn't squad with humans
            // except in very specific cases (raids with raiders, etc.)
            if ((groupType == PlayerType.AIScav || groupType == PlayerType.AIRaider || groupType == PlayerType.AIBoss) &&
                (candidateType == PlayerType.USEC || candidateType == PlayerType.BEAR || candidateType == PlayerType.PScav))
                return false;
            if ((candidateType == PlayerType.AIScav || candidateType == PlayerType.AIRaider || candidateType == PlayerType.AIBoss) &&
                (groupType == PlayerType.USEC || groupType == PlayerType.BEAR || groupType == PlayerType.PScav))
                return false;

            // By default, allow (covers USEC/BEAR together, AI types together, etc.)
            return true;
        }

        /// <summary>
        /// Assigns a spawn-group ID based on position proximity and player type compatibility.
        /// Players spawning within <see cref="SpawnGroupDistanceSqr"/> of each other are placed in the same group,
        /// but only if their types are compatible (e.g., PMCs with PMCs, but not PMCs with PScavs).
        /// </summary>
        private int GetOrAssignSpawnGroup(Vector3 spawnPos, PlayerType playerType)
        {
            if (!IsValidSpawn(spawnPos))
                return -1;

            foreach (var group in _spawnGroups)
            {
                if (Vector3.DistanceSquared(group.SpawnPosition, spawnPos) <= SpawnGroupDistanceSqr &&
                    AreTypesCompatibleForSpawning(group.GroupPlayerType, playerType))
                    return group.GroupId;
            }

            int newId = _nextSpawnGroupId++;
            _spawnGroups.Add(new SpawnGroupEntry { GroupId = newId, SpawnPosition = spawnPos, GroupPlayerType = playerType });
            return newId;
        }

        /// <summary>Returns true when a spawn position is usable (non-zero, no NaN components).</summary>
        private static bool IsValidSpawn(Vector3 v) =>
            v != Vector3.Zero &&
            !float.IsNaN(v.X) &&
            !float.IsNaN(v.Y) &&
            !float.IsNaN(v.Z);

        #endregion

        #region AI Role Identification

        /// <summary>
        /// AI role determined by voice line — contains a display name and player type.
        /// </summary>
        private readonly record struct AIRole(string Name, PlayerType Type);

        /// <summary>
        /// Known voice lines mapped to AI roles. Checked first before fallback pattern matching.
        /// </summary>
        private static readonly FrozenDictionary<string, AIRole> _aiRolesByVoice = new Dictionary<string, AIRole>(StringComparer.OrdinalIgnoreCase)
        {
            ["BossSanitar"] = new("Sanitar", PlayerType.AIBoss),
            ["BossBully"] = new("Reshala", PlayerType.AIBoss),
            ["BossGluhar"] = new("Gluhar", PlayerType.AIBoss),
            ["SectantPriest"] = new("Priest", PlayerType.AIBoss),
            ["SectantWarrior"] = new("Cultist", PlayerType.AIRaider),
            ["BossKilla"] = new("Killa", PlayerType.AIBoss),
            ["BossTagilla"] = new("Tagilla", PlayerType.AIBoss),
            ["Boss_Partizan"] = new("Partisan", PlayerType.AIBoss),
            ["BossBigPipe"] = new("Big Pipe", PlayerType.AIBoss),
            ["BossBirdEye"] = new("Birdeye", PlayerType.AIBoss),
            ["BossKnight"] = new("Knight", PlayerType.AIBoss),
            ["Arena_Guard_1"] = new("Arena Guard", PlayerType.AIScav),
            ["Arena_Guard_2"] = new("Arena Guard", PlayerType.AIScav),
            ["Boss_Kaban"] = new("Kaban", PlayerType.AIBoss),
            ["Boss_Kollontay"] = new("Kollontay", PlayerType.AIBoss),
            ["Boss_Sturman"] = new("Shturman", PlayerType.AIBoss),
            ["Zombie_Generic"] = new("Zombie", PlayerType.AIScav),
            ["BossZombieTagilla"] = new("Zombie Tagilla", PlayerType.AIBoss),
            ["Zombie_Fast"] = new("Zombie", PlayerType.AIScav),
            ["Zombie_Medium"] = new("Zombie", PlayerType.AIScav),
            ["Boss_Wedge"] = new("Wedge", PlayerType.AIBoss),
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Determines the AI role from a voice line string.
        /// Checks the frozen dictionary first, then falls back to pattern matching.
        /// Applies map-based overrides (e.g., laboratory → Raider).
        /// </summary>
        private AIRole GetInitialAIRole(string voiceLine)
        {
            if (string.IsNullOrEmpty(voiceLine))
                return new("Scav", PlayerType.AIScav);

            if (!_aiRolesByVoice.TryGetValue(voiceLine, out var role))
            {
                role = voiceLine switch
                {
                    _ when voiceLine.Contains("scav", StringComparison.OrdinalIgnoreCase) => new("Scav", PlayerType.AIScav),
                    _ when voiceLine.Contains("boss", StringComparison.OrdinalIgnoreCase) => new("Boss", PlayerType.AIBoss),
                    _ when voiceLine.Contains("usec", StringComparison.OrdinalIgnoreCase) => new("Raider", PlayerType.AIRaider),
                    _ when voiceLine.Contains("bear", StringComparison.OrdinalIgnoreCase) => new("Raider", PlayerType.AIRaider),
                    _ when voiceLine.Contains("black_division", StringComparison.OrdinalIgnoreCase) => new("BD", PlayerType.AIRaider),
                    _ when voiceLine.Contains("vsrf", StringComparison.OrdinalIgnoreCase) => new("Vsrf", PlayerType.AIRaider),
                    _ when voiceLine.Contains("civilian", StringComparison.OrdinalIgnoreCase) => new("Civ", PlayerType.AIScav),
                    _ => new("Scav", PlayerType.AIScav)
                };
            }

            // Labs override: all non-boss AI → Raider
            if (_mapId == "laboratory" && role.Type != PlayerType.AIBoss)
                role = new("Raider", PlayerType.AIRaider);

            return role;
        }

        #endregion

        #region Debug Dump

        /// <summary>
        /// Dumps the full IL2CPP class hierarchy for a single player object.
        /// For observed players: also dumps OPC, HealthController, MovementController, and PlayerBody.
        /// Gated by <see cref="Log.EnableDebugLogging"/> — callers should check before calling,
        /// but this method also returns early if the flag is not set.
        /// </summary>
        private static void DumpPlayerHierarchy(ulong playerBase, string playerName, bool isObserved)
        {
            if (!Log.EnableDebugLogging)
                return;

            if (playerBase == 0)
                return;

            try
            {
                var label = isObserved
                    ? $"ObservedPlayer '{playerName}' (ObservedPlayerView)"
                    : $"LocalPlayer '{playerName}' (ClientPlayer)";

                Il2CppDumper.DumpClassFields(playerBase, label);

                if (isObserved)
                {
                    // OPC hub
                    if (Memory.TryReadPtr(playerBase + Offsets.ObservedPlayerView.ObservedPlayerController, out var opc, false) && opc != 0)
                    {
                        Il2CppDumper.DumpClassFields(opc, $"OPC '{playerName}' (ObservedPlayerController)");

                        // HealthController
                        if (Memory.TryReadPtr(opc + Offsets.ObservedPlayerController.HealthController, out var hc, false) && hc != 0)
                            Il2CppDumper.DumpClassFields(hc, $"HC '{playerName}' (ObservedHealthController)");

                        // MovementController (2-hop array: OPC→step1@[0]→StateContext@[1])
                        var mcOffsets = Offsets.ObservedPlayerController.MovementController;
                        if (Memory.TryReadPtr(opc + mcOffsets[0], out var mc1, false) && mc1 != 0)
                        {
                            Il2CppDumper.DumpClassFields(mc1, $"MovCtrl-step1 '{playerName}'");
                            if (Memory.TryReadPtr(mc1 + mcOffsets[1], out var sc, false) && sc != 0)
                                Il2CppDumper.DumpClassFields(sc, $"StateContext '{playerName}'");
                        }
                    }

                    // PlayerBody
                    if (Memory.TryReadPtr(playerBase + Offsets.ObservedPlayerView.PlayerBody, out var pb, false) && pb != 0)
                        Il2CppDumper.DumpClassFields(pb, $"PlayerBody '{playerName}'");
                }
                else
                {
                    // Local player — MovementContext and InventoryController
                    if (Memory.TryReadPtr(playerBase + Offsets.Player.MovementContext, out var mc, false) && mc != 0)
                        Il2CppDumper.DumpClassFields(mc, $"MovementContext '{playerName}'");

                    if (Memory.TryReadPtr(playerBase + Offsets.Player._inventoryController, out var ic, false) && ic != 0)
                        Il2CppDumper.DumpClassFields(ic, $"InventoryController '{playerName}'");

                    if (Memory.TryReadPtr(playerBase + Offsets.Player._playerBody, out var pb, false) && pb != 0)
                        Il2CppDumper.DumpClassFields(pb, $"PlayerBody '{playerName}'");
                }
            }
            catch (Exception ex)
            {
                Log.Write(AppLogLevel.Debug, $"DumpPlayerHierarchy failed for '{playerName}' @ 0x{playerBase:X}: {ex.Message}", "RegisteredPlayers");
            }
        }

        #endregion
    }
}
