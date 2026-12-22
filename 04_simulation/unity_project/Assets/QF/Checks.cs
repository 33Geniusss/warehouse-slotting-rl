using System;

namespace QF {
    public static class Checks {
        static void Check(bool ok,string name) {
            if(!ok) throw new Exception("Check failed: "+name);
            Console.WriteLine("PASS "+name);
        }
        public static void Run() {
            var battery=new FleetBattery(1,false,true);
            int home=battery.Capacity-3000+90;
            int ready=battery.Return(0,0,home);
            Check(ready==home+160,"low charge requires 30 seconds plus ten charge ticks");
            battery.Return(0,ready,ready+5);
            string state;
            double low=battery.Percent(0,home+149,out state);
            Check(state=="Awaiting charge" && battery.Percent(0,home+150,out state)==low && state=="Charging",
                  "return and plug delay are distinct time intervals");
            Check(battery.Percent(0,ready,out state)>low && state=="On duty" &&
                  battery.Percent(0,battery.FullAt,out state)==100 && state=="Fully charged" &&
                  battery.Percent(0,home,out state)==low,"interrupted charge, full charge and backward seek");
            var fleet=new Fleet(2,false);
            bool rejected=false;
            try {
                fleet.Tour(new[]{new Stop{Order=17},new Stop{Order=18}},0,0,null,17);
            } catch(ArgumentException) { rejected=true; }
            Check(rejected && fleet.Trips==0,"mixed-order tour rejected before dispatch");
            var lift=new Service(.6,false,false);
            Check(lift.Prep+lift.Transfer==Clock.T(7) &&
                lift.Prep+lift.Transfer+lift.Reset==Clock.T(12),"base lift timing");
            var h=new Handshake(); int deliveries=0;
            h.Ack(1,true);
            Check(!h.Commit(1,true,true,delegate{deliveries++;}),"late cabinet confirmation holds release");
            h.Ack(1,false);
            Check(!h.Commit(1,false,true,delegate{deliveries++;}) &&
                !h.Commit(1,true,false,delegate{deliveries++;}),"dock and lift interlocks");
            Action twoCells=delegate{deliveries+=2;};
            h.Commit(1,true,true,twoCells);h.Ack(1,false);h.Commit(1,true,true,twoCells);
            Check(deliveries==2,"two-cell batch with duplicate command produces exactly two units");
            var cal=new Calendar(.8);
            var horizontal=new Leg{Duration=1};
            horizontal.Moves.Add(new Move(new Point(-1,.137),new Point(1,.137),0,1));
            var vertical=new Leg{Duration=1};
            vertical.Moves.Add(new Move(new Point(.057,-1),new Point(.057,1),0,1));
            cal.Add(new Booking{Leg=horizontal,Start=0});
            Check(cal.Fit(vertical,0,200)==1,"crossing between broadcasts blocked without a shared waypoint");
            var sideBySide=new Calendar(.8);
            var slow=new Leg{Duration=20};
            slow.Moves.Add(new Move(new Point(-1,.137),new Point(1,.137),0,20));
            sideBySide.Add(new Booking{Leg=slow,Start=0});
            var clear=new Leg{Duration=20};
            clear.Moves.Add(new Move(new Point(-1,1.237),new Point(1,1.237),0,20));
            Check(sideBySide.Fit(clear,0,200)==0,"simultaneous parallel metric trajectories with braking clearance");
            var passage=new Region(.123,.789,.017,.621);
            Point bend=passage.ShortestBend(new Point(-2,.213),new Point(3,.483));
            Check(passage.Contains(bend) && Math.Abs(bend.Y-(.213+(bend.X+2)*.27/5))<1e-8,
                "arbitrary continuous portal crossing lies on the shortest chord");
            var r=new Rack{Row=3,Col=11,Side=1,Id=1};
            var neighbor=new Rack{Row=3,Col=9,Side=1,Id=2};
            var roads=new Roads(false);
            var a=roads.Plan(r,true,0,0);
            var last=a.Leg.Moves[a.Leg.Moves.Count-1];
            Check(Math.Abs(last.A.X-last.B.X)<1e-8 && Math.Abs(Math.Cos(last.Heading))<1e-8,
                "dock entered aligned with the physical opening");
            var b=roads.Plan(neighbor,true,a.End+4,0);
            var exit=roads.Plan(r,false,b.Start+1,0);
            var reverse=exit.Leg.Moves[0];
            Check((reverse.B.Y-reverse.A.Y)*Math.Sin(reverse.Heading)<0,
                "reverse out of the bay without flipping body heading");
            var exitB=roads.Plan(neighbor,false,b.End+5,0);
            var pos=new Radio(2);
            pos.Travel(0,a);pos.Dwell(0,a,exit.Start);pos.Travel(0,exit);
            pos.Travel(1,b);pos.Dwell(1,b,exitB.Start);pos.Travel(1,exitB);
            pos.Audit(2*roads.Radius);
            Check(roads.Audit()==0 && pos.Encounters==0,"two dock approaches and merge with reserved traffic");
            // A stopped robot occupies the bay while another passes the cabinet front.
            var pass=new Radio(2);
            pass.Travel(0,a);pass.Dwell(0,a,b.End+5);pass.Travel(1,b);
            pass.Audit(2*roads.Radius);
            Check(pass.Encounters==0 && pass.Closest<1.85,"passing a fully docked vehicle");
            var bad=new Radio(2);bad.Travel(0,a);bad.Travel(1,a);bad.Audit(2*roads.Radius);
            Check(bad.Encounters>0 && bad.SweptOverlaps>0,"independent pose and swept audits detect deliberately overlapping motions");
        }
    }
}
