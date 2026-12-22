#include "replay.hpp"
#include <iostream>
#include <locale>
int main(int argc, char **argv) {
    using namespace qf;
    try {
        std::locale::global(std::locale::classic());
        std::vector<std::string> args(argv + 1, argv + argc);
        auto has = [&](const std::string &key) {
            return std::find(args.begin(), args.end(), key) != args.end();
        };
        auto get = [&](const std::string &key, const std::string &value = "") {
            auto it = std::find(args.begin(), args.end(), key);
            if (it != args.end() && ++it != args.end())
                return *it;
            if (value.empty())
                throw std::invalid_argument("Missing " + key);
            return value;
        };
        if (has("--check")) {
            checks(std::cout);
            return 0;
        }
        Model model(get("--input"));
        std::cout << std::setprecision(15);
        if (has("--interrack-times") || has("--slot-times") || has("--supply-slot-times")) {
            Roads roads(has("--supply-slot-times"),model.row_ends,model.bidirectional,model.crossings);
            if (has("--interrack-times")) {
                for (auto &a : model.racks) {
                    bool first = true;
                    for (auto &b : model.racks) {
                        if (!first)
                            std::cout << ',';
                        first = false;
                        std::cout << seconds(roads.estimate(&a, &b));
                    }
                    std::cout << '\n';
                }
            } else {
                std::cout << "rack,roundtrip_s\n";
                for (auto &r : model.racks)
                    csv(std::cout, r.id,
                        seconds(roads.free_flow(nullptr, &r) + roads.free_flow(&r, nullptr)));
            }
            return 0;
        }
        auto policy = get("--policy", "adaptive");
        if (policy != "adaptive" && policy != "dedicated")
            throw std::invalid_argument("Unknown allocation policy");
        if (get("--bins", "1") != "1")
            throw std::invalid_argument("Only one order per trip is supported");
        Config config;
        config.pick = std::stoi(get("--pick", "12"));
        config.supply = std::stoi(get("--supply", "6"));
        config.bag = std::stoi(get("--bag", "2"));
        config.refill_stations = std::stoi(get("--refill-stations", "1"));
        config.refill_buffer = std::stoi(get("--refill-buffer", "0"));
        config.paired_refill = has("--paired-refill");
        config.refill_ledger = has("--refill-ledger");
        config.stops = std::stoi(get("--stops", "4"));
        config.promise = std::stod(get("--promise", "30"));
        config.latency = std::stod(get("--latency", "0.2"));
        config.vehicle_cost = std::stod(get("--vehicle-cost", "2"));
        config.adaptive = policy == "adaptive";
        config.day_only = has("--day-only");
        config.preinstalled = has("--preinstalled");
        config.external_pose_audit = has("--external-pose-audit");
        config.charging = has("--opportunity-charging");
        if (has("--annual-pick-cost")) {
            annual_pick_cost(model,get("--annual-pick-cost"),get("--out"),config,std::stoi(get("--workers","8")),has("--fleet-metrics"));
            return 0;
        }
        replay(model, get("--out"), config);
        return 0;
    } catch (const std::exception &error) {
        std::cerr << error.what() << '\n';
        return 1;
    }
}
