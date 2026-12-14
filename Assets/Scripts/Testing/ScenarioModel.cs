#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using IT.Core.Save;
using IT.Player.Persistence;

namespace IT.Testing
{
    // TS.1 R3 (DD3, owner-ruled 2026-12-14): ONE scenario = ONE JSON file under
    // <project>/TestScenarios/, selected by TestScenarios/active.txt (Editor only, OQ-2(b)).
    // JsonUtility-honest: no comments, no nulls for structs (hasP1 flags p1), missing fields
    // keep the defaults below. Reuses SaveGameDTO / PlayerStateDTO VERBATIM (G11/G12).
    // NO geometry and NO LevelConfig values (C-B; markers/doors/edges stay scene data).
    [Serializable]
    public class ScenarioFile
    {
        public ScenarioMeta meta = new ScenarioMeta();
        public ScenarioAssert assert = new ScenarioAssert();
        public ScenarioState state = new ScenarioState();
        public List<ScenarioRow> rows = new List<ScenarioRow>();   // carried to the outcome log; TS.2 displays them
    }

    [Serializable]
    public class ScenarioMeta
    {
        public string id = "";
        public string intent = "";
        public string bootPath = "direct";        // "direct" | "bootstrap" (OQ-7(b))
        public string startScene = "";            // the gameplay scene the scenario must land in
        public bool allowSameModelPads;           // DD11: downgrade same product+manufacturer to a warning
        public bool keepSandbox;                  // OQ-R1-4: opt-in — keep the sandbox across Plays
    }

    [Serializable]
    public class ScenarioAssert
    {
        public bool levelConfigPresent;
        public List<string> markers = new List<string>();   // SpawnMarker ids; "" = the default marker
        public int maxGamepads = -1;                         // -1 = no limit
    }

    [Serializable]
    public class ScenarioState
    {
        public int activeSlot;                    // 0 = not declared
        public string preferredPrimaryDevice = ""; // "" | "keyboard" | "gamepad"
        public List<ScenarioSlot> saveSlots = new List<ScenarioSlot>();   // written to the SANDBOX only
        public bool hasP1;                        // JsonUtility has no nullable struct
        public PlayerStateDTO p1;                 // applied policy-free (Restore Load) once P1 is seated
    }

    [Serializable]
    public class ScenarioSlot
    {
        public int slot;
        public SaveGameDTO save;
    }

    [Serializable]
    public class ScenarioRow
    {
        public string id = "";
        public string text = "";
        public List<string> expectTags = new List<string>();
    }
}
#endif
