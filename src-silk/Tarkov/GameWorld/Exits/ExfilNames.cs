using System.Collections.Frozen;

namespace eft_dma_radar.Silk.Tarkov.GameWorld.Exits
{
    /// <summary>
    /// Static exfil display name mappings.
    /// Key 1: Map ID (case-insensitive). Key 2: Internal extract name → Display name.
    /// </summary>
    internal static class ExfilNames
    {
        public static readonly FrozenDictionary<string, FrozenDictionary<string, string>> Names =
            new Dictionary<string, FrozenDictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
            {
                ["woods"] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Factory Gate"] = "Friendship Bridge (Co-Op)",
                    ["RUAF Gate"] = "RUAF Gate",
                    ["ZB-016"] = "ZB-016",
                    ["ZB-014"] = "ZB-014",
                    ["UN Roadblock"] = "UN Roadblock",
                    ["South V-Ex"] = "Bridge V-Ex",
                    ["Outskirts"] = "Outskirts",
                    ["un-sec"] = "Northern UN Roadblock",
                    ["wood_sniper_exit"] = "Power Line Passage (Flare)",
                    ["woods_secret_minefield"] = "Railway Bridge to Tarkov (Secret)",
                    ["Friendship Bridge (Co-Op)"] = "Friendship Bridge (Co-Op)",
                    ["Outskirts Water"] = "Scav Bridge",
                    ["Dead Man's Place"] = "Dead Man's Place",
                    ["The Boat"] = "Boat",
                    ["Scav House"] = "Scav House",
                    ["East Gate"] = "Scav Bunker",
                    ["Mountain Stash"] = "Mountain Stash",
                    ["West Border"] = "Eastern Rocks",
                    ["Old Station"] = "Old Railway Depot",
                    ["RUAF Roadblock"] = "RUAF Roadblock",
                }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),

