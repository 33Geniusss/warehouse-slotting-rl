#pragma once

#include <algorithm>
#include <array>
#include <unordered_map>
#include <cmath>
#include <limits>
#include <map>
#include <stdexcept>
#include <string>
#include <vector>

namespace qf {
constexpr double pi = 3.14159265358979323846;
inline int ticks(double seconds) { return static_cast<int>(std::ceil(seconds * 5 - 1e-9)); }
inline double seconds(int tick) { return tick / 5.0; }

struct Point {
    double x = 0, y = 0;
    double distance(Point b) const {
        double dx = x - b.x, dy = y - b.y;
        return std::sqrt(dx * dx + dy * dy);
    }
    Point blend(Point b, double f) const { return {x + (b.x - x) * f, y + (b.y - y) * f}; }
};

struct Region {
    double x0, x1, y0, y1;
    bool contains(Point p) const {
        return p.x >= x0 - 1e-8 && p.x <= x1 + 1e-8 && p.y >= y0 - 1e-8 && p.y <= y1 + 1e-8;
    }
    Region intersection(Region b) const {
        Region r{std::max(x0, b.x0), std::min(x1, b.x1), std::max(y0, b.y0), std::min(y1, b.y1)};
        if (r.x0 > r.x1 || r.y0 > r.y1)
            throw std::runtime_error("Disconnected corridors");
        return r;
    }
    Point shortest_bend(Point a, Point b) const;
};

struct Move {
    Point a, b;
    int start, end;
    double heading, turn, stop_distance;
    Move(Point a, Point b, int start, int end, double heading = 0, double turn = 0)
        : a(a), b(b), start(start), end(end), heading(heading), turn(turn) {
        double speed = end > start ? a.distance(b) / seconds(end - start) : 0;
        stop_distance = .2 * speed + speed * speed / 3;
    }
    Move shifted(int delta) const {
        Move result = *this;
        result.start += delta;
        result.end += delta;
        return result;
    }
    Point at(int tick) const { return a.blend(b, double(tick - start) / (end - start)); }
};

struct CrossAisle { int column, first_row, last_row; };

struct Leg {
    std::vector<Move> moves;
    int duration = 0, dock_ticks = 0;
    bool uses_cross_aisle = false;
};
struct Booking {
    const Leg *leg = nullptr;
    int start = 0;
    int end() const { return start + leg->duration; }
};
struct Rack {
    int id, row, col, side;
    std::string zone;
    int ready = 0;
};

// Physical footprint at all times on the common time interval [lo, hi].
bool boxes_conflict(const Move &, const Move &, double lo, double hi,
                    double length, double width, bool reserve);
bool rack_clear(const Move &, double length, double width, const std::vector<double> &ends,
                const std::vector<CrossAisle> &crossings = {});

class Calendar {
    double length, width;
    double separation;
    // Each absolute motion is stored once. A window holds a linked list of
    // indices into the day-local arrays; zero is the empty-list sentinel.
    struct Entry { size_t move, next; };
    static constexpr unsigned page_size = 128;
    std::unordered_map<unsigned, std::array<size_t, page_size>> windows;
    std::vector<Move> booked;
    std::vector<Entry> entries;
    void insert_booking(Booking);
    friend class Roads;
    int next_start(const Leg &, int) const;

  public:
    explicit Calendar(double gap, double l=0, double w=0) : length(l), width(w), separation(gap) {}
    int violations = 0;
    int fit(const Leg &, int, int) const;
    void add(Booking);
};

class Roads {
    static constexpr double right = 43.968, row_gap = 4.42, dock_speed = .5;
    static constexpr int west = 1000, east = 1001, gate = 1002;
    std::vector<double> ends;
    std::vector<CrossAisle> crossings;
    double east_between(int a, int b) const {
        if (a > b) std::swap(a, b);
        return *std::max_element(ends.begin()+a, ends.begin()+b+1);
    }
    double speed, length, width, half;
    Calendar calendar;
    std::map<std::pair<int,int>, std::vector<Leg>> cache;
    static double x(const Rack *r) { return 1.904 + (r->col - 1) * 2.008; }
    static Point home() { return {-1.7, 3 * row_gap}; }
    Point approach(const Rack *r) const { return {x(r), r->row * row_gap + r->side * .68 * half}; }
    Point bay(const Rack *r) const { return {x(r), r->row * row_gap + r->side * 1.455}; }
    Region area(int corridor, double turn_x) const;
    void drive(Leg &, Point, Point, double, bool, double &) const;
    void dock(Leg &, const Rack *, bool, double &) const;
    Leg two_way_route(const Rack *, const Rack *, double connector, bool direct) const;
    Leg compile(const Rack *, const Rack *, const std::vector<int> &, bool) const;
    std::vector<std::vector<int>> channels(const Rack *, const Rack *) const;
    const std::vector<Leg> &routes(const Rack *, const Rack *);

  public:
    explicit Roads(bool supply, const std::vector<double> &row_ends = {}, bool two_way = false,
                   const std::vector<CrossAisle> &crossings = {});
    bool bidirectional;
    double body_length() const { return length; }
    double body_width() const { return width; }
    double radius;
    int crossing_legs = 0;
    long long traffic_delay = 0, crossing_delay = 0;
    int free_flow(const Rack *a, const Rack *b) { return routes(a, b).front().duration; }
    int dock_lead(const Rack *r) const { return ticks(1 + (bidirectional ? 1.455 : approach(r).distance(bay(r))) / dock_speed); }
    int estimate(const Rack *, const Rack *);
    void recycle_geometry(Roads &other) { cache.swap(other.cache); if(cache.size()>24000) cache.clear(); }
    Booking reserve(const Rack *, const Rack *, int earliest, int ready);
    int violations() const { return calendar.violations; }
};
} // namespace qf
