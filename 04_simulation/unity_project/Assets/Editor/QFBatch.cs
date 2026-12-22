using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

public static class QFBatch {
    public static void Run() {
        try { QF.Entry.Execute(Environment.GetCommandLineArgs()); EditorApplication.Exit(0); }
        catch(Exception error) { Debug.LogException(error); EditorApplication.Exit(1); }
    }

    [Serializable]
    private class Plan {
        public string scenario;
        public int seed;
        public int[] days;
    }

    [Serializable]
    private class Receipt {
        public string editorVersion, platform, scenario;
        public bool batchMode, repeatedPeak;
        public int seed;
        public int[] days;
    }

    private static string Argument(string name) {
        string[] args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, name);
        if (index < 0 || index + 1 == args.Length)
            throw new ArgumentException("Missing " + name);
        return Path.GetFullPath(args[index + 1]);
    }

    // One Editor session runs all requested dates. Each day gets fresh inventory,
    // traffic reservations and random inputs fixed by the prepared Casework order data.
    public static void RunFrozen() {
        try {
            string input = Argument("--qf-input"), output = Argument("--qf-output");
            Plan plan = JsonUtility.FromJson<Plan>(File.ReadAllText(Path.Combine(input, "plan.json")));
            bool twoStations=plan!=null && plan.scenario==QF.Replay.TwoStationScenario;
            bool charging=twoStations || (plan!=null && plan.scenario==QF.FleetBattery.Scenario);
            if (plan == null || (!charging && plan.scenario != "FAST_R99_stage5" && plan.scenario != "FAST_R99_compact8_optimized" && plan.scenario != "FAST_R99_two_way_optimized") || plan.seed != 6202 ||
                plan.days == null || plan.days.Length == 0 ||
                plan.days.Any(d => d < 0 || d >= 365) ||
                plan.days.Distinct().Count() != plan.days.Length)
                throw new InvalidDataException("Invalid frozen replay plan");
            Directory.CreateDirectory(output);
            QF.Checks.Run();
            Action<int> runDay = day => {
                string name = "day_" + day.ToString("D3");
                string source = Path.Combine(input, name);
                QF.Replay.Run(source, Path.Combine(output, name), charging?6:12, 6, 2, 30, 0.2, 4, true, 2,charging:charging,twoStations:twoStations);
                if (day == 110)
                    QF.Replay.Run(source, Path.Combine(output, "repeat_110"), charging?6:12, 6, 2, 30, 0.2, 4, true, 2,charging:charging,twoStations:twoStations);
            };
            if(plan.scenario!="FAST_R99_stage5")
                Parallel.ForEach(plan.days,new ParallelOptions{MaxDegreeOfParallelism=4},runDay);
            else
                foreach(int day in plan.days) runDay(day);
            var receipt = new Receipt {
                editorVersion = Application.unityVersion, platform = Application.platform.ToString(),
                batchMode = Application.isBatchMode, days = plan.days, seed = plan.seed, scenario = plan.scenario,
                repeatedPeak = plan.days.Contains(110)
            };
            File.WriteAllText(Path.Combine(output, "editor-receipt.json"), JsonUtility.ToJson(receipt, true));
            Debug.Log("QF frozen replay completed for " + plan.days.Length + " operating days");
            EditorApplication.Exit(0);
        } catch (Exception error) { Debug.LogException(error); EditorApplication.Exit(1); }
    }
}