                ["shoreline"] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Shorl_V-Ex"] = "Road to North V-Ex",
                    ["Road to Customs"] = "Road to Customs",
                    ["Road_at_railbridge"] = "Railway Bridge",
                    ["Tunnel"] = "Tunnel",
                    ["Lighthouse_pass"] = "Path to Lighthouse",
                    ["Smugglers_Trail_coop"] = "Smuggler's Path (Co-op)",
                    ["Pier Boat"] = "Pier Boat",
                    ["RedRebel_alp"] = "Climber's Trail",
                    ["shoreline_secret_heartbeat"] = "Mountain Bunker (Secret)",
                    ["Scav Road to Customs"] = "Road to Customs",
                    ["Lighthouse"] = "Lighthouse",
                    ["Wrecked Road"] = "Ruined Road",
                    ["South Fence Passage"] = "Old Bunker",
                    ["RWing Gym Entrance"] = "East Wing Gym Entrance",
                    ["Adm Basement"] = "Admin Basement",
                    ["Smuggler's Path (Co-op)"] = "Smuggler's Path (Co-op)",
                }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),

                ["rezervbase"] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["EXFIL_Bunker_D2"] = "D-2",
                    ["EXFIL_Bunker"] = "Bunker Hermetic Door",
                    ["Alpinist"] = "Cliff Descent",
                    ["EXFIL_ScavCooperation"] = "Scav Lands (Co-op)",
                    ["EXFIL_vent"] = "Sewer Manhole",
                    ["EXFIL_Train"] = "Armored Train",
                    ["reserve_secret_minefield"] = "Exit to Woods (Secret)",
                    ["Bunker Hermetic Door"] = "Depot Hermetic Door",
                    ["Scav Lands (Co-Op)"] = "Scav Lands (Co-Op)",
                    ["Sewer Manhole"] = "Sewer Manhole",
                    ["Exit1"] = "Hole in the Wall by the Mountains",
                    ["Exit2"] = "Heating Pipe",
                    ["Exit3"] = "??",
                    ["Exit4"] = "Checkpoint Fence",
                    ["Armored Train"] = "Armored Train",
                }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),

                ["Labyrinth"] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["labir_exit"] = "The Way Up",
                    ["labyrinth_secret_tagilla_key"] = "Ariadne's Path (Secret)",
                }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),

                ["laboratory"] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["lab_Elevator_Cargo"] = "Cargo Elevator",
                    ["lab_Elevator_Main"] = "Main Elevator",
                    ["lab_Vent"] = "Ventilation Shaft",
                    ["lab_Elevator_Med"] = "Medical Block Elevator",
                    ["lab_Under_Storage_Collector"] = "Sewage Conduit",
                    ["lab_Parking_Gate"] = "Parking Gate",
                    ["lab_Hangar_Gate"] = "Hangar Gate",
                }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),

                ["interchange"] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["SE Exfil"] = "Emercom Checkpoint",
                    ["NW Exfil"] = "Railway Exfil",
                    ["PP Exfil"] = "Power Station V-Ex",
                    ["Interchange Cooperation"] = "Scav Camp (Co-Op)",
                    ["Hole Exfill"] = "Hole in the Fence",
                    ["Saferoom Exfil"] = "Saferoom Exfil",
                    ["shopping_sniper_exit"] = "Path to River (Flare)",
                    ["Emercom Checkpoint"] = "Emercom Checkpoint",
                    ["Railway Exfil"] = "Railway Exfil",
                    ["Scav Camp (Co-Op)"] = "Scav Camp (Co-Op)",
                    ["ex_interchange_coop_basement"] = "Scav Camp (Co-Op)",
                    ["ex_interchange_pmc_saferoom"] = "Saferoom Exfil",
                    ["ex_interchange_pmc_emercom"] = "Emercom Checkpoint",
                    ["ex_interchange_pmc_railway"] = "Railway Exfil",
                    ["ex_interchange_pmc_auto"] = "Power Station V-Ex",
                    ["ex_interchange_pmc_sniper"] = "Path to River (Flare)",
                    ["interchange_secret_extraction"] = "Secret Extraction (Secret)",
                }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),

                ["factory4_day"] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Cellars"] = "Cellars",
                    ["Gate 3"] = "Gate 3",
                    ["Gate 0"] = "Gate 0",
                    ["Gate m"] = "Med Tent Gate",
                    ["Gate_o"] = "Courtyard Gate",
                    ["factory_secret_ark"] = "Smugglers' Passage (Secret)",
                    ["Camera Bunker Door"] = "Camera Bunker Door",
                    ["Office Window"] = "Office Window",
                }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),

                ["factory4_night"] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Cellars"] = "Cellars",
                    ["Gate 3"] = "Gate 3",
                    ["Gate 0"] = "Gate 0",
                    ["Gate m"] = "Med Tent Gate",
                    ["Gate_o"] = "Courtyard Gate",
                    ["factory_secret_ark"] = "Smugglers' Passage (Secret)",
                    ["Camera Bunker Door"] = "Camera Bunker Door",
                    ["Office Window"] = "Office Window",
                }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),

                ["bigmap"] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["ex_customs_pmc_zb1013"] = "ZB-013",
                    ["ex_customs_pmc_auto"] = "Dorms V-Ex",
                    ["ex_customs_pmc_zb1011"] = "ZB-1011",
                    ["ex_customs_pmc_crossroads"] = "Crossroads",
                    ["ex_customs_pmc_gasstation"] = "Old Gas Station",
                    ["ex_customs_pmc_trailerpark"] = "Trailer Park",
                    ["ex_customs_secret_voron_boat"] = "Smuggler's Boat",
                    ["customs_secret_voron_boat"] = "Smugglers' Boat (Secret)",
                    ["customs_secret_voron_bunker"] = "Smugglers' Bunker (ZB-1012) (Secret)",
                    ["ex_customs_secret_voron_bunker"] = "Smugglers' Bunker (ZB-1012) (Secret)",
                    ["ex_customs_coop_boiler"] = "Boiler Room Basement (Co-op)",
                    ["ex_customs_pmc_flare"] = "Railroad Passage (Flare)",
                    ["ex_customs_scav_rail_milbase"] = "Railroad to Military Base",
                    ["ex_customs_scav_rail_port"] = "Railroad To Port",
                    ["ex_customs_scav_rail_tarkov"] = "Railroad To Tarkov",
                    ["RUAF Roadblock_scav"] = "RUAF Roadblock",
                    ["ex_customs_scav_admin"] = "Administration Gate",
                    ["ex_customs_scav_milbase_cp"] = "Scav Checkpoint",
                    ["ex_customs_pmc_rail_milbase"] = "Railroad to Milbase",
                    ["ex_customs_scav_medgate"] = "Gate Near Medblock",
                    ["ex_customs_scav_gasstation"] = "Old Gas Station Gate",
                }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),

                ["lighthouse"] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["V-Ex_light"] = "Road to Military Base V-Ex",
                    ["tunnel_shared"] = "Side Tunnel (Co-Op)",
                    ["Alpinist_light"] = "Mountain Pass",
                    ["Shorl_free"] = "Path to Shoreline",
                    ["Nothern_Checkpoint"] = "Northern Checkpoint",
                    ["Coastal_South_Road"] = "Southern Road",
                    ["EXFIL_Train"] = "Armored Train",
                    ["lighthouse_secret_minefield"] = "Passage by the Lake (Secret)",
                    ["Side Tunnel (Co-Op)"] = "Side Tunnel (Co-Op)",
                    ["Shorl_free_scav"] = "Path to Shoreline",
                    ["Scav_Coastal_South"] = "Southern Road",
                    ["Scav_Underboat_Hideout"] = "Hideout Under the Landing Stage",
                    ["Scav_Hideout_at_the_grotto"] = "Scav Hideout at the Grotto",
                    ["Scav_Industrial_zone"] = "Industrial Zone Gates",
                    ["Armored Train"] = "Armored Train",
                }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),

                ["tarkovstreets"] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["E8_yard"] = "Courtyard",
                    ["E7_car"] = "Primorsky Ave Taxi V-Ex",
                    ["E1"] = "Stylobate Building Elevator",
                    ["E4"] = "Crash Site",
                    ["E2"] = "Sewer River",
                    ["E3"] = "Damaged House",
                    ["E5"] = "Collapsed Crane",
                    ["E6"] = "??",
                    ["E9_sniper"] = "Klimov Street",
                    ["Exit_E10_coop"] = "Pinewood Basement (Co-Op)",
                    ["E7"] = "Expo Checkpoint",
                    ["streets_secret_onyx"] = "Smugglers' Basement (Secret)",
                    ["scav_e1"] = "Basement Descent",
                    ["scav_e2"] = "Entrance to Catacombs",
                    ["scav_e3"] = "Ventilation Shaft",
                    ["scav_e4"] = "Sewer Manhole",
                    ["scav_e5"] = "Near Kamchatskaya Arch",
                    ["scav_e7"] = "Cardinal Apartment Complex Parking",
                    ["scav_e8"] = "Klimov Shopping Mall Exfil",
                    ["scav_e6"] = "Pinewood Basement (Co-Op)",
                }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),

                ["Sandbox"] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Sandbox_VExit"] = "Police Cordon V-Ex",
                    ["Unity_free_exit"] = "Emercom Checkpoint",
                    ["Scav_coop_exit"] = "Scav Checkpoint (Co-Op)",
                    ["Nakatani_stairs_free_exit"] = "Nakatani Basement Stairs",
                    ["Sniper_exit"] = "Mira Ave",
                    ["groundzero_secret_adaptation"] = "Tartowers Sales Office (Secret)",
                    ["Scav Checkpoint (Co-Op)"] = "Scav Checkpoint (Co-Op)",
                    ["Emercom Checkpoint"] = "Emercom Checkpoint",
                    ["Nakatani Basement Stairs"] = "Nakatani Basement Stairs",
                }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),

                ["Sandbox_high"] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Sandbox_VExit"] = "Police Cordon V-Ex",
                    ["Unity_free_exit"] = "Emercom Checkpoint",
                    ["Scav_coop_exit"] = "Scav Checkpoint (Co-Op)",
                    ["Nakatani_stairs_free_exit"] = "Nakatani Basement Stairs",
                    ["Sniper_exit"] = "Mira Ave",
                    ["groundzero_secret_adaptation"] = "Tartowers Sales Office (Secret)",
                    ["Scav Checkpoint (Co-Op)"] = "Scav Checkpoint (Co-Op)",
                    ["Emercom Checkpoint"] = "Emercom Checkpoint",
                    ["Nakatani Basement Stairs"] = "Nakatani Basement Stairs",
                }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),

                ["icebreaker"] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Heli"] = "Helicopter",
                }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),
            }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }
}
