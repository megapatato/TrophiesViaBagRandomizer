using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace TrophiesViaBagRandomizer;

[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
[BepInProcess("valheim.exe")]
public class Plugin : BaseUnityPlugin
{
    private static Harmony harmony = null;

    internal static new ManualLogSource Logger;

    private static readonly string ConfigFileName = MyPluginInfo.PLUGIN_GUID + ".cfg";
    private static readonly string ConfigFileFullPath = Paths.ConfigPath + Path.DirectorySeparatorChar + ConfigFileName;
    private static ConfigEntry<bool> LogDebugMessages;
    public static bool GetLogDebugMessages() => LogDebugMessages.Value;


    public class Bag
    {
        /// <summary>
        /// The number of tries so far.
        /// </summary>
        public int Tries {get; set; }

        /// <summary>
        /// Size of the bag; the maximum number of tries before a trophy is awarded.
        /// </summary>
        public int Size {get; set; }

        /// <summary>
        /// The per-event probability as stated by the IronGate; used in ProgressFrom.
        /// </summary>
        public float Probability {get; set; }

        /// <summary>
        /// The try that will award the trophy.
        /// </summary>
        public int Winner {get; set; }

        /// <summary>
        /// The thing to spawn; injected back into the GenerateDropList List<KeyValuePair<GameObject, int>> output.
        /// </summary>
        public GameObject Trophy {get; set; }

        /// <summary>
        /// Transforms a decimal probability into an integer bag size. For cases where there is no single integer matching size (e.g. 15%), a weighted size is returned (e.g. 6 or 7) that approximates IronGate's intended probability with enough sampling.
        /// </summary>
        private int ProbToSize(float probability)
        {
            float prob_reciprocal = 1/probability ;
            int proto_size = Mathf.FloorToInt(prob_reciprocal);
            if ( prob_reciprocal != Mathf.Floor(prob_reciprocal) ) {
                float threshhold = prob_reciprocal - proto_size;
                proto_size += (UnityEngine.Random.Range(0, 1) <= threshhold) ? 0 : 1;
            }
            return proto_size;
        }

        public Bag(float probability, GameObject trophy_drop)
        {
            
            Size = ProbToSize(probability);
            Probability = probability;
            Trophy = trophy_drop;
            Reset();
        }

        public Bag(int tries, float probability, int winner, GameObject trophy_drop)
        {
            Tries = tries;
            Size = ProbToSize(probability);
            Probability = probability;
            Winner = winner;
            Trophy = trophy_drop;
        }

        private void Reset(int starting_tries = 0)
        {
            if (starting_tries < 0)
            {
                Logger.LogError($"Bag.Reset got a negative starting_try of {starting_tries}! Using 0 instead.");
                starting_tries = 0;
            }
            if (starting_tries >= Size)
            {
                Winner = Size - 1;
                Tries = starting_tries % Size;
                if ( GetLogDebugMessages() )
                {
                    Logger.LogDebug($"Bag.Reset overflowed past size {Size} with starting tries of {starting_tries}. Assigning {Winner} as winner and initializing bag at {Tries}");
                }
            } else {
                Winner = UnityEngine.Random.Range(starting_tries, Size);
                Tries = starting_tries;
            }
        }

        public bool NewTry(int enemy_level)
        {
            int ending_tries = Tries + (int)Mathf.Pow(2, enemy_level - 1);
            bool awarding = (Tries <= Winner) && (Winner < ending_tries);
            if ( GetLogDebugMessages() )
            {
                Logger.LogDebug($"Bag update: tries {Tries}; level {enemy_level}; ending_tries {ending_tries}; winner at {Winner}; awarding {awarding}");
            }
            Tries = ending_tries;

            int overflow = ending_tries - Size;
            if (overflow >= 0)
            {
                if ( GetLogDebugMessages() )
                {
                    Logger.LogDebug($"This bag has run out; resetting with {overflow} initial tries.");
                }
                Reset(overflow);
            }
            
            return awarding;
        }

        public string PrettyPrint()
        {
            return $"{Tries,3} tries of {Size,3} maximum, award at {Winner,3}: {Trophy.GetName()}";
        }

        /// <summary>
        /// Update this bag's Tries & Winner from other_bag's, if they have the same underlying probability.
        /// Used in case IronGate changes trophy drop probabilities between game versions.
        /// </summary>
        public bool TryProgressFrom(Bag other_bag)
        {
            if (Probability == other_bag.Probability) {
                Tries = other_bag.Tries;
                Winner = other_bag.Winner;
                return true;
            } 
            else
            {
                return false;
            }
        }
    }

    public static class TrophyBags
    {
        /// <summary>
        /// Dictionary to map a trophy name to the relevant bag.
        /// </summary>
        public static Dictionary<string, Bag> trophy_to_bag_map = [];

        public static string PrettyPrint()
        {
            return string.Join("\n", trophy_to_bag_map.Select(res => $"{res.Key}:\t{res.Value}"));
        }

        public static void UpdateFromZNet()
        {
            // https://github.com/Valheim-Modding/Jotunn/blob/41cd418939707f9ae925e8c2927c195c1af0c906/JotunnDoc/Docs/CharacterDoc.cs#L35
            List<GameObject> allPrefabs = [];
            allPrefabs.AddRange(ZNetScene.instance.m_nonNetViewPrefabs);
            allPrefabs.AddRange(ZNetScene.instance.m_prefabs);

            // For all enemies in the game, if they have a trophy, generate a bag; update it from the character's save data if available
            foreach (GameObject some_object in allPrefabs.Where(x => x.GetComponent<Character>() != null).OrderBy(x => x.name))
            {
                if (some_object.TryGetComponent<CharacterDrop>(out var character_drop)) {
                    foreach (CharacterDrop.Drop drop in character_drop.m_drops)
                    {
                        drop.m_prefab.TryGetComponent<ItemDrop>(out var component);
                        if (component != null && component.m_itemData.m_shared.m_itemType == ItemDrop.ItemData.ItemType.Trophy)
                        {
                            string trophy_name = drop.m_prefab.GetName();
                            if (trophy_to_bag_map.ContainsKey(trophy_name))     // no use re-visiting the same bag
                            {
                                continue;
                            }

                            // Keep, reset, or create trophy bags
                            Bag fresh_bag = new(drop.m_chance, drop.m_prefab);
                            string action_taken = "";

                            if (trophy_to_bag_map.TryGetValue(trophy_name, out Bag save_game_bag))
                            {
                                bool updated_bag = false;
                                if (save_game_bag.Probability != drop.m_chance)
                                {
                                    updated_bag = fresh_bag.TryProgressFrom(save_game_bag);
                                    trophy_to_bag_map[trophy_name] = fresh_bag;
                                }
                                action_taken = updated_bag ? "Re-initialized" : "Kept saved";
                            }
                            else {
                                trophy_to_bag_map.Add(trophy_name, fresh_bag);
                                action_taken = "Created new";
                            }
                            if ( GetLogDebugMessages() ) {
                                Logger.LogDebug($"{action_taken,14} bag for {trophy_name,30}\t-> {trophy_to_bag_map[trophy_name].PrettyPrint()}");
                            }
                        }
                    }
                }
            }
        }

        public static void LoadZPackage(ZPackage payload)
        {
            try
            {
                int NumSavedBags = payload.ReadInt();
                for (int i = 0; i < NumSavedBags; i++)
                {
                    string trophy_name = payload.ReadString();
                    int this_tries = payload.ReadInt();
                    float this_probability = payload.ReadSingle();
                    int this_winner = payload.ReadInt();

                    GameObject this_trophy = trophy_to_bag_map[trophy_name].Trophy;   // if Trophy is unknown, the ZNetScene.Awake hasn't run yet and so the GameObject is unknown
                    Bag save_game_bag = new(this_tries, this_probability, this_winner, this_trophy);

                    if (trophy_to_bag_map.ContainsKey(trophy_name)) {
                        bool updated_bag = trophy_to_bag_map[trophy_name].TryProgressFrom(save_game_bag);
                        if ( GetLogDebugMessages() ) {
                            Logger.LogDebug((updated_bag ? "Imported" : "Reset") + $" bag! {trophy_name,30}\t-> {trophy_to_bag_map[trophy_name].PrettyPrint()}");
                        }
                    }
                    else
                    {
                        Logger.LogInfo($"{trophy_name} no longer found in game's list of trophy drops; dumping its save-game bag");
                    }
                    
                }
            }
            catch (Exception ex)
            {
                Logger.LogError($"Error loading ZPackage: {ex.Message}");
            }
        }

        public static ZPackage ToZPackage()
        {
            ZPackage payload = new();
            payload.Write(trophy_to_bag_map.Count);
            foreach (string trophy_name in trophy_to_bag_map.Keys)
            {
                payload.Write(trophy_name);
                payload.Write(trophy_to_bag_map[trophy_name].Tries);
                payload.Write(trophy_to_bag_map[trophy_name].Probability);
                payload.Write(trophy_to_bag_map[trophy_name].Winner);
            }
            return payload;
        }
    }
        
    private void Awake()
    {
        // Plugin startup logic
        harmony = new Harmony(Info.Metadata.GUID);
        harmony.PatchAll(Assembly.GetExecutingAssembly());
        Logger = base.Logger;
        Logger.LogInfo($"Plugin {MyPluginInfo.PLUGIN_GUID} has arrived!");
        
        // Configuration startup
        Config.SaveOnConfigSet = false;
        LogDebugMessages = Config.Bind("General", "Enable debug logging", false, "Enable or disable the printing of debug messages to the standard console & log file.");
        Config.Save();
        Config.SaveOnConfigSet = true;
        SetupWatcher();
    }

    private void OnDestroy()
    {
        Config.Save();
    }

    private void SetupWatcher()
    {
        FileSystemWatcher watcher = new(Paths.ConfigPath, ConfigFileName);
        watcher.Changed += ReadConfigValues;
        watcher.Created += ReadConfigValues;
        watcher.Renamed += ReadConfigValues;
        watcher.IncludeSubdirectories = true;
        watcher.SynchronizingObject = ThreadingHelper.SynchronizingObject;
        watcher.EnableRaisingEvents = true;
    }

    private void ReadConfigValues(object sender, FileSystemEventArgs e)
    {
        if (!File.Exists(ConfigFileFullPath)) return;
        try
        {
            if ( GetLogDebugMessages() )
            {
                Logger.LogDebug($"Reloading configuration from file <<{ConfigFileName}>>");
            }
            Config.Reload();
        }
        catch
        {
            Logger.LogError($"Error loading file <<{ConfigFileName}>>");
        }
    }


    [HarmonyPatch(typeof(ZNetScene), nameof(ZNetScene.Awake))]
    private static class ZNetScene_Awake_Patch
    {
        private static void Postfix()
        {
            if ( GetLogDebugMessages() )
            {
                Logger.LogDebug($"{MethodBase.GetCurrentMethod().DeclaringType.Name}.{MethodBase.GetCurrentMethod().Name}");
            }
            TrophyBags.UpdateFromZNet();
        }
    }


    [HarmonyPatch(typeof(Player), nameof(Player.Start))]
    static class Player_Start_Patch
    {
        static void Postfix(Player __instance)
        {
            if ( GetLogDebugMessages() )
            {
                Logger.LogDebug($"{MethodBase.GetCurrentMethod().DeclaringType.Name}.{MethodBase.GetCurrentMethod().Name}");
            }
            if (__instance.GetZDOID() == ZDOID.None)
            {
                if ( GetLogDebugMessages() ) {
                    Logger.LogDebug("No ZDOID yet; skipping load");
                }
                return;
            }
            if (__instance.m_customData.TryGetValue(MyPluginInfo.PLUGIN_NAME, out string data))
            {
                if ( GetLogDebugMessages() )
                {
                    Logger.LogDebug($"<<{MyPluginInfo.PLUGIN_NAME}>> key found in player.m_customData; loading trophy progress");
                }
                ZPackage payload = new(data);
                TrophyBags.LoadZPackage(payload);
            }
            else
            {
                if ( GetLogDebugMessages() )
                {
                    Logger.LogDebug($"<<{MyPluginInfo.PLUGIN_NAME}>> not found in player.m_customData");
                }
            }

        }
    }


    [HarmonyPatch(typeof(Player), nameof(Player.Save))]
    static class Player_Save_Patch
    {
        static void Prefix(Player __instance)
        {
            if ( GetLogDebugMessages() ) {
                Logger.LogDebug($"{MethodBase.GetCurrentMethod().DeclaringType.Name}.{MethodBase.GetCurrentMethod().Name}");
            }
			if (Player.m_localPlayer == null || __instance != Player.m_localPlayer)
			{
                if ( GetLogDebugMessages() ) {
    				Logger.LogDebug("Not the local player; skipping save");
                }
				return;
			}
			ZDOID zDOID = __instance.GetZDOID();
			if (zDOID == ZDOID.None || zDOID != __instance.GetZDOID())
			{
                if ( GetLogDebugMessages() ) {
    				Logger.LogDebug("No trustworthy data loaded; skipping save");
                }
				return;
			}
            ZPackage payload = TrophyBags.ToZPackage();
            __instance.m_customData[MyPluginInfo.PLUGIN_NAME] = payload.GetBase64();
        }
    }


    [HarmonyPatch(typeof(CharacterDrop), nameof(CharacterDrop.GenerateDropList))]
    private static class CharacterDrop_GenerateDropList_Patch
    {
        static readonly string clone_rune = "(Clone)";
        private static void Postfix(CharacterDrop __instance, ref List<KeyValuePair<GameObject, int>> __result)
        {
            // Sanity check: by convention, all Unity instances are named like "Abomination(Clone) (Humanoid)",
            // where the leading part is the PreFab's name, and the latter parts are some of the Scripts attached
            // to the GameObject. Since there is no way of knowing an instance's PreFab at game-time, only while
            // in Editor mode, we do some string searching. This is just used for prettier-printing            
            string clone_name = __instance.m_character.GetName();
            string prefab_name;
            int name_end = clone_name.IndexOf(clone_rune);
            if (name_end == -1)
            {
                Logger.LogInfo($"Character instance named <{clone_name}> does not contain the <{clone_rune}> substring");
                prefab_name = clone_name;
            }
            else
            {
                prefab_name = clone_name[..name_end];
            }

            if ( GetLogDebugMessages() ) {
                Logger.LogDebug($"{MethodBase.GetCurrentMethod().DeclaringType.Name}.{MethodBase.GetCurrentMethod().Name} for {prefab_name}");
            }
            
            // Removing trophies awarded by the build-in logic
            foreach (KeyValuePair<GameObject, int> drop in __result.ToList())
            {
                if (drop.Key != null && drop.Key.TryGetComponent<ItemDrop>(out var component) && component.m_itemData.m_shared.m_itemType == ItemDrop.ItemData.ItemType.Trophy)
                {
                    if ( GetLogDebugMessages() ) 
                    {
                        Logger.LogDebug($"Found trophy {component.m_itemData.m_shared.m_name} in drop table of {prefab_name} from built-in logic; removing it.");
                    }
                    __result.Remove(drop);
                }
            }

            // Adding trophies awarded by bag randomizer logic
            foreach (CharacterDrop.Drop drop in __instance.m_drops)
            {
                if (drop == null)
                {
                    Logger.LogInfo("Surprise! Got a null in the drop list. CharacterDrops.m_drops must be List<Drop?>");
                    continue;
                }
                if (drop.m_prefab.TryGetComponent<ItemDrop>(out var component) && component.m_itemData.m_shared.m_itemType == ItemDrop.ItemData.ItemType.Trophy)
                {
                    string trophy_name = drop.m_prefab.GetName();
                    if ( GetLogDebugMessages() )
                    {
                        Logger.LogDebug($"Drop list for {prefab_name} had a known bag with:\t{TrophyBags.trophy_to_bag_map[trophy_name].PrettyPrint()}");
                    }
                    bool success = TrophyBags.trophy_to_bag_map[trophy_name].NewTry(__instance.m_character.GetLevel());
                    if (success)
                    {
                        // This logic comes from the game v1.0.21 -> v1.0.31; see CharacterDrop.GenerateDropList.num8
                        int how_many = drop.m_dontScale ? UnityEngine.Random.Range(drop.m_amountMin, drop.m_amountMax) : Game.instance.ScaleDrops(drop.m_prefab, drop.m_amountMin, drop.m_amountMax);
                        if (drop.m_levelMultiplier && !drop.m_levelMultiplierNotAmount)
                        {
                            how_many *= (!__instance.m_character) ? 1 : Mathf.Max(1, (int)Mathf.Pow(2f, __instance.m_character.GetLevel() - 1));
                        }
                        if (drop.m_onePerPlayer)
                        {
                            how_many = ZNet.instance.GetNrOfPlayers();
                        }
                        if (how_many > 100)
                        {
                            how_many = 100;
                        }
                        
                        // Inject into the DropList that's about to be spawned
                        if ( GetLogDebugMessages() )
                        {
                            Logger.LogDebug($"Draw success! Adding {how_many} cop" + (how_many == 1 ? "y" : "ies") + $" of {trophy_name} to dropping list");
                        }
                        __result.Add(new KeyValuePair<GameObject, int>(TrophyBags.trophy_to_bag_map[trophy_name].Trophy, how_many));
                    }
                }
            }
        }
    }
}
