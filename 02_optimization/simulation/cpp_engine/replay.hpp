#pragma once
#include "fleet.hpp"
#include <filesystem>
namespace qf {
struct Model {
    bool bidirectional=false;
    std::vector<double> row_ends;
    std::vector<CrossAisle> crossings;
    std::vector<Rack> racks;
    std::vector<Tray> trays;
    std::vector<Request> requests;
    std::map<int, Demand> orders;
    explicit Model(const std::filesystem::path &);
    Rack &rack(const Request &q) { return racks.at(trays.at(q.tray).rack); }
    Stop pick(const Request &q);
};
struct Config {
    int pick = 12, supply = 6, bag = 2, stops = 4, refill_stations = 1;
    int refill_buffer = 0;
    double promise = 30, latency = .2, vehicle_cost = 2;
    bool adaptive = true, day_only = false, charging = false, paired_refill = false;
    bool refill_ledger = false, preinstalled = false, external_pose_audit = false;
};
struct DayCost { long long busy_ticks; int complete, late5, late_deadline, ready4; };
DayCost picking_cost(Model &, const Config &, Fleet &);
void annual_pick_cost(Model &, const std::filesystem::path &, const std::filesystem::path &, const Config &, int, bool);
void dispatch(Model &, Fleet &, const Config &, std::ostream &);
void replay(Model &, const std::filesystem::path &, const Config &);
void checks(std::ostream &);
} // namespace qf
