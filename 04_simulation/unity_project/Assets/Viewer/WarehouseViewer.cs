using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using QF;

namespace QF.Viewer {
    public sealed partial class WarehouseViewer : MonoBehaviour {
        const float W=1360, H=820;
        static readonly Color Ink=C(0x192E39), Muted=C(0x4D6570), Paper=C(0xEFF3F2), White=Color.white,
            Line=C(0xCCDAD8), Teal=C(0x006C63), Mint=C(0x7AE6C0), Dark=C(0x122B39), Dim=C(0xAAC0C9),
            Amber=C(0xFFD477), Ice=C(0x83C5EF), Lavender=C(0xBCACEE);
        static Color C(int value) { return new Color((value>>16)/255f,((value>>8)&255)/255f,(value&255)/255f); }
        static readonly string[] PhaseNames={"Putaway","Picking","Refill"};
        static readonly int[] Speeds={1,4,16,64,256};
        [Serializable] class ScenarioInfo { public string scenario,stage; public int bestStep,peakDay,pickers; }
        string stageName;
        bool optimizedTwoWay,charging,twoStations,dedicated;
        int bestStep,peakDay=110,pickers;
        string dataRoot, dayInput="110", error="", query="";
        Dictionary<int,string> dates;
        Task<ViewerDay> loading;
        ViewerDay data;
        int day=110, phase=1, speed=1, robot=-1, rack=-1, order=-1, tray=-1;
        double tick;
        bool playing=true;
        GUIStyle label, field;
        Font font;
        Vector2 detailScroll;
        float zoom=1; Vector2 pan;
        static readonly Rect MapRect=new Rect(24,164,914,492);

#if UNITY_EDITOR_WIN
        [System.Runtime.InteropServices.DllImport("qf_traffic",CharSet=System.Runtime.InteropServices.CharSet.Unicode,ExactSpelling=true)]
        static extern void qf_set_viewer_data(string directory);
#endif
        void Start() {
            Application.runInBackground=true; Application.targetFrameRate=30;
            if(Camera.main==null) {
                var camera=new GameObject("Floor display").AddComponent<Camera>();
                camera.clearFlags=CameraClearFlags.SolidColor; camera.backgroundColor=Paper; camera.cullingMask=0;
            }
            try {
                dataRoot=Path.GetFullPath(Path.Combine(Application.dataPath,"../QFData"));
#if UNITY_EDITOR_WIN
                string selected=Environment.GetEnvironmentVariable("QF_VIEWER_STAGE") ?? "C";
                if(selected!="A" && selected!="B" && selected!="C") throw new ArgumentException("QF_VIEWER_STAGE must be A, B, or C");
                dataRoot=Path.GetFullPath(Path.Combine(Application.dataPath,"../../players",selected,"QFData"));
                qf_set_viewer_data(dataRoot);
#endif
                string plan=Path.Combine(dataRoot,"plan.json");
                var info=File.Exists(plan)?JsonUtility.FromJson<ScenarioInfo>(File.ReadAllText(plan)):new ScenarioInfo();
                string scenario=info.scenario;
                dedicated=scenario=="FAST_R99_dedicated_day" || scenario=="FAST_R99_dedicated_night";
                stageName=info.stage;
                if(dedicated) {bestStep=info.bestStep;peakDay=info.peakDay;}
                optimizedTwoWay=scenario=="FAST_R99_two_way_optimized";
                twoStations=scenario==Replay.TwoStationScenario || scenario=="FAST_R99_dedicated_night";
                charging=dedicated || twoStations || scenario==FleetBattery.Scenario;
                pickers=dedicated && info.pickers>0?info.pickers:(charging?6:12);
                dates=File.ReadLines(Path.Combine(dataRoot,"calendar.csv")).Skip(1).Select(l=>l.Split(','))
                    .ToDictionary(p=>int.Parse(p[0]),p=>p[1]);
                LoadDay(dates.ContainsKey(peakDay)?peakDay:dates.Keys.Min());
                var args=Environment.GetCommandLineArgs();
                int check=Array.IndexOf(args,"--qf-check-display");
                if(check>=0 && check+1<args.Length) StartCoroutine(CheckDisplay(Path.GetFullPath(args[check+1])));
                int fullscreen=Array.IndexOf(args,"--qf-check-fullscreen");
                if(fullscreen>=0 && fullscreen+1<args.Length)
                    StartCoroutine(CheckFullscreen(Path.GetFullPath(args[fullscreen+1])));
            } catch(Exception e) {error=e.Message;}
        }
        void LoadDay(int next) {
            if(loading!=null || dates==null || !dates.ContainsKey(next)) return;
            day=next; dayInput=next.ToString(); data=null; error=""; string date=dates[next];
            loading=Task.Run(()=>ViewerDay.Load(dataRoot,next,date,charging,twoStations,dedicated,pickers));
        }
        void Update() {
            if(loading!=null && loading.IsCompleted) {
                try {
                    data=loading.GetAwaiter().GetResult(); SetPhase(data.HasNight?2:1);
                    if(data.HasNight) Debug.Log($"QF night {stageName} day {day}: {data.Ends[2]} ticks, {data.Recording.Refill.Visits.Count} visits");
                    if(dedicated) Debug.Log($"QF verified day {day}: {data.Recording.Model.Racks.Length} racks, {data.AisleEnds.Length} aisles, {data.Recording.Day.VehicleCount} pickers, {data.Recording.BusyTicks} busy ticks; playback started");
                }
                catch(Exception e) {error=e.Message; Debug.LogException(e);}
                loading=null;
            }
            if(data!=null && playing) {
                tick=Math.Min(data.Ends[phase],tick+5*Time.unscaledDeltaTime*Speeds[speed]);
                if(tick>=data.Ends[phase]) playing=false;
            }
        }
        void SetPhase(int index) {
            phase=index; ClearSelection(); tick=0; playing=true;
            if(phase==1 && data.Recording.Day.Visits.Count>0)
                tick=Math.Min(data.Ends[phase],data.Recording.Day.Visits.Min(v=>v.Start)+75);
        }
        void ClearSelection(){ robot=rack=order=tray=-1; detailScroll=Vector2.zero; query=""; searchMessage=""; }
        void Seek(double target){tick=Math.Max(0,Math.Min(data.Ends[phase],target));}
        void SetDayInput() {
            int result;
            if(int.TryParse(dayInput,out result) && dates.ContainsKey(result)) LoadDay(result);
            else if(dates.ContainsValue(dayInput.Trim())) LoadDay(dates.First(p=>p.Value==dayInput.Trim()).Key);
            else error="Enter a day from 0 to 364 or a listed date (YYYY-MM-DD).";
        }
        static void Fill(Rect rect,Color color) {
            if(Event.current.type!=EventType.Repaint) return;
            GUI.color=color; GUI.DrawTexture(rect,Texture2D.whiteTexture); GUI.color=Color.white;
        }
        void Text(Rect rect,string text,int size,Color color,bool bold=false,TextAnchor anchor=TextAnchor.MiddleLeft) {
            if(Event.current.type!=EventType.Repaint) return;
            label.fontSize=size; label.fontStyle=bold?FontStyle.Bold:FontStyle.Normal;
            label.normal.textColor=color; label.alignment=anchor; GUI.Label(rect,text,label);
        }
        bool Button(Rect rect,string text,bool primary=false) {
            bool hover=rect.Contains(Event.current.mousePosition);
            Fill(rect,primary?(hover?C(0x008577):Teal):(hover?C(0xDAE9E7):C(0xE6EFED)));
            Text(rect,text,15,primary?White:Ink,true,TextAnchor.MiddleCenter);
            return GUI.Button(rect,GUIContent.none,GUIStyle.none);
        }
        void OnGUI() {
            if(label==null) {
                font=Font.CreateDynamicFontFromOSFont(new[]{"Arial","Segoe UI"},18);
                label=new GUIStyle(GUIStyle.none){font=font,clipping=TextClipping.Clip};
                field=new GUIStyle(GUI.skin.textField){font=font,fontSize=15,alignment=TextAnchor.MiddleLeft};
            }
            float scale=Math.Min(Screen.width/W,Screen.height/H);
            var old=GUI.matrix;
            Fill(new Rect(0,0,Screen.width,Screen.height),Paper);
            GUI.matrix=Matrix4x4.TRS(new Vector3((Screen.width-W*scale)/2,(Screen.height-H*scale)/2,0),Quaternion.identity,new Vector3(scale,scale,1));
            Header();
            if(data!=null) { DrawMap(); Sidebar(); Controls(); }
            else {
                Text(new Rect(36,175,1260,60),loading!=null?"Computing robot routes and cabinet events for the day…":error,20,Ink,true);
                if(loading==null && dates!=null && Button(new Rect(36,248,120,40),"Reload")) LoadDay(day);
            }
            GUI.matrix=old;
        }
        void Header() {
            Fill(new Rect(0,0,W,82),Dark);
            Fill(new Rect(24,20,46,42),Mint);
            Text(new Rect(24,20,46,42),"QF",21,Dark,true,TextAnchor.MiddleCenter);
            Text(new Rect(86,12,330,37),"Warehouse dispatch",27,White,true);
            string layout="Stage 5";
            if(data!=null && data.Recording.Model.RowEnds!=null)
                layout=data.Recording.Model.Bidirectional?(optimizedTwoWay?"Two-way aisles · Alternating optimization":"8 two-way aisles"):data.AisleEnds.Length==8?"Round 2 · Optimized 8-aisle layout":"9-aisle reference";
            if(charging) layout="Two-way aisles · 6 robots with charging";
            if(twoStations) layout="6 robots · Two night stations";
            if(dedicated) layout="Stage "+stageName+" · "+pickers+" pickers · Best step "+bestStep;
            Text(new Rect(88,49,550,22),"FAST_R99  /  "+layout+"  ·  Warehouse replay",14,Dim);
            Text(new Rect(545,21,270,40),dates==null?"":dates[day]+"   ·   D"+day.ToString("D3"),18,Mint,true,TextAnchor.MiddleRight);
            GUI.enabled=dates!=null && loading==null;
            if(Button(new Rect(830,22,43,36),"‹") && day>0) LoadDay(day-1);
            Text(new Rect(882,2,150,18),"Day / date",12,Dim);
            GUI.SetNextControlName("day");
            dayInput=GUI.TextField(new Rect(882,22,118,36),dayInput,12,field);
            if(Button(new Rect(1007,22,73,36),"Load") || Enter("day")) SetDayInput();
            if(Button(new Rect(1087,22,43,36),"›") && day<364) LoadDay(day+1);
            if(Button(new Rect(1142,22,98,36),"Peak day")) LoadDay(peakDay);
            GUI.enabled=true;
            if(Button(new Rect(1254,22,82,36),"Exit")) {
#if UNITY_EDITOR
                UnityEditor.EditorApplication.isPlaying=false;
#else
                Application.Quit();
#endif
            }
        }
        static bool Enter(string name) {
            var e=Event.current;
            if(e.type!=EventType.KeyDown || (e.keyCode!=KeyCode.Return && e.keyCode!=KeyCode.KeypadEnter)
                || GUI.GetNameOfFocusedControl()!=name) return false;
            e.Use(); return true;
        }
        void Controls() {
            Fill(new Rect(24,673,1312,128),White);
            Text(new Rect(42,682,195,34),ViewerDay.WallTime(tick,phase),24,Ink,true);
            for(int i=0;i<3;i++) if((!dedicated || i==1 || (i==2 && data.HasNight)) && Button(new Rect(233+i*106,685,102,32),PhaseNames[i],phase==i)) SetPhase(i);
            Text(new Rect(565,687,350,28),error.Length>0?error:(phase==0?"18:00 previous day · Initial full-stock test":phase==1?"Orders open at 10:00 and close at 18:00":"18:00 close · Refill in place"),14,Muted);
            Text(new Rect(980,687,55,28),"Speed",14,Muted);
            for(int i=0;i<Speeds.Length;i++) if(Button(new Rect(1030+i*58,685,54,32),Speeds[i]+"×",speed==i)) speed=i;
            if(Button(new Rect(42,735,93,38),playing?"Pause":"Play",true)) {if(tick>=data.Ends[phase]) tick=0; playing=!playing;}
            if(Button(new Rect(141,735,68,38),"Start")) {Seek(0);playing=false;}
            if(Button(new Rect(215,735,68,38),"+1 s")) {Seek(tick+5);playing=false;}
            float t=GUI.HorizontalSlider(new Rect(311,748,990,22),(float)tick,0,Math.Max(1,data.Ends[phase]));
            if(Math.Abs(t-tick)>.03) { Seek(t); playing=false; }
            Text(new Rect(311,765,200,24),ViewerDay.WallTime(0,phase),12,Muted);
            Text(new Rect(1100,765,201,24),ViewerDay.WallTime(data.Ends[phase],phase),12,Muted,false,TextAnchor.MiddleRight);
        }
    }
}
