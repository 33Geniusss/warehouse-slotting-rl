#include "traffic.hpp"

namespace qf {
namespace {
constexpr double lane = .38, pitch = 4.42, column = 2.008;
struct Box {
    Point center, velocity, forward, side;
    double long_half, short_half;
};
double dot(Point a,Point b) { return a.x*b.x+a.y*b.y; }
Point delta(Point a,Point b) { return {a.x-b.x,a.y-b.y}; }
double extent(const Box &b,Point axis) {
    return b.long_half*std::abs(dot(axis,b.forward))+b.short_half*std::abs(dot(axis,b.side));
}
// Intersect the time intervals on the four separating axes (continuous SAT).
bool slab(double distance,double velocity,double reach,double &lo,double &hi) {
    if (std::abs(velocity)<1e-12) return std::abs(distance)<=reach;
    double a=(-reach-distance)/velocity,b=(reach-distance)/velocity;
    if (a>b) std::swap(a,b);
    lo=std::max(lo,a); hi=std::min(hi,b);
    return lo<=hi;
}
bool overlap(const Box &a,const Box &b,double span) {
    Point d=delta(a.center,b.center), v=delta(a.velocity,b.velocity);
    double lo=0,hi=span;
    for(Point axis:{a.forward,a.side,b.forward,b.side})
        if(!slab(dot(d,axis),dot(v,axis),extent(a,axis)+extent(b,axis),lo,hi)) return false;
    return true;
}
Box footprint(const Move &m,double lo,double hi,double length,double width,double margin,bool braking) {
    double duration=m.end-m.start;
    double theta=m.heading+m.turn*((lo+hi)*.5-m.start)/duration;
    Point f{std::cos(theta),std::sin(theta)}, side{-f.y,f.x};
    Point center=m.a.blend(m.b,(lo-m.start)/duration);
    Point v{(m.b.x-m.a.x)/duration,(m.b.y-m.a.y)/duration};
    // Every corner stays within this distance of the mid-angle rectangle.
    double sweep=m.turn==0?0:std::hypot(length,width)*std::sin(std::abs(m.turn)*(hi-lo)/(4*duration));
    double stop=braking?m.stop_distance:0;
    double direction=dot(v,f)<0?-1:1;
    center.x+=direction*f.x*stop/2; center.y+=direction*f.y*stop/2;
    return {center,v,f,side,length/2+margin+sweep+stop/2,width/2+margin+sweep};
}
int slices(const Move &m,double span) {
    return std::max(1,int(std::ceil(std::abs(m.turn)*span/(m.end-m.start)/(pi/24))));
}
}

bool boxes_conflict(const Move &a,const Move &b,double lo,double hi,double length,double width,bool reserve) {
    if(hi<lo || a.end<=a.start || b.end<=b.start) return false;
    double margin=reserve?.05:0;
    double broad=length+width+(reserve?a.stop_distance+b.stop_distance+.2:0);
    if(std::min(a.a.x,a.b.x)>std::max(b.a.x,b.b.x)+broad ||
       std::min(b.a.x,b.b.x)>std::max(a.a.x,a.b.x)+broad ||
       std::min(a.a.y,a.b.y)>std::max(b.a.y,b.b.y)+broad ||
       std::min(b.a.y,b.b.y)>std::max(a.a.y,a.b.y)+broad) return false;
    // The active network uses axis-aligned translations. Use exact relative slabs
    // here, including the braking envelope only along the direction of travel.
    if(a.turn==0 && b.turn==0) {
        auto aligned=[&](const Move &m) {
            return std::abs(std::remainder(m.heading,pi/2))<1e-9;
        };
        if(aligned(a) && aligned(b)) {
            double enter=0,leave=hi-lo;
            for(int dim=0;dim<2;dim++) {
                auto interval=[&](const Move &m,double &center,double &v,double &half) {
                    bool horizontal=std::abs(m.heading)<pi/4 || std::abs(m.heading)>3*pi/4;
                    bool longitudinal=horizontal==(dim==0);
                    double start=dim==0?m.a.x:m.a.y, end=dim==0?m.b.x:m.b.y;
                    v=(end-start)/(m.end-m.start);
                    double stop=reserve && longitudinal ? m.stop_distance:0;
                    center=start+v*(lo-m.start)+(v<0?-stop:stop)/2;
                    half=(longitudinal?length:width)/2+margin+stop/2;
                };
                double x,u,h,y,v,k;
                interval(a,x,u,h); interval(b,y,v,k);
                if(!slab(x-y,u-v,h+k,enter,leave)) return false;
            }
            return true;
        }
    }
    // On turns, use the minimum separation of the two moving centers over
    // this exact time window. Only resolve cases strictly inside the
    // inscribed disks or outside the conservative enclosing disks here.
    const double ad=a.end-a.start, bd=b.end-b.start;
    Point av{(a.b.x-a.a.x)/ad,(a.b.y-a.a.y)/ad};
    Point bv{(b.b.x-b.a.x)/bd,(b.b.y-b.a.y)/bd};
    Point d{(a.a.x+av.x*(lo-a.start))-(b.a.x+bv.x*(lo-b.start)),
            (a.a.y+av.y*(lo-a.start))-(b.a.y+bv.y*(lo-b.start))};
    Point v=delta(av,bv);
    double vv=dot(v,v);
    double t=vv>0 ? std::clamp(-dot(d,v)/vv,0.,hi-lo) : 0.;
    Point closest{d.x+v.x*t,d.y+v.y*t};
    double separation2=dot(closest,closest);
    const double tolerance=1e-8;
    double inner=std::min(length,width)+2*margin-tolerance;
    if(inner>0 && separation2<inner*inner) return true;
    // A slice spans at most pi/24. Each turning footprint therefore adds at
    // most sqrt(2)*sin(pi/96) < .047 diagonals to its bounding radius.
    double diag=std::sqrt(length*length+width*width);
    double outer=diag*(1+.047*((a.turn!=0)+(b.turn!=0)))+3*margin+tolerance;
    if(reserve) outer+=a.stop_distance+b.stop_distance;
    if(separation2>outer*outer) return false;
    int n=std::max(slices(a,hi-lo),slices(b,hi-lo));
    for(int i=0;i<n;i++) {
        double t=lo+(hi-lo)*i/n, end=lo+(hi-lo)*(i+1)/n;
        if(overlap(footprint(a,t,end,length,width,margin,reserve),
                   footprint(b,t,end,length,width,margin,reserve),end-t)) return true;
    }
    return false;
}

bool rack_clear(const Move &m,double length,double width,const std::vector<double> &ends,
                const std::vector<CrossAisle> &crossings) {
    int n=slices(m,m.end-m.start);
    for(int i=0;i<n;i++) {
        double t=m.start+(m.end-m.start)*double(i)/n,dt=double(m.end-m.start)/n;
        Box body=footprint(m,t,t+dt,length,width,.05,false);
        double ex=extent(body,{1,0}),ey=extent(body,{0,1});
        double dx=body.velocity.x*dt,dy=body.velocity.y*dt;
        double xmin=body.center.x+std::min(0.,dx)-ex,xmax=body.center.x+std::max(0.,dx)+ex;
        double ymin=body.center.y+std::min(0.,dy)-ey,ymax=body.center.y+std::max(0.,dy)+ey;
        for(int row=0;row<int(ends.size());row++) for(int side:{-1,1}) {
            double near=row*pitch+side*.9,far=near+side*1.31;
            if(ymax<std::min(near,far) || ymin>std::max(near,far)) continue;
            int columns=int(std::lround((ends[row]-1.8)/column));
            int first=std::max(0,int(std::floor((xmin-.9)/column)));
            int last=std::min(columns-1,int(std::floor((xmax-.9)/column)));
            for(int col=first;col<=last;col++) {
                if (std::any_of(crossings.begin(),crossings.end(),[&](const CrossAisle &c) {
                    return c.column==col+1 && c.first_row<=row && row<=c.last_row;
                })) continue;
                double x=.9+(col+.5)*column;
                auto hits=[&](double x0,double x1,double y0,double y1) {
                    Box wall{{(x0+x1)/2,(y0+y1)/2},{0,0},{1,0},{0,1},
                             (x1-x0)/2,std::abs(y1-y0)/2};
                    return overlap(body,wall,dt);
                };
                if(hits(x-column/2,x-.504,near,far) || hits(x+.504,x+column/2,near,far)
                   || hits(x-.504,x+.504,near+side*1.110,far)) return false;
            }
        }
    }
    return true;
}

Leg Roads::two_way_route(const Rack *from,const Rack *to,double connector,bool direct) const {
    Leg leg;
    double heading=std::numeric_limits<double>::quiet_NaN();
    Point a=from?bay(from):home(), b=to?bay(to):home(), at=a;
    int ar=from?from->row:3, br=to?to->row:3;
    auto go=[&](Point next,double velocity,bool reverse=false) {
        drive(leg,at,next,velocity,reverse,heading); at=next;
    };
    auto offset=[](double dx) { return dx>0?-lane:dx<0?lane:0.; };
    double start_y=ar*pitch+offset((direct?b.x:connector)-a.x);
    double finish_y=br*pitch+offset(b.x-(direct?a.x:connector));
    go({a.x,start_y},dock_speed,from!=nullptr);
    if(!direct) {
        go({connector,start_y},speed);
        go({connector,finish_y},speed);
    }
    go({b.x,finish_y},speed);
    int before=leg.duration;
    go(b,dock_speed);
    if(to) leg.dock_ticks=leg.duration-before;
    for(const auto &move:leg.moves) {
        if(!rack_clear(move,length,width,ends,crossings))
            throw std::runtime_error("Rectangular swept body touches cabinet on proposed route");
    }
    return leg;
}
} // namespace qf
