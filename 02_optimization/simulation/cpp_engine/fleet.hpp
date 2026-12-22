#pragma once
#include "traffic.hpp"
#include <bitset>
#include <fstream>
#include <functional>
#include <iomanip>
#include <set>
#include <utility>

namespace qf {
template <class First, class... Rest>
void csv(std::ostream &out, const First &first, const Rest &...rest) {
    if (!out) return;
    out << first;
    ((out << ',' << rest), ...);
    out << '\n';
}

// The current tray types use at most 16 cells. Keep common cell states inline
// while retaining set semantics for larger trays and other cell identifiers.
class OccupiedCells {
    std::bitset<64> cells;
    std::set<int> extra;
    bool fits(int cell) const { return cell >= 0 && static_cast<size_t>(cell) < cells.size(); }
  public:
    void insert(int cell) {
        if (fits(cell)) cells.set(cell);
        else extra.insert(cell);
    }
    bool erase(int cell) {
        if (!fits(cell)) return extra.erase(cell) != 0;
        bool occupied = cells.test(cell);
        cells.reset(cell);
        return occupied;
    }
    size_t size() const { return cells.count() + extra.size(); }
};

struct Tray {
    int id, rack, units;
    double z, kg;
    OccupiedCells occupied;
};
struct Demand {
    int id, release, units, missing, bag;
    double delivery;
    int last = 0, picked = 0;
};
struct Request {
    int order, tray, first, second;
    double weight, volume;
};
struct Service {
    int prep, transfer, reset;
    Service(double d, bool supply, bool retrieve)
        : prep(ticks(supply && !retrieve ? 2 : 2 + 2 * d / .4)), transfer(ticks(supply ? 4 : 2)),
          reset(ticks(retrieve ? 2 : 2 + 2 * d / .4)) {}
};
struct Stop {
    Rack *rack;
    Tray *tray;
    int count, first, second, order;
    std::function<void()> transfer;
    bool retrieve = false;
};
struct TaskNotice {
    int id, vehicle, rack, tray, order, first, second;
};
class Handshake {
    std::map<int, int> flags;
    std::set<int> completed;

  public:
    void ack(int id, bool robot) { flags[id] |= robot ? 1 : 2; }
    bool commit(int id, bool docked, bool ready, const std::function<void()> &change) {
        if (completed.count(id) || flags[id] != 3 || !docked || !ready)
            return false;
        change();
        completed.insert(id);
        return true;
    }
};
class Radio {
    std::vector<std::vector<Move>> paths;

  public:
    explicit Radio(int count) : paths(count) {}
    int overlaps = 0, frames = 0, swept = 0;
    double closest = std::numeric_limits<double>::infinity();
    void travel(int robot, Booking b) {
        if (paths.empty()) return;
        for (const auto &m : b.leg->moves)
            paths[robot].push_back(m.shifted(b.start));
    }
    void dwell(int robot, Booking b, int until) {
        if (paths.empty()) return;
        const auto &m = b.leg->moves.back();
        paths[robot].emplace_back(m.b, m.b, b.end(), until, m.heading + m.turn);
    }
    void example(std::ostream &out) const;
    void audit(double diameter, double length=0, double width=0, std::ostream *pose_input=nullptr);
};
class Fleet {
    bool supply;
    Handshake bus;
    std::vector<std::function<void(const TaskNotice &)>> subscribers;
    std::set<int> endpoints;
    std::map<int, std::vector<int>> active_returns;

  public:
    // Charge is stored in equivalent operating ticks, including traffic and service waits.
    int capacity, rate, min_charge;
    static constexpr int departure_budget = 600 * 5, plug_delay = 30 * 5;
    std::vector<int> returned, charge;
    long long credited = 0;
    int charge_holds = 0;
    int charge_at(int vehicle, int time) const;
    void account_trip(int vehicle, int dispatch, int end);
    Roads roads;
    Radio radio;
    std::vector<int> available;
    std::map<int, int> delivered;
    std::set<int> parallel;
    long long wait = 0, busy = 0;
    int finish = 0, trips = 0, visits = 0;
    Fleet(int size, bool inbound, const std::vector<double> &row_ends = {}, bool two_way=false,
          bool charging=false, bool record_paths=true, const std::vector<CrossAisle> &crossings = {});
    int tour(const std::vector<Stop> &, int release, int lag, std::ostream *trace, int order,
             bool retrieve = false);
};
} // namespace qf
