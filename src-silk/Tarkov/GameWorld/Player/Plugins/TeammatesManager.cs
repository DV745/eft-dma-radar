namespace eft_dma_radar.Silk.Tarkov.GameWorld.Player.Plugins
{
    /// <summary>
    /// Lightweight manual teammate tagging. Flips a player's <see cref="Player.Type"/> between
    /// <see cref="PlayerType.Teammate"/> and their original classification, remembering the previous
    /// type so it can be restored on untag.
    ///
    /// Manual teammate tags last for the current raid and are cleared when its world is disposed.
    /// </summary>
    internal static class TeammatesManager
    {
        /// <summary>
        /// Toggle teammate flag on <paramref name="player"/>.
        /// Returns the new state: <c>true</c> = now flagged as teammate, <c>false</c> = restored.
        /// </summary>
        public static bool Toggle(Player? player)
        {
            if (player is null || player.IsLocalPlayer || !player.IsAlive || !player.IsHuman)
                return false;

            if (player.IsManualTeammate)
            {
                if (player.ManualTeammateOriginalType is { } original)
                    player.Type = original;
                player.IsManualTeammate = false;
                player.ManualTeammateOriginalType = null;
                player.IsTeammateSuppressed = true;
                Log.WriteLine($"[TeammatesManager] Removed teammate flag from '{player.Name}'.");
                return false;
            }

            if (player.Type == PlayerType.Teammate)
            {
                if (player.TeammateOriginalType is { } original)
                    player.Type = original;
                player.TeammateOriginalType = null;
                player.IsTeammateSuppressed = true;
                Log.WriteLine($"[TeammatesManager] Removed automatic teammate flag from '{player.Name}'.");
                return false;
            }

            // Flag as teammate
            player.ManualTeammateOriginalType = player.Type;
            player.Type = PlayerType.Teammate;
            player.IsManualTeammate = true;
            player.IsTeammateSuppressed = false;
            Log.WriteLine($"[TeammatesManager] Flagged '{player.Name}' as teammate.");
            return true;
        }

        public static bool PromoteAutomatically(Player player)
        {
            if (player.IsTeammateSuppressed || player.Type == PlayerType.Teammate)
                return false;

            player.TeammateOriginalType = player.Type;
            player.Type = PlayerType.Teammate;
            return true;
        }

        /// <summary>
        /// Unflags all manually-tagged teammates in <paramref name="players"/> and restores their
        /// original <see cref="PlayerType"/>. Called on raid end.
        /// </summary>
        public static void Reset(IEnumerable<Player> players)
        {
            foreach (var p in players)
            {
                if (p is null)
                    continue;

                if (p.IsManualTeammate && p.ManualTeammateOriginalType is { } original)
                    p.Type = original;
                p.IsManualTeammate = false;
                p.ManualTeammateOriginalType = null;

                if (p.Type == PlayerType.Teammate && p.TeammateOriginalType is { } automaticOriginal)
                    p.Type = automaticOriginal;
                p.TeammateOriginalType = null;
                p.IsTeammateSuppressed = false;
            }
        }
    }
}
