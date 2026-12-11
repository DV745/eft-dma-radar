using System.Collections.Concurrent;

namespace eft_dma_radar.Silk.Tarkov.GameWorld.Loot
{
    /// <summary>
    /// Links a corpse's InteractiveClass pointer to the player that died. Fed from each player's
    /// corpse pointer (set when they die) and kept after the player leaves the registered list,
    /// so corpses without a dogtag (AI) can still be named and classified.
    /// </summary>
    internal static class CorpseOwnerRegistry
    {
        private static readonly ConcurrentDictionary<ulong, string> _owners = new();

        public static void Clear() => _owners.Clear();

        public static void Register(ulong corpseClass, string ownerName)
        {
            if (corpseClass != 0 && !string.IsNullOrWhiteSpace(ownerName))
                _owners[corpseClass] = ownerName;
        }

        public static bool TryGetOwner(ulong corpseClass, out string ownerName)
        {
            if (_owners.TryGetValue(corpseClass, out var name))
            {
                ownerName = name;
                return true;
            }
            ownerName = string.Empty;
            return false;
        }
    }
}
