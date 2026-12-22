// Unity's Windows player uses the same rectangular traffic planner as the replay.
#include "replay.hpp"
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#ifdef _WIN32
#define QF_API extern "C" __declspec(dllexport)
#else
#define QF_API extern "C"
#endif
using namespace qf;
struct Motion {
    double x0,y0,x1,y1,heading,turn;
    int start,end;
    Move move() const { return {{x0,y0},{x1,y1},start,end,heading,turn}; }
};
struct Address { int id,row,col,side; };
static thread_local std::string last_error;
QF_API const char* qf_error() { return last_error.c_str(); }
static std::filesystem::path data_directory;
QF_API void qf_set_viewer_data(const wchar_t* directory) {
    data_directory=directory;
}
static std::vector<CrossAisle> load_crossings() {
    if (!data_directory.empty()) return Model(data_directory).crossings;
    wchar_t app[32768];
    DWORD n=GetModuleFileNameW(nullptr,app,32768);
    if(!n || n>=32768) throw std::runtime_error("Cannot locate Unity player");
    return Model(std::filesystem::path(app).parent_path()/L"QFData").crossings;
}
QF_API Roads* qf_roads(int supply,const double *ends,int count) {
    try { return new Roads(supply!=0,{ends,ends+count},true,load_crossings()); }
    catch(const std::exception &e) { last_error=e.what(); return nullptr; }
}
QF_API void qf_close(Roads *r) { delete r; }
// The managed caller copies moves while the cached route is owned by Roads.
QF_API int qf_plan(Roads *r,Address a,Address b,int operation,int earliest,int ready,
                   int *start,int *dock,Motion *out,int capacity) {
    try {
        Rack ra{a.id,a.row,a.col,a.side,""}, rb{b.id,b.row,b.col,b.side,""};
        Rack *from=a.id<0?nullptr:&ra, *to=b.id<0?nullptr:&rb;
        if(operation==0) return r->free_flow(from,to);
        if(operation==1) return r->estimate(from,to);
        auto booking=r->reserve(from,to,earliest,ready);
        const Leg &leg=*booking.leg;
        if(int(leg.moves.size())>capacity) throw std::runtime_error("Motion buffer too small");
        *start=booking.start; *dock=leg.dock_ticks;
        for(size_t i=0;i<leg.moves.size();i++) {
            const auto &m=leg.moves[i];
            out[i]={m.a.x,m.a.y,m.b.x,m.b.y,m.heading,m.turn,m.start,m.end};
        }
        return int(leg.moves.size());
    } catch(const std::exception &e) { last_error=e.what(); return -1; }
}
QF_API int qf_touch(const Motion *a,const Motion *b,int lo,int hi,double length,double width) {
    return boxes_conflict(a->move(),b->move(),lo,hi,length,width,false);
}
