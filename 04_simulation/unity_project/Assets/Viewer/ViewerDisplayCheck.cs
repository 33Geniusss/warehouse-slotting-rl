using System;
using System.Collections;
using System.IO;
using System.Linq;
using UnityEngine;

namespace QF.Viewer {
    public sealed partial class WarehouseViewer {
        // Check actual rendered pixels against the frozen metre-space pose, even
        // while the selected robot rotates in place and its centre must stay fixed.
        IEnumerator CheckFullscreen(string output) {
            Directory.CreateDirectory(output);
            while(loading!=null) yield return null;
            if(data==null) {Debug.LogError(error);Application.Quit(2);yield break;}
            playing=false;
            SetPhase(1); playing=false;
            var fleet=data.Phases[1];
            var visit=fleet.Visits.First(v=>{
                var m=fleet.Segment(v.Vehicle,v.Dock-.5);
                if(m==null || Math.Abs(m.B.Y-m.A.Y)<1.8) return false;
                var prev=fleet.Segment(v.Vehicle,m.Start-.5);
                return prev!=null && Math.Abs(prev.Turn)>1.5 && Math.Abs(prev.A.X-EastLimit/2)<10;
            });
            robot=visit.Vehicle;
            var drive=fleet.Segment(robot,visit.Dock-.5);
            var turn=fleet.Segment(robot,drive.Start-.5);
            zoom=3;pan=Vector2.zero;
            pan=MapRect.size/2-MapPoint(turn.A.X,turn.A.Y);ClampPan();
            var desktop=Screen.currentResolution;
            bool failed=false;
            for(int mode=0;mode<3;mode++) {
                bool full=mode==1;
                int w=full?desktop.width:mode==0?1000:1200;
                int h=full?desktop.height:mode==0?700:650;
                Screen.SetResolution(w,h,full?FullScreenMode.FullScreenWindow:FullScreenMode.Windowed);
                for(int i=0;i<120 && (Screen.width!=w || Screen.height!=h || Screen.fullScreen!=full);i++) yield return null;
                if(Screen.width!=w || Screen.height!=h || Screen.fullScreen!=full) {
                    Debug.LogError("Display mode did not settle: "+Screen.width+"x"+Screen.height+" full="+Screen.fullScreen);
                    Application.Quit(6);yield break;
                }
                foreach(double time in new[]{turn.Start+.20*(turn.End-turn.Start),turn.Start+.65*(turn.End-turn.Start),
                                             drive.Start+.4*(drive.End-drive.Start)}) {
                    Seek(time);
                    yield return new WaitForEndOfFrame();
                    var m=fleet.Segment(robot,tick);
                    var pos=m.At(tick);
                    var centre=MapRect.position+MapPoint(pos.X,pos.Y);
                    float scale=Math.Min(Screen.width/W,Screen.height/H);
                    var pixel=centre*scale+new Vector2((Screen.width-W*scale)/2,(Screen.height-H*scale)/2);
                    float heading=(float)(m.Heading+m.Turn*(tick-m.Start)/(m.End-m.Start));
                    var side=new Vector2(Mathf.Sin(heading),Mathf.Cos(heading))*Metres*scale*.15f;
                    var frame=ScreenCapture.CaptureScreenshotAsTexture();
                    bool aligned=true;
                    foreach(var point in new[]{pixel,pixel+side,pixel-side}) {
                        Color32 c=frame.GetPixel(Mathf.FloorToInt(point.x),frame.height-1-Mathf.FloorToInt(point.y));
                        if(Math.Abs(c.r-255)>8 || Math.Abs(c.g-212)>8 || Math.Abs(c.b-119)>8) aligned=false;
                    }
                    Debug.Log("QF pose pixels "+Screen.width+"x"+Screen.height+" full="+full+" tick="+time+" aligned="+aligned);
                    if(m==drive || !aligned) File.WriteAllBytes(Path.Combine(output,"mode-"+mode+"-tick-"+(int)time+".png"),frame.EncodeToPNG());
                    UnityEngine.Object.Destroy(frame);
                    failed|=!aligned;
                }
            }
            if(failed) Debug.LogError("Robot pixels diverged from replay position");
            else Debug.Log("QF fullscreen pose checks passed");
            Application.Quit(failed?5:0);
        }
        // Opt-in player smoke test. Render through the ordinary OnGUI pass.
        IEnumerator CheckDisplay(string output) {
            Directory.CreateDirectory(output);
            while(loading!=null) yield return null;
            if(data==null) {Debug.LogError(error);Application.Quit(2);yield break;}
            playing=false;
            if(data.HasNight) {
                SetPhase(2); playing=false; Seek(data.Phases[2].Visits[0].Dock);
                yield return Snapshot(output,"refill");
            }
            SetPhase(1); playing=false;
            var dayPhase=data.Phases[1];
            int busy=Enumerable.Range(1,500).Select(i=>i*265)
                .OrderByDescending(t=>Enumerable.Range(0,dayPhase.VehicleCount).Count(id=>dayPhase.Segment(id,t)!=null)).First();
            Seek(busy);
            robot=Enumerable.Range(0,dayPhase.VehicleCount).First(id=>dayPhase.Segment(id,tick)!=null);
            yield return Snapshot(output,"day-fleet");
            if(dayPhase.Battery!=null) {
                if(dayPhase.VehicleCount!=pickers) throw new InvalidDataException("Unexpected picker count");
                var visitOnCharge=dayPhase.Visits.First(v=>{
                    dayPhase.Battery.Percent(v.Vehicle,v.Return+155,out string state);
                    return state=="Charging";
                });
                robot=visitOnCharge.Vehicle;
                Seek(visitOnCharge.Return+155);
                yield return Snapshot(output,"charging");
            }
            if(data.Recording.Model.Bidirectional) {
                var crossing=dayPhase.Visits.First(v=>{
                    var m=dayPhase.Segment(v.Vehicle,v.Dock-.5);
                    return m!=null && Math.Abs(m.B.Y-m.A.Y)>1.8;
                });
                var ingress=dayPhase.Segment(crossing.Vehicle,crossing.Dock-.5);
                robot=crossing.Vehicle;
                Seek(ingress.Start+.22*(ingress.End-ingress.Start));
                zoom=3; pan=Vector2.zero;
                pan=MapRect.size/2-MapPoint(ingress.A.X,ingress.A.Y); ClampPan();
                yield return Snapshot(output,"cross-aisle-dock");
                zoom=1;pan=Vector2.zero;
            }
            var visit=dayPhase.Visits.First(v=>v.Second>=0 && data.Recording.Packing.ContainsKey(v.Order)); rack=visit.Rack;tray=visit.Tray;robot=-1;
            Seek(visit.Transfer); Zoom(1.4f,MapRect.size/2);
            if(data.HasCell(tray,visit.First,1,tick)||data.HasCell(tray,visit.Second,1,tick)) {
                Debug.LogError("Two-cell handoff not reflected in viewer");Application.Quit(3);yield break;
            }
            yield return Snapshot(output,"tray-after-drop");
            ClearSelection(); order=visit.Order; Seek(data.Recording.Packing[order].End);
            yield return Snapshot(output,"order-ready");
            if(!dedicated) foreach(int index in new[]{0,2}) {
                SetPhase(index); playing=false; Seek(data.Phases[index].Visits[0].Dock);
                yield return Snapshot(output,index==0?"installation":"refill");
            }
            dayInput=dates[364];SetDayInput();while(loading!=null)yield return null;
            if(data==null || day!=364 || data.Date!=dates[day]) {Debug.LogError("Date change failed");Application.Quit(4);yield break;}
            Seek(data.Ends[1]);playing=false;
            yield return Snapshot(output,"last-day");
            Debug.Log("QF viewer display checks passed"); Application.Quit(0);
        }
        IEnumerator Snapshot(string output,string name) {
            yield return new WaitForEndOfFrame();
            string path=Path.Combine(output,name+".png");
            ScreenCapture.CaptureScreenshot(path);
            for(int i=0;i<180 && !File.Exists(path);i++) yield return null;
            if(!File.Exists(path)) {Debug.LogError("Screenshot failed: "+name);Application.Quit(5);}
            yield return null;
        }
    }
}
