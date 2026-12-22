#include "replay.hpp"
#include <tuple>
namespace qf {
Stop Model::pick(const Request &q) {
    auto &tray = trays.at(q.tray);
    auto &order = orders.at(q.order);
    int n = q.second >= 0 ? 2 : 1;
    return {&rack(q), &tray, n, q.first, q.second, q.order, [&tray, &order, q, n] {
                if (!tray.occupied.erase(q.first) || (n == 2 && !tray.occupied.erase(q.second)))
                    throw std::runtime_error("Repeated unit");
                order.picked += n;
            }};
}
using Requests = std::vector<const Request *>;
static void remove(Requests &list, const Request *q) {
    list.erase(std::find(list.begin(), list.end(), q));
}

class Allocator {
    Model &data;
    Fleet &fleet;
    const Config &config;
    int lag;
    int deadline(const Demand &o) const { return o.release + ticks(60 * (config.promise - o.delivery)); }
    auto priority(const Request *q) const {
        auto &o = data.orders.at(q->order);
        return std::make_tuple(std::min(deadline(o), o.release + ticks(300)), o.release, o.id);
    }
    int at_stop(int depart, Rack *previous, const Request &q, int decision) {
        auto &r = data.rack(q);
        Service s(std::abs(data.trays.at(q.tray).z - 1.2), false, false);
        int ready = std::max(r.ready, decision + lag) + s.prep + fleet.roads.dock_lead(&r);
        return std::max(depart + fleet.roads.estimate(previous, &r), ready) + s.transfer + lag;
    }
    double cost(const Demand &o, int arrival) const {
        int ready = std::max(o.last, arrival) + ticks(25);
        return seconds(ready - o.release) + 1.5 * seconds(std::max(0, ready - o.release - ticks(300))) +
               4 * seconds(std::max(0, ready - deadline(o)));
    }
    Requests choose(const Requests &pool, int now) {
        auto *first = *std::min_element(pool.begin(), pool.end(),
                                        [&](auto a, auto b) { return priority(a) < priority(b); });
        Requests chosen{first}, visible;
        for (auto *q : pool)
            if (q->order == first->order && q != first)
                visible.push_back(q);
        auto times = fleet.available;
        std::sort(times.begin(), times.end());
        double pressure =
            1. - double(std::count_if(times.begin(), times.end(), [now](int t) { return t <= now; })) /
                     times.size();
        double vehicle_weight =
            config.vehicle_cost *
            (.45 + 1.4 * pressure + .5 * std::min(1., pool.size() / (2. * times.size())));
        int at = at_stop(now + lag, nullptr, *first, now);
        double weight = first->weight, volume = first->volume;
        while (int(chosen.size()) < config.stops) {
            auto &last = data.rack(*chosen.back());
            int direct = at + fleet.roads.estimate(&last, nullptr);
            int other = times.size() == 1 ? direct : std::max(now, times[1]);
            const Request *best = nullptr;
            double best_gain = 0;
            int best_at = 0;
            for (auto *q : visible) {
                auto &r = data.rack(*q);
                if (weight + q->weight > 19 || volume + q->volume > 45 ||
                    r.zone != data.rack(*first).zone ||
                    std::any_of(chosen.begin(), chosen.end(),
                                [&](auto *picked) { return data.rack(*picked).id == r.id; }))
                    continue;
                int solo = at_stop(other + lag, nullptr, *q, other) + fleet.roads.estimate(&r, nullptr);
                int next_at = at_stop(at, &last, *q, now);
                int combined = next_at + fleet.roads.estimate(&r, nullptr);
                double saved = seconds(direct - now + solo - other - (combined - now));
                auto &o = data.orders.at(first->order);
                double gain =
                    vehicle_weight * saved - (cost(o, combined) - cost(o, std::max(direct, solo)));
                if (gain > best_gain) {
                    best = q;
                    best_gain = gain;
                    best_at = next_at;
                }
            }
            if (!best)
                break;
            chosen.push_back(best);
            remove(visible, best);
            at = best_at;
            weight += best->weight;
            volume += best->volume;
        }
        return chosen;
    }

  public:
    Allocator(Model &d, Fleet &f, const Config &c)
        : data(d), fleet(f), config(c), lag(ticks(c.latency)) {}
    void adaptive(std::ostream &trace) {
        size_t cursor = 0;
        int now = 0;
        Requests waiting;
        while (cursor < data.requests.size() || !waiting.empty()) {
            now = std::max(now, *std::min_element(fleet.available.begin(), fleet.available.end()));
            if (waiting.empty())
                now = std::max(now, data.orders.at(data.requests[cursor].order).release);
            while (cursor < data.requests.size() &&
                   data.orders.at(data.requests[cursor].order).release <= now)
                waiting.push_back(&data.requests[cursor++]);
            Requests chosen = choose(waiting, now);
            std::vector<Stop> stops;
            for (auto *q : chosen)
                stops.push_back(data.pick(*q));
            auto &o = data.orders.at(chosen.front()->order);
            o.last = std::max(o.last, fleet.tour(stops, now, lag, &trace, o.id));
            for (auto *q : chosen)
                remove(waiting, q);
        }
    }
    void dedicated(std::ostream &trace) {
        std::vector<int> sequence;
        std::map<int, Requests> groups;
        for (auto &q : data.requests) {
            if (!groups.count(q.order))
                sequence.push_back(q.order);
            groups[q.order].push_back(&q);
        }
        for (int id : sequence) {
            auto &pending = groups[id];
            auto &o = data.orders.at(id);
            while (!pending.empty()) {
                const Request *next = pending.front();
                std::vector<Stop> stops;
                std::set<int> used;
                double weight = 0, volume = 0;
                while (next) {
                    auto &r = data.rack(*next);
                    stops.push_back(data.pick(*next));
                    remove(pending, next);
                    used.insert(r.id);
                    weight += next->weight;
                    volume += next->volume;
                    next = nullptr;
                    if (int(stops.size()) >= config.stops)
                        break;
                    int best = std::numeric_limits<int>::max();
                    for (auto *q : pending) {
                        auto &candidate = data.rack(*q);
                        if (used.count(candidate.id) || candidate.zone != r.zone ||
                            weight + q->weight > 19 || volume + q->volume > 45)
                            continue;
                        int time = fleet.roads.free_flow(&r, &candidate);
                        if (time < best) {
                            next = q;
                            best = time;
                        }
                    }
                }
                o.last = std::max(o.last, fleet.tour(stops, o.release, lag, &trace, id));
            }
        }
    }
};
void dispatch(Model &data, Fleet &fleet, const Config &config, std::ostream &trace) {
    Allocator allocator(data, fleet, config);
    if (config.adaptive)
        allocator.adaptive(trace);
    else
        allocator.dedicated(trace);
}
} // namespace qf
