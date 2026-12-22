using System;
using System.Linq;
using UnityEngine;
using QF;

namespace QF.Viewer {
    public sealed partial class WarehouseViewer {
        const float SX=956, SW=380;
        string searchMessage="";
        void Sidebar() {
            var p=data.Phases[phase];
            int active=Enumerable.Range(0,p.VehicleCount).Count(i=>p.Segment(i,tick)!=null);
            Fill(new Rect(SX,99,SW,557),White);
            Text(new Rect(SX+18,108,SW-36,34),"Operations",22,Ink,true);
            int completed, total;
            if(phase==1) {
                completed=data.Recording.Packing.Values.Count(v=>v.End<=tick); total=data.Orders.Count;
            } else {
                completed=p.Visits.Count(v=>v.Reset<=tick); total=p.Visits.Count;
            }
            Stat(SX+18,phase==1?"Orders ready":"Cabinet cycles",completed+" / "+total);
            Stat(SX+191,"Robots on road",active+" / "+p.VehicleCount);
            float progress=total==0?0:completed/(float)total;
            Fill(new Rect(SX+18,217,344,4),Line); Fill(new Rect(SX+18,217,344*progress,4),Teal);
            Text(new Rect(SX+18,229,335,26),phase==1?"Picking fleet   ·   Geek+ S20C":"Refill fleet   ·   Mecalux AMR 100 Box",15,Muted,true);
            int rowHeight=p.Battery==null?28:58;
            int offset=Math.Max(0,((p.VehicleCount+5)/6)*rowHeight-58);
            for(int i=0;i<p.VehicleCount;i++) {
                Rect b=new Rect(SX+18+(i%6)*58,260+(i/6)*rowHeight,53,p.Battery==null?24:54);
                bool road=p.Segment(i,tick)!=null;
                Fill(b,i==robot?Teal:road?C(0xFFEBBF):Paper);
                Color foreground=i==robot?White:Ink;
                Text(new Rect(b.x,b.y,b.width,24),VehicleName(i),13,foreground,true,TextAnchor.MiddleCenter);
                if(p.Battery!=null) {
                    double percent=p.Battery.Percent(i,tick,out _);
                    Text(new Rect(b.x,b.y+20,b.width,23),percent.ToString("0.0")+"%",13,foreground,true,TextAnchor.MiddleCenter);
                    var gauge=new Rect(b.x+4,b.y+46,b.width-8,4);
                    Fill(gauge,Line);
                    gauge.width*=(float)(percent/100);
                    Fill(gauge,percent<20?C(0xBA5818):i==robot?Mint:Teal);
                }
                if(GUI.Button(b,GUIContent.none,GUIStyle.none)){ClearSelection();robot=i;}
            }
            Fill(new Rect(SX+18,322+offset,344,1),Line);
            if(phase==1) {
                GUI.SetNextControlName("order");
                query=GUI.TextField(new Rect(SX+18,332+offset,165,29),query,12,field);
                if(query.Length==0 && GUI.GetNameOfFocusedControl()!="order")
                    Text(new Rect(SX+25,332+offset,146,29),"Enter order ID",14,White);
                if(Button(new Rect(SX+190,332+offset,90,29),"Find order") || Enter("order")) {
                    int id;
                    if(int.TryParse(query,out id) && data.Orders.ContainsKey(id)) {ClearSelection();order=id;query=id.ToString();searchMessage="";}
                    else searchMessage="Order not found for this day";
                }
            }
            if(Button(new Rect(SX+286,332+offset,75,29),"Overview")) {ClearSelection();searchMessage="";}
            if(searchMessage!="" && phase==1 && order<0) Text(new Rect(SX+18,360+offset,340,20),searchMessage,12,Teal);
            var viewport=new Rect(SX+14,382+offset,SW-28,259-offset);
            float content=252;
            if(rack>=0 && data.RackTrays.ContainsKey(rack)) content=125+28*data.RackTrays[rack].Length;
            if(tray>=0) content=data.RackTypes[rack]=="A"?343:300;
            if(order>=0) {ReplayVisit[] vs;if(data.OrderVisits.TryGetValue(order,out vs)) content=180+vs.Length*30;}
            if(robot<0 && rack<0 && order<0) content=phase==1?540:420;
            detailScroll=GUI.BeginScrollView(viewport,detailScroll,new Rect(0,0,320,content));
            if(robot>=0) RobotDetail(); else if(rack>=0) RackDetail(); else if(order>=0) OrderDetail(); else Overview();
            GUI.EndScrollView();
        }
        void Stat(float x,string name,string value) {
            Text(new Rect(x,144,167,24),name,14,Muted); Text(new Rect(x,167,172,43),value,23,Ink,true);
        }
        void Heading(string s){Text(new Rect(4,0,314,32),s,19,Ink,true);}
        void Row(float y,string key,string value) {
            Text(new Rect(4,y,139,24),key,14,Muted); Text(new Rect(145,y,176,24),value,14,Ink,true);
        }
        bool Link(float y,string text) { return Button(new Rect(4,y,309,25),text); }
        void Overview() {
            var p=data.Phases[phase];
            if(phase!=1) {
                Heading(phase==0?"Tray putaway":"End-of-day refill");
                var recent=p.Visits.Where(v=>v.Transfer<=tick).OrderByDescending(v=>v.Transfer).Take(10).ToArray();
                if(phase==2 && twoStations) {
                    Row(35,"Night shift","2 stations · 6 robots");
                    int finish=p.Visits.Select(v=>Math.Max(v.Reset,v.Return)).DefaultIfEmpty(0).Max();
                    Row(62,"Refill complete",ViewerDay.WallTime(finish,phase));
                } else {
                    Row(35,"Handoff","Check-in and tray transfer"); Row(62,"Fleet","6 refill robots");
                }
                Text(new Rect(4,92,310,25),"Recent tray transfers",15,Muted,true);
                for(int i=0;i<recent.Length;i++) {var v=recent[i]; if(Link(121+i*28,VehicleName(v.Vehicle)+"   ·   Cabinet "+v.Rack+"   ·   "+(v.Retrieve?"Retrieve":"Put away")+" T"+v.Tray)){ClearSelection();rack=v.Rack;tray=v.Tray;}}
                return;
            }
            Heading("Order status");
            var list=data.Recording.Model.Orders;
            Row(35,"Orders received",list.Count(o=>o.Release<=tick)+" / "+list.Count);
            Row(61,"Queued / bagging",list.Count(o=>data.OrderState(o,tick)=="Awaiting bagging")+" / "+list.Count(o=>data.OrderState(o,tick)=="Bagging"));
            var recentOrders=list.Where(o=>o.Release<=tick).OrderByDescending(o=>o.Release).Take(12).ToArray();
            var finished=list.Where(o=>data.Recording.Packing.ContainsKey(o.Id) && data.Recording.Packing[o.Id].End<=tick).ToArray();
            int four=finished.Count(o=>data.Recording.Packing[o.Id].End-o.Release<=1200);
            int five=finished.Count(o=>data.Recording.Packing[o.Id].End-o.Release<=1500);
            Row(87,"Ready in 4 / 5 min",four+" / "+five+" orders");
            Text(new Rect(4,118,310,24),"Recent orders",15,Muted,true);
            for(int i=0;i<recentOrders.Length;i++) {var o=recentOrders[i];if(Link(147+28*i,"#"+o.Id+"     "+o.Units+" units     "+data.OrderState(o,tick))){ClearSelection();order=o.Id;}}
        }
        void RobotDetail() {
            var p=data.Phases[phase]; Heading(VehicleName(robot)+"  /  "+(phase==1?"Picker":"Refill robot"));
            var m=p.Segment(robot,tick);
            var visits=p.Visits.Where(v=>v.Vehicle==robot && v.Dispatch<=tick && tick<v.Return).OrderBy(v=>v.Transfer).ToArray();
            var stop=visits.FirstOrDefault(v=>tick<v.Clear)??visits.LastOrDefault();
            string state=m==null?(stop==null?"At handoff":"Awaiting dispatch"):m.A.Distance(m.B)>0?"Driving":Math.Abs(m.Turn)>0?"Turning":"Docked in lift bay";
            if(p.Battery!=null) {
                string batteryState;
                double percent=p.Battery.Percent(robot,tick,out batteryState);
                Row(36,"Battery",percent.ToString("0.00")+"%   ·   "+batteryState);
                Row(63,"Robot status",state);
            } else Row(36,"Robot status",state);
            if(m!=null) {var point=m.At(tick); Row(p.Battery==null?63:90,"Position (m)",point.X.ToString("0.00")+" , "+point.Y.ToString("0.00"));}
            if(stop==null) return;
            float offset=p.Battery==null?0:26;
            Row(90+offset,"Trip task",stop.Order>=0?"Order #"+stop.Order:stop.Retrieve?"Retrieve tray":"Transport tray");
            Row(117+offset,"Target / last stop","Cabinet "+stop.Rack+"  ·  T"+stop.Tray);
            Row(144+offset,"Return to handoff",ViewerDay.WallTime(stop.Return,phase));
            if(Link(178+offset,"View cabinet "+stop.Rack)){ClearSelection();rack=stop.Rack;tray=stop.Tray;}
            if(stop.Order>=0 && Link(209+offset,"View order #"+stop.Order)){ClearSelection();order=stop.Order;}
        }
        void RackDetail() {
            var cabinet=data.Recording.Model.Racks[rack];
            Heading("Cabinet "+rack+"   /   "+ZoneName(cabinet.Row)+" · Type "+data.RackTypes[rack]);
            Row(34,"Location","L"+(cabinet.Row+1).ToString("00")+" · Col. "+cabinet.Col);
            var visit=data.Phases[phase].Visits.FirstOrDefault(v=>v.Rack==rack && v.PrepStart<=tick && tick<v.Reset);
            Row(59,"Lift status",visit==null?"Idle":visit.CabinetState(tick));
            Tray[] shelves;
            if(!data.RackTrays.TryGetValue(rack,out shelves)) shelves=new Tray[0];
            if(tray<0) {
                Text(new Rect(4,91,300,24),"Level / tray ID / status",15,Muted,true);
                for(int i=0;i<shelves.Length;i++) {
                    var t=shelves[i];string present=data.Present(t.Id,phase,tick)?"In cabinet":"Out";
                    if(Link(121+28*i,data.Levels[t.Id]+"      T"+t.Id+"      "+present)){tray=t.Id;detailScroll=Vector2.zero;}
                }
            } else {
                if(Link(89,"‹   Cabinet levels")){tray=-1;return;}
                int cols,rows;
                switch(data.RackTypes[rack]) {case "A":cols=4;rows=4;break;case "B":cols=4;rows=2;break;
                    case "C":cols=2;rows=3;break;case "D":cols=2;rows=2;break;default:cols=2;rows=1;break;}
                Text(new Rect(4,124,312,26),"T"+tray+"   ·   Level "+data.Levels[tray]+"   ·   "+(data.Present(tray,phase,tick)?"In cabinet":"Out"),16,Ink,true);
                if(!data.Cells.TryGetValue(tray,out var cells)) cells=Array.Empty<string>();
                for(int i=0;i<cols*rows;i++) {
                    var b=new Rect(4+i%cols*(310f/cols),160+i/cols*43,310f/cols-3,40);
                    bool full=i<cells.Length && data.HasCell(tray,i,phase,tick);
                    Fill(b,full?C(0xD4EFE3):Paper);
                    Text(b,full?cells[i]:"—",14,full?Teal:Muted,true,TextAnchor.MiddleCenter);
                }
            }
        }
        void OrderDetail() {
            var o=data.Orders[order];Heading("Order #"+o.Id+"    "+data.OrderState(o,tick));
            Row(35,"Placed / units",ViewerDay.WallTime(o.Release,1)+"   /   "+o.Units+" units");
            Row(61,"Assembled",tick>=o.Last && o.Missing==0?ViewerDay.WallTime(o.Last,1):"Awaiting items");
            PackTime pack;
            Row(87,"Bagged and ready",data.Recording.Packing.TryGetValue(order,out pack) && tick>=pack.End?ViewerDay.WallTime(pack.End,1):"Pending");
            Row(113,"Ready deadline",ViewerDay.WallTime(o.Release+(30-o.Delivery)*300,1));
            ReplayVisit[] vs;
            if(!data.OrderVisits.TryGetValue(order,out vs)) return;
            Text(new Rect(4,141,313,25),"Picking trips for this order",15,Muted,true);
            for(int i=0;i<vs.Length;i++){var v=vs[i];
                string state=tick<v.Dispatch?"Pending":tick<v.Transfer?"Picking":tick<v.Return?"Picked":"Delivered";
                if(Link(172+i*29,VehicleName(v.Vehicle)+"   ·   Cabinet "+v.Rack+"   ·   "+v.Units+" units   ·   "+state)){ClearSelection();robot=v.Vehicle;}
            }
        }
    }
}
