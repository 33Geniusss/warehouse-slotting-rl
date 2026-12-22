#include "replay.hpp"
#include <climits>
#include <numeric>
#include <sstream>
#include <tuple>

namespace qf {
namespace fs = std::filesystem;
template <class F> static void read_rows(const fs::path &path, F consume) {
    std::ifstream file(path);
    if (!file)
        throw std::runtime_error("Cannot read " + path.string());
    std::string line;
    if (!std::getline(file, line))
        throw std::runtime_error("Missing CSV header: " + path.string());
    while (std::getline(file, line)) {
        if (!line.empty() && line.back()=='\r') line.pop_back();
        std::istringstream input(line);
        std::vector<std::string> fields;
        std::string field;
        while (std::getline(input, field, ','))
            fields.push_back(field);
        consume(fields);
    }
}
Model::Model(const fs::path &dir) {
    read_rows(dir / "racks.csv", [&](const auto &f) {
        Rack r{std::stoi(f.at(0)), std::stoi(f.at(1)), std::stoi(f.at(2)), std::stoi(f.at(3)), f.at(4)};
        if (r.id != int(racks.size()))
            throw std::runtime_error("Unexpected rack index");
        if (f.size()<5 || f.size()>8) throw std::runtime_error("Invalid rack schema");
        bool two_way=f.size()==8;
        if ((two_way && f[7]!="two_way") || (!racks.empty() && bidirectional!=two_way))
            throw std::runtime_error("Invalid or inconsistent rack traffic mode");
        bidirectional=two_way;
        if (f.size() >= 7) {
            int columns = std::stoi(f[6]);
            if (r.row<0 || r.row>=1000 || r.col<1 || r.col>columns) throw std::runtime_error("Rack beyond aisle");
            if (row_ends.size()<=size_t(r.row)) row_ends.resize(r.row+1);
            double end=1.8+2.008*columns;
            if (row_ends[r.row]!=0 && row_ends[r.row]!=end) throw std::runtime_error("Inconsistent aisle length");
            row_ends[r.row]=end;
        }
        racks.push_back(r);
    });
    if (std::find(row_ends.begin(),row_ends.end(),0.)!=row_ends.end())
        throw std::runtime_error("Missing aisle length");
    // An interior column with neither cabinet face installed in consecutive aisles
    // is a physical connector. Rack CSV alone therefore suffices for replay/export.
    if (bidirectional) {
        std::map<int,std::set<int>> occupied;
        int last_column=0;
        for (const auto &r:racks) {
            occupied[r.row].insert(r.col);
            last_column=std::max(last_column,r.col);
        }
        for (int col=2;col<last_column;++col) {
            int start=-1;
            for (int row=0;row<=static_cast<int>(row_ends.size());++row) {
                auto it=occupied.find(row);
                bool open=it!=occupied.end() && *it->second.begin()<col && col<*it->second.rbegin()
                    && !it->second.count(col);
                if (open && start<0) start=row;
                if (!open && start>=0) {
                    if (row-start>=2) crossings.push_back({col,start,row-1});
                    start=-1;
                }
            }
        }
    }
    read_rows(dir / "trays.csv", [&](const auto &f) {
        Tray t{std::stoi(f.at(0)), std::stoi(f.at(1)),
               std::stoi(f.at(4)), (std::stoi(f.at(2)) + .5) * std::stoi(f.at(3)) / 1000,
               std::stod(f.at(5)), {}};
        if (t.id != int(trays.size()))
            throw std::runtime_error("Unexpected tray index");
        for (int c = 0; c < t.units; ++c)
            t.occupied.insert(c);
        trays.push_back(std::move(t));
    });
    read_rows(dir / "orders.csv", [&](const auto &f) {
        Demand o{std::stoi(f.at(0)), ticks(std::stod(f.at(1))), std::stoi(f.at(2)),
                 std::stoi(f.at(3)), ticks(std::stod(f.at(5))), std::stod(f.at(4))};
        if (!orders.emplace(o.id, o).second)
            throw std::runtime_error("Duplicate order");
    });
    read_rows(dir / "tasks.csv", [&](const auto &f) {
        requests.push_back({std::stoi(f.at(0)), std::stoi(f.at(1)), std::stoi(f.at(2)),
                            std::stoi(f.at(3)), std::stod(f.at(4)), std::stod(f.at(5))});
    });
}
static std::ofstream output(const fs::path &path) {
    std::ofstream out(path);
    out.exceptions(std::ios::badbit | std::ios::failbit);
    out << std::setprecision(15);
    return out;
}
static void stats(std::ostream &out, const char *phase, Fleet &f, const fs::path &path, bool external) {
    std::ofstream poses;
    if (external) {
        poses.exceptions(std::ios::failbit | std::ios::badbit);
        poses.open(path / (std::string(phase) + ".poses"), std::ios::binary);
    }
    f.radio.audit(2*f.roads.radius, f.roads.bidirectional ? f.roads.body_length() : 0,
                  f.roads.body_width(), external ? &poses : nullptr);
    csv(out, phase, "missions", f.trips);
    if (f.capacity) {
        csv(out,phase,"fleet_size",f.available.size());
        csv(out,phase,"min_return_charge_pct",100.0*f.min_charge/f.capacity);
        csv(out,phase,"low_charge_returns",f.charge_holds);
        csv(out,phase,"credited_operating_s",f.credited/5.0);
        int full_at = 0;
        for (size_t i=0; i<f.charge.size(); ++i)
            if (f.charge[i] < f.capacity)
                full_at = std::max(full_at,f.returned[i]+Fleet::plug_delay+
                                   (f.capacity-f.charge[i]+f.rate-1)/f.rate);
        csv(out,phase,"all_full_at_s",seconds(full_at));
    }
    csv(out, phase, "last_finish_s", seconds(f.finish));
    csv(out, phase, "traffic_or_gate_wait_mean_s", seconds(int(f.wait / std::max(1, f.trips))));
    csv(out, phase, "reservation_overlaps", f.roads.violations());
    csv(out, phase, "continuous_overlap_intervals", f.radio.swept);
    if (!external) {
        csv(out, phase, "body_overlap_samples", f.radio.overlaps);
        csv(out, phase, "min_center_distance_m", f.radio.closest);
        csv(out, phase, "pose_broadcasts", f.radio.frames);
    }
}
static double percentile(std::vector<double> values, double q) {
    if (values.empty())
        return std::numeric_limits<double>::quiet_NaN();
    auto rank = values.begin() + static_cast<size_t>(std::ceil(q * values.size()) - 1);
    std::nth_element(values.begin(), rank, values.end());
    return *rank;
}
static DayCost stage_orders(Model &data, Fleet &day, const Config &cfg, std::ostream &summary,
                         std::ostream &detail) {
    std::vector<Demand *> ordered;
    for (auto &entry : data.orders)
        ordered.push_back(&entry.second);
    std::sort(ordered.begin(), ordered.end(),
              [](auto *a, auto *b) { return std::tie(a->last, a->id) < std::tie(b->last, b->id); });
    detail << "order,units,missing,release_s,assembled_s,staged_s,deadline_s\n";
    std::vector<int> desks(cfg.bag);
    std::vector<double> assembled, staged;
    int complete = 0, fast4 = 0, fast5 = 0, on_time = 0, units = 0, missing = 0, delivered = 0;
    for (auto *o : ordered) {
        if (day.delivered[o->id] != o->picked || o->picked + o->missing != o->units)
            throw std::runtime_error("Demand ledger mismatch");
        units += o->units;
        missing += o->missing;
        delivered += o->picked;
        double deadline = seconds(o->release) + (cfg.promise - o->delivery) * 60;
        if (o->missing) {
            csv(detail, o->id, o->units, o->missing, seconds(o->release), "", "", deadline);
            continue;
        }
        auto desk = std::min_element(desks.begin(), desks.end());
        *desk = std::max(o->last, *desk) + o->bag;
        double elapsed = seconds(*desk - o->release);
        fast4 += elapsed <= 240;
        fast5 += elapsed <= 300;
        on_time += seconds(*desk) <= deadline;
        ++complete;
        if (summary) {
            assembled.push_back(seconds(o->last - o->release));
            staged.push_back(elapsed);
        }
        csv(detail, o->id, o->units, 0, seconds(o->release), seconds(o->last), seconds(*desk), deadline);
    }
    DayCost result{day.busy, complete, complete-fast5, complete-on_time, fast4};
    if (!summary) return result;
    auto write = [&](const char *key, auto value) { csv(summary, "day", key, value); };
    double total = ordered.size();
    write("orders", ordered.size());
    write("complete_orders", staged.size());
    write("units", units);
    write("missing_units", missing);
    write("delivered_units", delivered);
    write("orders_with_concurrent_robots", day.parallel.size());
    write("vehicle_busy_h", day.busy / 18000.);
    write("two_unit_missions", std::count_if(data.requests.begin(), data.requests.end(),
                                             [](auto &q) { return q.second >= 0; }));
    int opening = 0, closing = 0;
    for (auto &t : data.trays) {
        opening += t.units;
        closing += int(t.occupied.size());
    }
    write("opening_units", opening);
    write("closing_units", closing);
    write("ots4_pct", 100. * fast4 / total);
    write("ots5_pct", 100. * fast5 / total);
    write("ontime_pct", 100. * on_time / total);
    write("assembled_p50_s", percentile(assembled, .5));
    write("staged_p50_s", percentile(staged, .5));
    write("staged_p95_s", percentile(staged, .95));
    return result;
}
DayCost picking_cost(Model &data,const Config &cfg,Fleet &fleet) {
    std::ostream discard(nullptr);
    dispatch(data,fleet,cfg,discard);
    return stage_orders(data,fleet,cfg,discard,discard);
}
// Return filled trays and collect nearby depleted trays on the same tour.
// Advance station assignments only through the current dispatch instant, so
// a later planned tour cannot jump ahead of an earlier actual return.
static void paired_refill(Model &data, Fleet &fleet, int spill, int lag,
                          std::vector<int> &desks, std::set<int> &installed,int buffer,std::ostream *ledger) {
    std::vector<Tray*> in_rack;
    std::multimap<int,Tray*> arrivals, filled;
    struct Work {int arrival,worker,start,end,pieces;};
    std::map<int,Work> work;
    if(ledger) *ledger<<"tray,worker,pieces,returned_s,work_start_s,work_end_s,put_dispatch_s,put_tour_return_s\n";
    for (auto &t : data.trays)
        if (int(t.occupied.size())<t.units) in_rack.push_back(&t);
    int now=spill;
    while (!in_rack.empty() || !arrivals.empty() || !filled.empty()) {
        now=std::max(now,*std::min_element(fleet.available.begin(),fleet.available.end()));
        while (!arrivals.empty() && arrivals.begin()->first<=now) {
            auto [arrival,t]=*arrivals.begin();
            auto desk=std::min_element(desks.begin(),desks.end());
            int start=std::max(*desk,arrival), pieces=t->units-int(t->occupied.size());
            *desk=start+ticks(10+3*pieces);
            if(ledger) work[t->id]={arrival,int(desk-desks.begin()),start,*desk,pieces};
            filled.emplace(*desk,t);
            arrivals.erase(arrivals.begin());
        }
        if(buffer && arrivals.size()+filled.size()>=size_t(buffer) &&
           (filled.empty() || filled.begin()->first>now)) {
            now=std::min(arrivals.empty()?INT_MAX:arrivals.begin()->first,
                         filled.empty()?INT_MAX:filled.begin()->first);
            continue;
        }
        Tray *put=nullptr, *get=nullptr;
        std::vector<Stop> stops;
        if (!filled.empty() && filled.begin()->first<=now) {
            put=filled.begin()->second;
            filled.erase(filled.begin());
            stops.push_back({&data.racks.at(put->rack),put,put->units,-1,-1,-1,[&,put]{
                if (!installed.insert(put->id).second) throw std::runtime_error("Duplicate tray insertion");
                for(int c=0;c<put->units;++c) put->occupied.insert(c);
            }});
        }
        auto choice=in_rack.end();
        int best=std::numeric_limits<int>::max();
        for(auto it=in_rack.begin();it!=in_rack.end();++it) {
            auto &rack=data.racks.at((*it)->rack);
            if (put && put->rack==rack.id) continue;
            // Prefer the same aisle and a short transition without building
            // unused routes for every possible pair of cabinets.
            int rank=put ? std::abs(rack.row-data.racks[put->rack].row)*100+
                       std::abs(rack.col-data.racks[put->rack].col) : 0;
            rank+=std::max(0,rack.ready-now)/5;
            if(rank<best) {best=rank;choice=it;}
        }
        if(choice!=in_rack.end()) {
            get=*choice;
            in_rack.erase(choice);
            stops.push_back({&data.racks.at(get->rack),get,int(get->occupied.size()),-1,-1,-1,[&,get]{
                if (!installed.erase(get->id)) throw std::runtime_error("Duplicate tray retrieval");
            },true});
        }
        if(stops.empty()) {
            now=std::min(arrivals.empty()?INT_MAX:arrivals.begin()->first,
                         filled.empty()?INT_MAX:filled.begin()->first);
            continue;
        }
        int back=fleet.tour(stops,now,lag,nullptr,-1);
        if(ledger && put) {
            auto w=work.at(put->id);
            csv(*ledger,put->id,w.worker,w.pieces,seconds(w.arrival),seconds(w.start),
                seconds(w.end),seconds(now),seconds(back));
        }
        if(get) arrivals.emplace(back,get);
    }
}
void replay(Model &data, const fs::path &path, const Config &cfg) {
    if (cfg.pick < 1 || cfg.supply < 1 || cfg.bag < 1 || cfg.promise <= 0 || cfg.latency < 0 ||
        cfg.stops < 1 || cfg.vehicle_cost <= 0 || cfg.refill_stations<1 || cfg.refill_buffer<0)
        throw std::invalid_argument("Invalid run parameters");
    fs::create_directories(path);
    auto summary = output(path / "metrics.csv"), trace = output(path / "pick_missions.csv"),
         detail = output(path / "orders.csv");
    summary << "phase,metric,value\n";
    trace << "trip,order,robot,rack,tray,units,decision_floor_s,dispatch_s,go_s,dock_start_s,docked_s,"
             "drop_s,exit_s,bay_clear_s,rack_reset_s,returned_s,cell1,cell2\n";
    int lag = ticks(cfg.latency);
    std::set<int> installed;
    {
        Fleet night(cfg.supply, true, data.row_ends,data.bidirectional,cfg.charging,true,data.crossings);
        for (auto &t : data.trays) {
            if (t.kg + 4 > 100)
                throw std::runtime_error("Inbound overload");
            if (cfg.preinstalled) {
                if (!installed.insert(t.id).second)
                    throw std::runtime_error("Duplicate installed tray");
                continue;
            }
            if (cfg.day_only)
                continue;
            Stop s{&data.racks.at(t.rack), &t, t.units, -1, -1, -1, [&] {
                       if (!installed.insert(t.id).second)
                           throw std::runtime_error("Duplicate tray");
                   }};
            night.tour({s}, 0, lag, nullptr, -1);
        }
        if (!cfg.day_only && !cfg.preinstalled) {
            stats(summary, "cold_start", night,path,cfg.external_pose_audit);
            csv(summary, "cold_start", "window_s", 16 * 3600);
            csv(summary, "cold_start", "all_installed_by_open", int(night.finish <= ticks(16 * 3600)));
        }
    }
    for (auto &r : data.racks)
        r.ready = 0;
    Fleet day(cfg.pick, false, data.row_ends,data.bidirectional,cfg.charging,true,data.crossings);
    dispatch(data, day, cfg, trace);
    stats(summary, "day", day,path,cfg.external_pose_audit);
    auto trajectory = output(path / "trajectory.csv");
    day.radio.example(trajectory);
    stage_orders(data, day, cfg, summary, detail);
    if (cfg.day_only)
        return;
    int spill = std::max(0, day.finish - ticks(8 * 3600));
    std::vector<int> desks(cfg.refill_stations,spill);
    for (auto &r : data.racks)
        r.ready = 0;
    Fleet refill(cfg.supply, true, data.row_ends,data.bidirectional,cfg.charging,true,data.crossings);
    if(cfg.paired_refill) {
        std::ofstream ledger;
        if(cfg.refill_ledger) ledger=output(path/"refill_work.csv");
        paired_refill(data,refill,spill,lag,desks,installed,cfg.refill_buffer,cfg.refill_ledger?&ledger:nullptr);
    } else {
    std::map<int, std::vector<Tray *>> pending;
    for (auto &t : data.trays) {
        if (int(t.occupied.size()) == t.units)
            continue;
        Stop s{&data.racks.at(t.rack), &t, int(t.occupied.size()), -1, -1, -1, [&] {
                   if (!installed.erase(t.id))
                       throw std::runtime_error("Tray retrieved twice");
               }};
        int returned = refill.tour({s}, spill, lag, nullptr, -1, true);
        pending[returned].push_back(&t);
    }
    for (auto &[returned, group] : pending)
        for (auto *t : group) {
            auto desk=std::min_element(desks.begin(),desks.end());
            *desk=std::max(returned,*desk) + ticks(10 + 3 * (t->units - int(t->occupied.size())));
            Stop s{&data.racks.at(t->rack), t, t->units, -1, -1, -1, [&] {
                       if (!installed.insert(t->id).second)
                           throw std::runtime_error("Tray inserted twice");
                       for (int c = 0; c < t->units; ++c)
                           t->occupied.insert(c);
                   }};
            refill.tour({s}, *desk, lag, nullptr, -1);
        }
    }
    stats(summary, "refill", refill,path,cfg.external_pose_audit);
    int restored = 0;
    for (auto &t : data.trays)
        restored += int(t.occupied.size());
    csv(summary, "refill", "day_spill_s", seconds(spill));
    csv(summary, "refill", "restored_units", restored);
    csv(summary, "refill", "all_installed_by_open", int(refill.finish <= ticks(16 * 3600)));
    if(cfg.refill_stations!=1 || cfg.paired_refill) {
        csv(summary,"refill","stations",cfg.refill_stations);
        csv(summary,"refill","all_restored_within_2h",int(refill.finish<=ticks(7200) && installed.size()==data.trays.size()));
    }
}
} // namespace qf
