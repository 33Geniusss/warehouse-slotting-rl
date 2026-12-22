using System;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;
using QF;

namespace QF.Viewer {
    public sealed partial class WarehouseViewer {
        Vector2 dragStart, dragPan;
        bool dragging;
        readonly HashSet<int> servicing=new HashSet<int>();
        const float RowPitch=4.42f;
        float FloorHeight {get {return data.AisleEnds.Length*RowPitch;}}
        float EastLimit {get {return (float)data.AisleEnds.Max();}}
        float Metres { get {return Math.Min((MapRect.width-96)/(EastLimit+6),(MapRect.height-68)/FloorHeight)*zoom;} }
        Vector2 MapPoint(double x,double y) {
            return new Vector2(MapRect.width*.5f+((float)x-EastLimit/2+.9f)*Metres,
                MapRect.height*.5f-((float)y-(FloorHeight-RowPitch)/2)*Metres)+pan;
        }
        Rect FloorBox(float x,float y,float w,float h) {
            var c=MapPoint(x,y); return new Rect(c.x-w*Metres/2,c.y-h*Metres/2,w*Metres,h*Metres);
        }
        Rect Cabinet(Rack r) {
            return FloorBox(1.904f+(r.Col-1)*2.008f,r.Row*RowPitch+r.Side*1.555f,2.008f,1.310f);
        }
        static Color Zone(string zone) { return zone=="Ambient"?C(0x83B9A0):zone=="Chilled"?Ice:Lavender; }
        string ZoneName(int row) { return data.Zones[row]=="Ambient"?"Ambient":data.Zones[row]=="Chilled"?"Chilled":"Frozen"; }
        // Rasterize rotated rectangles in the same local map space used for racks,
        // hit tests and labels. The dashboard applies its screen transform once.
        static void MapRectangle(Vector2 center,Vector2 direction,float length,float width,Color color) {
            if(Event.current.type!=EventType.Repaint) return;
            float dx=direction.x,dy=direction.y;
            float halfX=(Mathf.Abs(dx)*length+Mathf.Abs(dy)*width)*.5f;
            float halfY=(Mathf.Abs(dy)*length+Mathf.Abs(dx)*width)*.5f;
            if(Mathf.Abs(dx)<.0001f || Mathf.Abs(dy)<.0001f) {
                Fill(new Rect(center.x-halfX,center.y-halfY,2*halfX,2*halfY),color);
                return;
            }
            float scale=Mathf.Min(Screen.width/W,Screen.height/H);
            int bands=Mathf.Max(1,Mathf.CeilToInt(2*halfY*scale));
            float height=2*halfY/bands;
            for(int i=0;i<bands;i++) {
                float bottom=-halfY+i*height, y=bottom+.5f*height;
                // Horizontal intersections of the two pairs of parallel edges.
                float along=-dy*y/dx, across=dx*y/dy;
                float spanAlong=length/(2*Mathf.Abs(dx)), spanAcross=width/(2*Mathf.Abs(dy));
                float left=Mathf.Max(along-spanAlong,across-spanAcross);
                float right=Mathf.Min(along+spanAlong,across+spanAcross);
                if(right>left) Fill(new Rect(center.x+left,center.y+bottom,right-left,height),color);
            }
        }
        static void Stroke(Vector2 a,Vector2 b,float width,Color color) {
            Vector2 delta=b-a;
            float length=delta.magnitude;
            if(length>.0001f) MapRectangle((a+b)*.5f,delta/length,length,width,color);
        }
        void DrawMap() {
            Fill(new Rect(24,99,914,65),White);
            Text(new Rect(42,105,240,32),"Warehouse floor",22,Ink,true);
            Text(new Rect(43,136,395,22),data.Recording.Model.Racks.Length+" cabinets   /   "+data.AisleEnds.Length+(data.Recording.Model.Bidirectional?" two-way aisles":" one-way aisles")+"   /   3 zones",14,Muted);
            float lx=435;
            for(int i=0;i<3;i++) {
                string zone=i==0?"Ambient":i==1?"Chilled":"Frozen";
                Fill(new Rect(lx,126,10,10),Zone(zone)); Text(new Rect(lx+16,115,67,30),ZoneName(Array.IndexOf(data.Zones,zone)),14,Muted); lx+=83;
            }
            if(Button(new Rect(698,115,41,31),"−")) Zoom(.8f,MapRect.size/2);
            if(Button(new Rect(744,115,41,31),"+")) Zoom(1.25f,MapRect.size/2);
            if(Button(new Rect(792,115,128,31),"Fit map")) {zoom=1;pan=Vector2.zero;}
            GUI.BeginGroup(MapRect);
            var area=new Rect(0,0,MapRect.width,MapRect.height); Fill(area,Dark);
            var p=data.Phases[phase];
            servicing.Clear();
            foreach(var v in p.Visits) if(tick>=v.PrepStart && tick<v.Reset) servicing.Add(v.Rack);
            for(int i=0;i<data.AisleEnds.Length;i++) {
                float cy=i*RowPitch;
                float end=(float)data.AisleEnds[i];
                Fill(FloorBox(end/2,cy,end+1.8f,1.8f),C(0x304754));
                Fill(FloorBox((end+EastLimit)/2,cy,EastLimit-end+1.8f,RowPitch),C(0x304754));
                for(int j=0;4+j*7<end-1;j++) {
                    bool both=data.Recording.Model.Bidirectional;
                    for(int k=0;k<(both?2:1);k++) {
                        float dir=both?(k==0?1:-1):(i%2==0?1:-1);
                        Vector2 at=MapPoint(4+j*7,both?cy-dir*.38f:cy);
                        Stroke(at-new Vector2(dir*4,-2),at,1,C(0x869CA4));
                        Stroke(at-new Vector2(dir*4,2),at,1,C(0x869CA4));
                    }
                }
                Vector2 row=MapPoint(-3.6,cy);
                Text(new Rect(row.x-43,row.y-9,56,18),"L"+(i+1).ToString("00"),12,Dim,true);
            }
            Fill(FloorBox(0,(FloorHeight-RowPitch)/2,1.8f,FloorHeight),C(0x304754));
            foreach(var r in data.Recording.Model.Racks) {
                Rect box=Cabinet(r); box.width-=1; box.height-=1;
                Fill(box,r.Id==rack?Amber:servicing.Contains(r.Id)?Mint:Zone(r.Zone));
                if(data.Recording.Model.Bidirectional) {
                    Fill(FloorBox(1.904f+(r.Col-1)*2.008f,r.Row*RowPitch+r.Side*1.455f,1.008f,1.110f),Dark);
                } else {
                    float lip=Math.Min(3,box.height*.25f);
                    Fill(new Rect(box.center.x-box.width*.20f,r.Side>0?box.yMax-lip:box.y,box.width*.40f,lip),Dark);
                }
            }
            Vector2 gate=MapPoint(-1.7,3*RowPitch);
            Fill(new Rect(gate.x-4,gate.y-4,8,8),White);
            Text(new Rect(gate.x-101,gate.y+7,98,20),"Handoff",13,White,true,TextAnchor.MiddleRight);
            if(robot>=0) DrawTrail(robot);
            for(int i=0;i<p.VehicleCount;i++) {
                var m=p.Segment(i,tick); if(m==null) continue;
                var pos=m.At(tick); var at=MapPoint(pos.X,pos.Y);
                float angle=(float)(m.Heading+m.Turn*(tick-m.Start)/(m.End-m.Start));
                Vector2 forward=new Vector2(Mathf.Cos(angle),-Mathf.Sin(angle));
                float l=(phase==1?.65f:.78f)*Metres, w=(phase==1?.6f:.64f)*Metres;
                if(i==robot) MapRectangle(at,forward,l+2,w+2,White);
                MapRectangle(at,forward,l,w,phase==1?Amber:Mint);
                MapRectangle(at+forward*(l/2-1),forward,2,w,Dark);
                if(i==robot || zoom>1.8f) Text(new Rect(at.x+9,at.y-16,48,16),VehicleName(i),12,White,true);
            }
            Fill(new Rect(8,5,432,27),Dark);
            Text(new Rect(16,7,171,23),"Direction of travel",13,Dim);
            Fill(new Rect(176,14,9,9),Mint);
            Text(new Rect(191,7,86,23),"Active bay",13,Dim);
            Fill(new Rect(278,13,11,10),phase==1?Amber:Mint);
            Text(new Rect(295,7,82,23),phase==1?"Picker":"Refill robot",13,Dim);
            Fill(new Rect(8,MapRect.height-31,480,27),Dark);
            Text(new Rect(16,MapRect.height-29,590,24),"Select a robot or cabinet for details  ·  Scroll to zoom  ·  Drag to pan",13,Dim);
            var bar=new Vector2(MapRect.width-91,MapRect.height-19); Stroke(bar,bar+Vector2.right*(3*Metres/zoom),2,Dim);
            Text(new Rect(bar.x,bar.y-20,70,18),(3/zoom).ToString("0.#")+" m",12,Dim);
            HandleMap(area); GUI.EndGroup();
        }
        void DrawTrail(int id) {
            var path=data.Phases[phase].Radio.Track(id);
            // Show only the selected robot's recent measured path.
            int lo=0,hi=path.Count; double cutoff=tick-125;
            while(lo<hi) {int mid=(lo+hi)/2;if(path[mid].End<=cutoff)lo=mid+1;else hi=mid;}
            for(int j=lo;j<path.Count && path[j].Start<tick;j++) {
                var m=path[j]; if(m.End<=m.Start)continue;
                var a=m.At(Math.Max(cutoff,m.Start));var b=m.At(Math.Min(tick,m.End));
                Stroke(MapPoint(a.X,a.Y),MapPoint(b.X,b.Y),2,Amber);
            }
        }
        string VehicleName(int id){return (phase==1?"P":"S")+(id+1).ToString("00");}
        void Zoom(float factor,Vector2 anchor) {
            float next=Mathf.Clamp(zoom*factor,1,4);
            pan=next==1?Vector2.zero:(anchor-MapRect.size/2)-(anchor-MapRect.size/2-pan)*(next/zoom);
            zoom=next; ClampPan();
        }
        void ClampPan() {
            pan.x=Mathf.Clamp(pan.x,-MapRect.width*(zoom-1)/2,MapRect.width*(zoom-1)/2);
            pan.y=Mathf.Clamp(pan.y,-MapRect.height*(zoom-1)/2,MapRect.height*(zoom-1)/2);
        }
        void HandleMap(Rect area) {
            var e=Event.current; Vector2 mouse=e.mousePosition;
            if(e.type==EventType.ScrollWheel && area.Contains(mouse)) {Zoom(e.delta.y<0?1.2f:1/1.2f,mouse);e.Use();}
            if(e.type==EventType.MouseDown && e.button==0 && area.Contains(mouse)) {
                dragStart=mouse;dragPan=pan;dragging=true;e.Use();
            } else if(e.type==EventType.MouseDrag && dragging) {pan=dragPan+mouse-dragStart;ClampPan();e.Use();}
            else if(e.type==EventType.MouseUp && dragging) {
                dragging=false;
                if((mouse-dragStart).sqrMagnitude<16 && area.Contains(mouse)) {
                    var p=data.Phases[phase]; float best=11;int nearest=-1;
                    for(int i=0;i<p.VehicleCount;i++) {
                        Move m=p.Segment(i,tick);if(m==null) continue;
                        var pos=m.At(tick);float distance=Vector2.Distance(mouse,MapPoint(pos.X,pos.Y));
                        if(distance<best) {best=distance; nearest=i;}
                    }
                    ClearSelection();
                    if(nearest>=0)robot=nearest;
                    else foreach(var r in data.Recording.Model.Racks) if(Cabinet(r).Contains(mouse)){rack=r.Id;break;}
                }
                e.Use();
            }
        }
    }
}
