#include "replay.hpp"
#include <atomic>
#include <cstdint>
#include <thread>
#include <mutex>

namespace qf {
template<class T> static T read_number(std::istream &f) {
    T n;
    if(!f.read(reinterpret_cast<char*>(&n),sizeof(n))) throw std::runtime_error("Incomplete packed year");
    return n;
}
void annual_pick_cost(Model &geometry,const std::filesystem::path &dir,const std::filesystem::path &out,
                      const Config &cfg,int workers,bool diagnostics) {
    std::ifstream orders(dir/"orders.bin",std::ios::binary), tasks(dir/"tasks.bin",std::ios::binary);
    int days=read_number<int32_t>(orders);
    if(days!=read_number<int32_t>(tasks) || days<1 || days>365 || workers<1)
        throw std::runtime_error("Invalid annual replay inputs");
    std::vector<std::map<int,Demand>> orders_by_day(days);
    std::vector<std::vector<Request>> work(days);
    for(int d=0;d<days;d++) {
        int count=read_number<int32_t>(orders);
        for(int i=0;i<count;i++) {
            Demand o{};
            o.id=read_number<int32_t>(orders); o.release=read_number<int32_t>(orders);
            o.units=read_number<int32_t>(orders); o.missing=read_number<int32_t>(orders);
            o.bag=read_number<int32_t>(orders); o.delivery=read_number<double>(orders);
            if(!orders_by_day[d].emplace(o.id,o).second) throw std::runtime_error("Duplicate annual order");
        }
        count=read_number<int32_t>(tasks);
        for(int i=0;i<count;i++) {
            Request r{};
            r.order=read_number<int32_t>(tasks); r.tray=read_number<int32_t>(tasks);
            r.first=read_number<int32_t>(tasks); r.second=read_number<int32_t>(tasks);
            r.weight=read_number<double>(tasks); r.volume=read_number<double>(tasks);
            work[d].push_back(r);
        }
    }
    if(tasks.peek()!=EOF || orders.peek()!=EOF) throw std::runtime_error("Trailing annual replay input");
    std::atomic<int> next{0};
    std::exception_ptr error;
    std::mutex guard;
    struct FleetStats { int trips, parallel_orders; long long wait_ticks, crossing_legs, traffic_delay, crossing_delay; };
    std::vector<FleetStats> stats(diagnostics ? days : 0);
    std::vector<DayCost> results(days);
    std::vector<std::thread> threads;
    for(int j=0;j<std::min(days,workers);j++) threads.emplace_back([&] {
        try {
            Roads cached(false,geometry.row_ends,geometry.bidirectional,geometry.crossings);
            for(int d=next++;d<days;d=next++) {
                auto model=geometry;
                model.orders=std::move(orders_by_day[d]); model.requests=std::move(work[d]);
                Fleet fleet(cfg.pick,false,model.row_ends,model.bidirectional,cfg.charging,false,model.crossings);
                fleet.roads.recycle_geometry(cached);
                results[d]=picking_cost(model,cfg,fleet);
                if (diagnostics) stats[d] = {fleet.trips, int(fleet.parallel.size()), fleet.wait, fleet.roads.crossing_legs,
                                             fleet.roads.traffic_delay, fleet.roads.crossing_delay};
                cached.recycle_geometry(fleet.roads);
            }
        } catch(...) {
            next=days;
            std::lock_guard<std::mutex> lock(guard);
            error=std::current_exception();
        }
    });
    for(auto &t:threads) t.join();
    if(error) std::rethrow_exception(error);
    std::ofstream f(out); f.exceptions(std::ios::badbit|std::ios::failbit);
    f<<"day,busy_ticks,complete,late5,late_deadline";
    if (diagnostics) f<<",trips,parallel_orders,wait_ticks,ready4,crossing_legs,traffic_delay_ticks,crossing_delay_ticks";
    f<<'\n';
    for(int d=0;d<days;d++){
        auto &r=results[d];
        if (diagnostics)
            csv(f,d,r.busy_ticks,r.complete,r.late5,r.late_deadline,stats[d].trips,stats[d].parallel_orders,stats[d].wait_ticks,r.ready4,
                stats[d].crossing_legs,stats[d].traffic_delay,stats[d].crossing_delay);
        else
            csv(f,d,r.busy_ticks,r.complete,r.late5,r.late_deadline);
    }
}
}
