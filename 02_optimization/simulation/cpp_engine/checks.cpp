#include "replay.hpp"
namespace qf {
void checks(std::ostream &out) {
    auto check = [&](bool ok, const char *label) {
        if (!ok)
            throw std::runtime_error(std::string("Check failed: ") + label);
        out << "PASS " << label << '\n';
    };
    OccupiedCells cells;
    for (int id : {0, 15, 63, 64, 130, 15}) cells.insert(id);
    auto copy = cells;
    check(copy.size()==5 && copy.erase(63) && !copy.erase(63) && copy.erase(130) &&
          !copy.erase(-1) && copy.size()==3 && cells.size()==5,
          "inline and overflow cells preserve independent inventory");
    Fleet fleet(2, false);
    Stop first{}, second{};
    first.order = 17;
    second.order = 18;
    bool rejected = false;
    try {
        fleet.tour({first, second}, 0, 0, nullptr, 17);
    } catch (const std::invalid_argument &) {
        rejected = true;
    }
    check(rejected && fleet.trips == 0, "mixed-order tour rejected before dispatch");
    Service service(.6, false, false);
    check(service.prep + service.transfer == ticks(7) &&
              service.prep + service.transfer + service.reset == ticks(12),
          "base lift timing");
    Handshake bus;
    int deliveries = 0;
    auto deliver = [&] { deliveries += 2; };
    bus.ack(1, true);
    check(!bus.commit(1, true, true, deliver), "late cabinet confirmation holds release");
    bus.ack(1, false);
    check(!bus.commit(1, false, true, deliver) && !bus.commit(1, true, false, deliver),
          "dock and lift interlocks");
    bus.commit(1, true, true, deliver);
    bus.ack(1, false);
    bus.commit(1, true, true, deliver);
    check(deliveries == 2, "two-cell batch with duplicate command produces exactly two units");
    Leg horizontal{{Move({-1, .137}, {1, .137}, 0, 1)}, 1};
    Leg vertical{{Move({.057, -1}, {.057, 1}, 0, 1)}, 1};
    Calendar crossing(.8);
    crossing.add({&horizontal, 0});
    check(crossing.fit(vertical, 0, 200) == 1,
          "crossing between broadcasts blocked without a shared waypoint");
    Leg slow{{Move({-1, .137}, {1, .137}, 0, 20)}, 20};
    Leg clear{{Move({-1, 1.237}, {1, 1.237}, 0, 20)}, 20};
    Calendar parallel(.8);
    parallel.add({&slow, 0});
    check(parallel.fit(clear, 0, 200) == 0,
          "simultaneous parallel metric trajectories with braking clearance");
    Region passage{.123, .789, .017, .621};
    auto bend = passage.shortest_bend({-2, .213}, {3, .483});
    check(passage.contains(bend) && std::abs(bend.y - (.213 + (bend.x + 2) * .27 / 5)) < 1e-8,
          "arbitrary continuous portal crossing lies on the shortest chord");
    Rack rack{1, 3, 11, 1, ""}, neighbor{2, 3, 9, 1, ""};
    Roads roads(false);
    auto a = roads.reserve(nullptr, &rack, 0, 0);
    auto last = a.leg->moves.back();
    check(std::abs(last.a.x - last.b.x) < 1e-8 && std::abs(std::cos(last.heading)) < 1e-8,
          "dock entered aligned with the physical opening");
    auto b = roads.reserve(nullptr, &neighbor, a.end() + 4, 0);
    auto exit = roads.reserve(&rack, nullptr, b.start + 1, 0);
    auto reverse = exit.leg->moves.front();
    check((reverse.b.y - reverse.a.y) * std::sin(reverse.heading) < 0,
          "reverse out of the bay without flipping body heading");
    auto exit_b = roads.reserve(&neighbor, nullptr, b.end() + 5, 0);
    Radio pos(2);
    pos.travel(0, a);
    pos.dwell(0, a, exit.start);
    pos.travel(0, exit);
    pos.travel(1, b);
    pos.dwell(1, b, exit_b.start);
    pos.travel(1, exit_b);
    pos.audit(2 * roads.radius);
    check(!roads.violations() && !pos.overlaps, "two dock approaches and merge with reserved traffic");
    Radio pass(2);
    pass.travel(0, a);
    pass.dwell(0, a, b.end() + 5);
    pass.travel(1, b);
    pass.audit(2 * roads.radius);
    check(!pass.overlaps && pass.closest < 1.85, "passing a fully docked vehicle");
    Radio bad(2);
    bad.travel(0, a);
    bad.travel(1, a);
    bad.audit(2 * roads.radius);
    check(bad.overlaps > 0 && bad.swept > 0,
          "independent pose and swept audits detect deliberately overlapping motions");
    Move eastbound({0,-.38},{8,-.38},0,25), westbound({8,.38},{0,.38},0,25,pi);
    Move wrong_side({8,-.38},{0,-.38},0,25,pi);
    Move across({4,-.38},{4,1.455},5,20,pi/2);
    for (bool supply : {false,true}) {
        double l=supply?.780:.650, w=supply?.640:.600;
        check(!boxes_conflict(eastbound,westbound,0,25,l,w,true),
              "opposing right-hand rectangular bodies can pass with braking margin");
        check(boxes_conflict(eastbound,wrong_side,0,25,l,w,true) &&
              boxes_conflict(across,westbound,5,20,l,w,true),
              "head-on and cross-to-bay conflicts detected between broadcasts");
    }
    Calendar reserved(0,.650,.600);
    Leg approaching{{westbound},25}, turning{{across},20}, passing{{eastbound},25};
    reserved.add({&approaching,0});
    int yield_until=reserved.fit(turning,0,200);
    check(reserved.fit(passing,0,200)==0 && yield_until>0,
          "opposing straight trip proceeds while left turn yields its crossing interval");
    reserved.add({&turning,yield_until});
    Move lead({1,-.38},{9,-.38},0,25);
    check(!boxes_conflict(eastbound,lead,0,25,.65,.60,false) &&
          boxes_conflict(eastbound,lead,0,25,.65,.60,true),
          "directional braking protects following distance");
    Move pivot({.96,.43},{.96,.43},0,12,0,pi/2);
    Move neighbour({.96,1.22},{.96,1.22},0,12);
    check(!boxes_conflict(pivot,neighbour,0,0,.78,.64,false) &&
          !boxes_conflict(pivot,neighbour,12,12,.78,.64,false) &&
          boxes_conflict(pivot,neighbour,0,12,.78,.64,false),
          "turn corner contacts neighbouring vehicle only between endpoint poses");
    const std::vector<double> ends(8,43.968);
    check(rack_clear(Move(pivot.a,pivot.a,0,1,0),.78,.64,ends) &&
          rack_clear(Move(pivot.a,pivot.a,0,1,pi/2),.78,.64,ends) &&
          !rack_clear(pivot,.78,.64,ends),
          "cabinet jamb blocks intermediate turn with clear endpoint poses");
    Roads shared(false,ends,true);
    const std::vector<CrossAisle> cut{{10,2,4}};
    Roads shortcut(false,ends,true,cut);
    Rack test_first{811,2,11,1,""}, test_last{812,4,11,1,""}, test_beyond{813,5,11,1,""};
    check(shortcut.free_flow(&test_first,&test_last)<shared.free_flow(&test_first,&test_last) &&
          shortcut.free_flow(&test_first,&test_beyond)==shared.free_flow(&test_first,&test_beyond),
          "local corridor shortens only routes within its open span");
    double cx=1.904+9*2.008;
    Move along({cx,2*4.42},{cx,4*4.42},0,60,pi/2);
    Move blocked({cx,4*4.42},{cx,5*4.42},0,60,pi/2);
    check(rack_clear(along,.65,.60,ends,cut) && !rack_clear(along,.65,.60,ends) &&
          !rack_clear(blocked,.65,.60,ends,cut),"corridor opening and closed end");
    Rack far{513,0,18,1,""}, origin{0,3,2,1,""}, adjacent{1,3,3,1,""};
    int far_ticks=shared.free_flow(nullptr,&far);
    Roads uncached(false,ends,true);
    int nearby_ticks=uncached.free_flow(&origin,&adjacent);
    check(far_ticks!=nearby_ticks && shared.free_flow(&origin,&adjacent)==nearby_ticks,
          "rack IDs beyond 512 retain distinct route cache entries");
    Fleet battery(1,false,{},true,true);
    int init=battery.capacity;
    battery.account_trip(0,0,init-Fleet::departure_budget+90);
    int home=battery.returned[0], left=battery.charge[0];
    check(battery.charge_at(0,home+150)==left && battery.charge_at(0,home+151)==left+9 &&
          battery.available[0]==home+160, "charge starts after 30 seconds and departure needs only trip budget");
    battery.account_trip(0,home+160,home+165);
    check(battery.charge[0]==Fleet::departure_budget-5 &&
          battery.charge_at(0,home+ticks(3600))==init,"charge interrupts immediately and saturates at capacity");
    Rack south{41,2,5,-1,"Ambient"},north{42,2,5,1,"Ambient"};
    auto direct=shared.reserve(&south,&north,0,0);
    check(std::all_of(direct.leg->moves.begin(),direct.leg->moves.end(),[&](const Move &m){
              return std::abs(m.a.x-m.b.x)<1e-9 && rack_clear(m,.65,.60,ends);
          }),"opposite bay reached mid-aisle without an end loop");
}
} // namespace qf
