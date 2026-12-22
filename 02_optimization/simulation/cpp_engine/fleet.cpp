#include "fleet.hpp"

namespace qf {
void Radio::example(std::ostream &out) const {
    out << "start_s,end_s,x0_m,y0_m,x1_m,y1_m,heading0_deg,turn_deg\n";
    for (const auto &path : paths) {
        if (path.empty())
            continue;
        for (const auto &m : path) {
            if (m.end > m.start)
                csv(out, seconds(m.start), seconds(m.end), m.a.x, m.a.y, m.b.x, m.b.y,
                    m.heading * 180 / pi, m.turn * 180 / pi);
            if (m.b.distance(path.front().a) < 1e-8 && m.b.distance(m.a) > 1e-8)
                break;
        }
        break;
    }
}
void Radio::audit(double diameter, double length, double width, std::ostream *pose_input) {
    // Independent swept-circle audit; zero-duration dwells have no overlap interval.
    for (size_t a = 0; a < paths.size(); ++a)
        for (size_t b = 0; b < a; ++b) {
            size_t left = 0, right = 0;
            while (left < paths[a].size() && right < paths[b].size()) {
                const auto &m = paths[a][left];
                const auto &n = paths[b][right];
                int start = std::max(m.start, n.start), until = std::min(m.end, n.end);
                if (until > start) {
                    double ux = (m.b.x - m.a.x) / (m.end - m.start),
                           uy = (m.b.y - m.a.y) / (m.end - m.start);
                    double vx = (n.b.x - n.a.x) / (n.end - n.start),
                           vy = (n.b.y - n.a.y) / (n.end - n.start);
                    double dx = m.a.x + ux * (start - m.start) - n.a.x - vx * (start - n.start);
                    double dy = m.a.y + uy * (start - m.start) - n.a.y - vy * (start - n.start);
                    double rx = ux - vx, ry = uy - vy, norm = rx * rx + ry * ry;
                    double t = norm == 0
                                   ? 0
                                   : std::clamp(-(dx * rx + dy * ry) / norm, 0., double(until - start));
                    double x = dx + t * rx, y = dy + t * ry;
                    if (length ? boxes_conflict(m,n,start,until,length,width,false) : x*x+y*y < diameter*diameter)
                        ++swept;
                }
                if (m.end <= n.end)
                    ++left;
                if (n.end <= m.end)
                    ++right;
            }
        }
    if (pose_input) {
        // Flat double records are also readable by NumPy without a platform-specific struct ABI.
        const double header[] = {double(paths.size()), diameter, length, width};
        pose_input->write(reinterpret_cast<const char *>(header), sizeof(header));
        for (const auto &path : paths) {
            double count = double(path.size());
            pose_input->write(reinterpret_cast<const char *>(&count), sizeof(count));
        }
        for (const auto &path : paths) for (const auto &m : path) {
            const double move[] = {double(m.start),double(m.end),m.a.x,m.a.y,m.b.x,m.b.y,m.heading,m.turn};
            pose_input->write(reinterpret_cast<const char *>(move), sizeof(move));
        }
        return;
    }
    int end = 0;
    for (auto &p : paths)
        if (!p.empty())
            end = std::max(end, p.back().end);
    std::vector<size_t> cursor(paths.size());
    std::vector<Point> pos(paths.size());
    std::vector<bool> active(paths.size());
    for (int t = 0; t < end; ++t)
        for (size_t r = 0; r < paths.size(); ++r) {
            auto &p = paths[r];
            auto &i = cursor[r];
            while (i < p.size() && t >= p[i].end)
                ++i;
            active[r] = i < p.size() && t >= p[i].start;
            if (!active[r])
                continue;
            ++frames;
            pos[r] = p[i].at(t);
            for (size_t j = 0; j < r; ++j)
                if (active[j]) {
                    double dx = pos[r].x - pos[j].x, dy = pos[r].y - pos[j].y, dd = dx * dx + dy * dy;
                    closest = std::min(closest, dd);
                    if (dd < diameter * diameter && (!length || boxes_conflict(p[i],paths[j][cursor[j]],t,t,length,width,false)))
                        ++overlaps;
                }
        }
    closest = std::sqrt(closest);
}
Fleet::Fleet(int size, bool inbound, const std::vector<double> &row_ends,bool two_way,bool charging,bool record_paths,
             const std::vector<CrossAisle> &crossings)
    : supply(inbound), capacity(charging ? ticks(inbound ? 8*3600 : 90*60) : 0),
      rate(inbound ? 8 : 9), min_charge(capacity), returned(size), charge(size,capacity),
      roads(inbound,row_ends,two_way,crossings), radio(record_paths ? size : 0), available(size) {
    for (int i = 0; i < size; ++i)
        subscribers.push_back([this, i](const TaskNotice &task) {
            if (task.vehicle == i)
                bus.ack(task.id, true);
        });
}
int Fleet::charge_at(int vehicle, int time) const {
    int charging_time = std::max(0,time-returned[vehicle]-plug_delay);
    return std::min(capacity,charge[vehicle]+charging_time*rate);
}
void Fleet::account_trip(int vehicle, int dispatch, int end) {
    if (capacity) {
        int start_charge = charge_at(vehicle,dispatch);
        if (start_charge < departure_budget || end-dispatch > start_charge)
            throw std::runtime_error("Insufficient battery for reserved trip");
        credited += start_charge - charge[vehicle];
        charge[vehicle] = start_charge - (end-dispatch);
        min_charge = std::min(min_charge,charge[vehicle]);
    }
    available[vehicle] = returned[vehicle] = end;
    if (capacity && charge[vehicle] < departure_budget) {
        int deficit = departure_budget - charge[vehicle];
        available[vehicle] += plug_delay + (deficit + rate - 1) / rate;
        ++charge_holds;
    }
}
int Fleet::tour(const std::vector<Stop> &stops, int release, int lag, std::ostream *trace, int order,
                bool retrieve) {
    if (stops.empty() ||
        (!supply &&
         (order < 0 ||
          std::any_of(stops.begin(), stops.end(), [order](const Stop &s) { return s.order != order; }))))
        throw std::invalid_argument("Mixed-order or empty tour");
    int vehicle = std::min_element(available.begin(), available.end()) - available.begin();
    int dispatch = std::max(release, available[vehicle]), trip = ++trips, earliest = dispatch + lag;
    std::vector<Booking> legs;
    std::vector<int> receipts;
    std::vector<Service> services;
    Rack *previous = nullptr;
    for (auto &stop : stops) {
        auto *rack = stop.rack;
        if (endpoints.insert(rack->id).second)
            subscribers.push_back([this, id = rack->id](const TaskNotice &t) {
                if (t.rack == id)
                    bus.ack(t.id, false);
            });
        TaskNotice task{++visits, vehicle, rack->id, stop.tray->id, order, stop.first, stop.second};
        for (const auto &notify : subscribers)
            notify(task);
        Service service(std::abs(stop.tray->z - (supply ? .75 : 1.2)), supply, retrieve || stop.retrieve);
        int ready = std::max(dispatch + lag, rack->ready) + service.prep;
        auto go = roads.reserve(previous, rack, earliest, ready);
        if (go.end() - go.leg->dock_ticks < ready)
            throw std::runtime_error("Lift/robot ingress conflict");
        if (!bus.commit(task.id, true, true, stop.transfer))
            throw std::runtime_error("Unconfirmed transfer");
        wait += go.start - earliest;
        earliest = go.end() + service.transfer + lag;
        legs.push_back(go);
        receipts.push_back(earliest);
        services.push_back(service);
        previous = rack;
    }
    auto back = roads.reserve(previous, nullptr, earliest, 0);
    legs.push_back(back);
    wait += back.start - earliest;
    busy += back.end() - dispatch;
    for (size_t i = 0; i < stops.size(); ++i) {
        auto &stop = stops[i];
        auto go = legs[i], exit = legs[i + 1];
        int bay_clear = exit.start + exit.leg->moves.front().end;
        stop.rack->ready = bay_clear + services[i].reset;
        finish = std::max(finish, stop.rack->ready);
        radio.travel(vehicle, go);
        radio.dwell(vehicle, go, exit.start);
        if (trace && *trace)
            csv(*trace, trip, order, vehicle, stop.rack->id, stop.tray->id, stop.count, seconds(release),
                seconds(dispatch), seconds(go.start), seconds(go.end() - go.leg->dock_ticks),
                seconds(go.end()), seconds(receipts[i]), seconds(exit.start), seconds(bay_clear),
                seconds(stop.rack->ready), seconds(back.end()), stop.first, stop.second);
    }
    if (!supply) {
        for (auto &s : stops)
            delivered[order] += s.count;
        auto &ends = active_returns[order];
        ends.erase(std::remove_if(ends.begin(), ends.end(), [dispatch](int t) { return t <= dispatch; }),
                   ends.end());
        if (!ends.empty())
            parallel.insert(order);
        ends.push_back(back.end());
    }
    finish = std::max(finish, back.end());
    account_trip(vehicle, dispatch, back.end());
    radio.travel(vehicle, back);
    return back.end();
}
} // namespace qf
