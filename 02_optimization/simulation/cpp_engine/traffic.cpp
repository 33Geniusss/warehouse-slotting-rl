#include "traffic.hpp"

namespace qf {
Point Region::shortest_bend(Point a, Point b) const {
    if (contains(a))
        return a;
    if (contains(b))
        return b;
    Point best{};
    double length = std::numeric_limits<double>::infinity();
    auto consider = [&](Point p) {
        double d = a.distance(p) + p.distance(b);
        if (d < length) {
            best = p;
            length = d;
        }
    };
    auto along = [](double a, double b, double da, double db, double lo, double hi) {
        return std::clamp(da + db < 1e-12 ? (a + b) / 2 : (db * a + da * b) / (da + db), lo, hi);
    };
    for (double x : {x0, x1})
        consider({x, along(a.y, b.y, std::abs(x - a.x), std::abs(x - b.x), y0, y1)});
    for (double y : {y0, y1})
        consider({along(a.x, b.x, std::abs(y - a.y), std::abs(y - b.y), x0, x1), y});
    return best;
}

static bool conflict(const Move &a, int shift, const Move &b, double gap) {
    int lo = std::max(a.start + shift, b.start), hi = std::min(a.end + shift, b.end);
    if (hi <= lo)
        return false;
    if (std::max(a.a.x, a.b.x) + gap < std::min(b.a.x, b.b.x) ||
        std::max(b.a.x, b.b.x) + gap < std::min(a.a.x, a.b.x) ||
        std::max(a.a.y, a.b.y) + gap < std::min(b.a.y, b.b.y) ||
        std::max(b.a.y, b.b.y) + gap < std::min(a.a.y, a.b.y))
        return false;
    Point pa = a.at(lo - shift), pb = b.at(lo);
    double x = pa.x - pb.x, y = pa.y - pb.y;
    double vx = (a.b.x - a.a.x) / (a.end - a.start) - (b.b.x - b.a.x) / (b.end - b.start);
    double vy = (a.b.y - a.a.y) / (a.end - a.start) - (b.b.y - b.a.y) / (b.end - b.start);
    double norm = vx * vx + vy * vy;
    double dt = norm == 0 ? 0 : std::min(double(hi - lo), std::max(0., -(x * vx + y * vy) / norm));
    x += vx * dt;
    y += vy * dt;
    return x * x + y * y < gap * gap;
}

int Calendar::next_start(const Leg &leg, int start) const {
    int next = start;
    for (const auto &m : leg.moves) {
        int first = (m.start + start) / 25, last = (m.end + start - 1) / 25;
        for (int k = first; k <= last; ++k) {
            unsigned bucket = static_cast<unsigned>(k);
            auto page = windows.find(bucket / page_size);
            if (page == windows.end()) continue;
            for (size_t link = page->second[bucket % page_size]; link; link = entries[link-1].next) {
                const auto &other = booked[entries[link-1].move];
                double gap = separation + std::max(m.stop_distance, other.stop_distance);
                auto blocked = [&](int departure) {
                    if (!length) return conflict(m, departure, other, gap);
                    Move trial=m.shifted(departure);
                    int lo=std::max(trial.start,other.start), hi=std::min(trial.end,other.end);
                    return hi>lo && boxes_conflict(trial,other,lo,hi,length,width,true);
                };
                if (k != std::max(first, other.start / 25) || !blocked(start))
                    continue;
                int lo = start, hi = other.end - m.start;
                while (hi - lo > 1) {
                    int mid = lo + (hi - lo) / 2;
                    if (blocked(mid))
                        lo = mid;
                    else
                        hi = mid;
                }
                next = std::max(next, hi);
            }
        }
    }
    return next;
}
int Calendar::fit(const Leg &leg, int t, int limit) const {
    while (t + leg.duration < limit) {
        int next = next_start(leg, t);
        if (next == t)
            return t;
        t = next;
    }
    return -1;
}
void Calendar::add(Booking b) {
    if (next_start(*b.leg, b.start) != b.start) {
        ++violations;
        throw std::runtime_error("Overlapping continuous trajectories");
    }
    insert_booking(b);
}
void Calendar::insert_booking(Booking b) {
    for (const auto &relative : b.leg->moves) {
        const auto m = relative.shifted(b.start);
        size_t index = booked.size();
        booked.push_back(m);
        for (int k = m.start / 25; k <= (m.end - 1) / 25; ++k) {
            unsigned bucket = static_cast<unsigned>(k);
            auto &head = windows[bucket / page_size][bucket % page_size];
            entries.push_back({index, head});
            head = entries.size();
        }
    }
}

Roads::Roads(bool supply, const std::vector<double> &row_ends, bool two_way,
             const std::vector<CrossAisle> &cross_aisles)
    : ends(row_ends.empty() ? std::vector<double>(8,right) : row_ends), crossings(cross_aisles),
      speed(supply ? 1.2 : 1.6), length(supply ? .780 : .650), width(supply ? .640 : .600),
      half(.9 - std::sqrt(length * length + width * width) / 2 - .05),
      calendar(std::sqrt(length * length + width * width) + .10, two_way ? length : 0, width),
      bidirectional(two_way),
      radius(std::sqrt(length * length + width * width) / 2) {}
Region Roads::area(int c, double turn_x) const {
    if (c == gate)
        return {home().x, half, home().y - half, home().y + half};
    if (c == west || c == east) {
        double x = c == west ? 0 : turn_x;
        return {x - half, x + half, -half, (ends.size()-1) * row_gap + half};
    }
    double y = c * row_gap;
    return {-half, std::max(ends.at(c), turn_x) + half, y - half, y + half};
}
void Roads::drive(Leg &leg, Point a, Point b, double velocity, bool reverse, double &heading) const {
    double distance = a.distance(b);
    if (distance < 1e-8)
        return;
    auto angle = [](double r) { return std::atan2(std::sin(r), std::cos(r)); };
    double target = angle(std::atan2(b.y - a.y, b.x - a.x) + (reverse ? pi : 0));
    double rotation = std::isnan(heading) ? 0 : angle(target - heading);
    if (std::abs(rotation) > 1e-7) {
        int stop = leg.duration + ticks(std::abs(rotation) / (pi / 2));
        leg.moves.emplace_back(a, a, leg.duration, stop, heading, rotation);
        leg.duration = stop;
    }
    heading = target;
    int end = leg.duration + std::max(1, ticks(distance / velocity));
    leg.moves.emplace_back(a, b, leg.duration, end, heading);
    leg.duration = end;
}
void Roads::dock(Leg &leg, const Rack *r, bool inward, double &heading) const {
    if (width / 2 + .05 > 1.008 / 2 || length / 2 + .05 > 1.110 / 2)
        throw std::runtime_error("Insufficient dock clearance");
    Point p = approach(r), q = bay(r);
    int start = leg.duration;
    drive(leg, inward ? p : q, inward ? q : p, dock_speed, !inward, heading);
    if (inward)
        leg.dock_ticks = leg.duration - start;
}
Leg Roads::compile(const Rack *from, const Rack *to, const std::vector<int> &channel,
                   bool pass_right) const {
    double turn_x = 0;
    auto turn = std::find(channel.begin(), channel.end(), east);
    if (turn != channel.end()) turn_x = east_between(*(turn-1), *(turn+1));
    std::vector<Point> points(channel.size() + 1);
    points.front() = from ? approach(from) : home();
    points.back() = to ? approach(to) : home();
    std::vector<Region> portals;
    for (size_t i = 1; i < channel.size(); ++i) {
        Region p = area(channel[i - 1], turn_x).intersection(area(channel[i], turn_x));
        portals.push_back(p);
        points[i] = {(p.x0 + p.x1) / 2, (p.y0 + p.y1) / 2};
    }
    for (int sweep = 0; sweep < 6; ++sweep)
        for (size_t j = 0; j < portals.size(); ++j) {
            size_t i = sweep % 2 == 0 ? j : portals.size() - 1 - j;
            points[i + 1] = portals[i].shortest_bend(points[i], points[i + 2]);
        }
    Leg leg;
    double heading = std::numeric_limits<double>::quiet_NaN();
    if (from)
        dock(leg, from, false, heading);
    for (size_t i = 0; i < channel.size(); ++i) {
        Region region = area(channel[i], turn_x);
        Point a = points[i], b = points[i + 1];
        if (!region.contains(a) || !region.contains(b))
            throw std::runtime_error("Path leaves corridor");
        bool aisle = channel[i] < west;
        int direction = channel[i] % 2 == 0 ? 1 : -1;
        if (aisle && (b.x - a.x) * direction < -1e-7)
            throw std::runtime_error("Wrong way in one-way aisle");
        if (pass_right && a.distance(b) > 5) {
            Point mid = a.blend(b, .5);
            if (aisle)
                mid.y = channel[i] * row_gap - direction * half * .82;
            else
                mid.x = (channel[i] == east ? turn_x : 0) + ((b.y > a.y) - (b.y < a.y)) * half * .82;
            if (!region.contains(mid))
                throw std::runtime_error("Invalid lateral clearance");
            drive(leg, a, mid, speed, false, heading);
            a = mid;
        }
        drive(leg, a, b, speed, false, heading);
    }
    if (to)
        dock(leg, to, true, heading);
    return leg;
}
std::vector<std::vector<int>> Roads::channels(const Rack *from, const Rack *to) const {
    int exit = from ? (from->row % 2 == 0 ? east : west) : west,
        entry = to ? (to->row % 2 == 0 ? west : east) : west;
    if (from && to && from->row == to->row && (to->col - from->col) * (from->row % 2 == 0 ? 1 : -1) >= 0)
        return {{from->row}};
    int head = from ? from->row : gate, tail = to ? to->row : gate;
    if (exit == entry)
        return {{head, exit, tail}};
    std::vector<std::vector<int>> result;
    for (int cross = exit == west ? 0 : 1; cross < int(ends.size()); cross += 2)
        result.push_back({head, exit, cross, entry, tail});
    return result;
}
const std::vector<Leg> &Roads::routes(const Rack *a, const Rack *b) {
    if (bidirectional && a && b && a->id==b->id)
        throw std::invalid_argument("Use a single service at an occupied bay");
    auto key = std::make_pair(a ? a->id : -1, b ? b->id : -1);
    auto [it, inserted] = cache.try_emplace(key);
    auto &legs = it->second;
    if (inserted) {
        if (bidirectional) {
            int ar=a?a->row:3, br=b?b->row:3;
            if (ar==br)
                legs.push_back(two_way_route(a,b,0,true));
            else {
                legs.push_back(two_way_route(a,b,0,false));
                if (a && b) legs.push_back(two_way_route(a,b,east_between(ar,br),false));
                for (const auto &cross : crossings) {
                    if (std::min(ar,br) < cross.first_row || std::max(ar,br) > cross.last_row) continue;
                    const double center = 1.904 + (cross.column - 1) * 2.008;
                    legs.push_back(two_way_route(a,b,center,false));
                    legs.back().uses_cross_aisle = true;
                }
            }
        } else for (const auto &c : channels(a, b)) {
            legs.push_back(compile(a, b, c, false));
            legs.push_back(compile(a, b, c, true));
        }
        std::stable_sort(legs.begin(), legs.end(),
                         [](const Leg &x, const Leg &y) { return x.duration < y.duration; });
    }
    return legs;
}
int Roads::estimate(const Rack *from, const Rack *to) {
    if (bidirectional && from && to && from->id==to->id) return 0;
    if (bidirectional || !from || !to)
        return free_flow(from, to);
    double x1 = x(from), x2 = x(to), distance;
    int dir = from->row % 2 == 0 ? 1 : -1, turns = 2;
    if (from->row == to->row && (x2 - x1) * dir >= 0)
        distance = std::abs(x2 - x1);
    else {
        bool east_exit = dir == 1, east_entry = to->row % 2 != 0;
        turns = 4;
        if (east_exit == east_entry) {
            double end = east_exit ? east_between(from->row, to->row) : 0;
            distance = std::abs(end-x1)+std::abs(end-x2)+row_gap*std::abs(from->row-to->row);
        } else {
            distance = std::numeric_limits<double>::infinity();
            for (int r = east_exit ? 1 : 0; r < int(ends.size()); r += 2) {
                double end = east_between(r,east_exit ? from->row : to->row);
                double approach_dist = east_exit ? end-x1+x2 : x1+end-x2;
                distance = std::min(distance,approach_dist+end+row_gap*(std::abs(from->row-r)+std::abs(to->row-r)));
            }
            turns = 6;
        }
    }
    return ticks(distance / speed + turns + 2 * approach(from).distance(bay(from)) / dock_speed);
}
Booking Roads::reserve(const Rack *a, const Rack *b, int earliest, int ready) {
    Booking best;
    for (const auto &route : routes(a, b)) {
        int depart = std::max(earliest, ready + route.dock_ticks - route.duration);
        int start = calendar.fit(route, depart, best.leg ? best.end() : std::numeric_limits<int>::max());
        if (start >= 0)
            best = {&route, start};
    }
    if (!best.leg)
        throw std::runtime_error("Unreachable destination");
    // fit checked this exact departure; the calendar remains unchanged during route selection.
    const int free_depart = std::max(earliest, ready + best.leg->dock_ticks - best.leg->duration);
    const int delay = best.start - free_depart;
    traffic_delay += delay;
    if (best.leg->uses_cross_aisle) {
        ++crossing_legs;
        crossing_delay += delay;
    }
    calendar.insert_booking(best);
    return best;
}
} // namespace qf
