# AI Engineer: changelog

## 0.22.0 (2026-12-28)

- In Multiplayer Rewrite, both hosts and guests can assign engineers to trains their game controls. An engineer keeps control of the train while working. Everyone in a session needs 0.22.0.

## 0.21.2 (2026-12-27)

- On locomotives with adjustable sanders, the engineer now uses less sand when a light application is enough. Full sand is still available when grip is poor.

## 0.21.1 (2026-12-23)

- Fixed: hand brakes stay set on cars the engineer couples to until the train is ready to leave, so a cut on a grade no longer rolls away at pickup. If you take over after a pickup, release them yourself.
- Fixed: before reversing at a switch, the engineer checks that the end of the train is clear, and pulls farther if it isn't.
- Fixed: a steam engineer no longer stops to rest while a heavy train is still creeping forward.
- With Realistic Brakes, steam engineers wait for the car brakes to release before pulling, and work the engine against them much less while switching.
- Fixed: on the tablet map, the button to couple to a cut's west end is always on the left and the east end on the right.

## 0.21.0 (2026-12-23)

- Hold and resume orders, preview jobs, queue waits and restore saved assignments from Engineers.
- See every crew in Fleet, check its next stop and read its decision log.
- Pick a freight job to drive with the conductor, or hand it to an engineer.
- Railroad Contracts can show the crew working a job or waiting to start it.
- Repeat stops as a shuttle or hand over a Passenger Jobs express or local service.
- Check a locomotive before departure, send it to the service pit or have a light engine shut down after its last order.
- Steam crews start the air pump and dynamo and tend the oil cups and lubricator using onboard oil.
- Engineers can line up an empty turntable for a straight crossing.
- Choose who yields at a meet. Crews handle blocked sidings, opposing traffic and obstructed yard moves more reliably.
- With Realistic Brakes, engineers wait for air on grades, make better loaded stops and keep an American freight train secured when its brakes cannot hold the descent.
- Moving the throttle yourself takes control. Wheel slip and overheat protection no longer hand it back by accident.
- Some tablet controls follow the game's language in Czech, Polish, Russian, Chinese, Japanese and Korean.

## 0.20.0 (2026-12-16)

- Engineers load and unload their jobs' cars at warehouse machines. Turn this off in settings to work the machines yourself.
- Trains keep to the main line rather than passing sidings, keep right on double track, and no longer reverse just to avoid a yard's car track.
- Heavy trains can take a longer, easier route instead of crawling or stalling on a climb.
- Routes can cross a turntable already lined up at both ends. You still turn the bridge.
- Engineers keep to the speed limits a custom map posts on its tracks.
- When two AI trains meet head-on, one gives way and the other waits.
- Job deliveries stop on an empty through track on the first pass instead of backing in.
- The tablet shortcut (F9) equips your tablet, including the Comms Tablet, and is always shown in the mod settings.
- The conductor can plan a route while a whistle helper is working.
- The locomotive list skips demonstrators until they are restored and serviced.
- The tablet explains more order failures.
- Fixed: air hoses between picked-up cars are connected, so sorts and shunting jobs no longer wait for air.
- Fixed: a stall with Persistent Jobs when you left a station while the engineer was assembling a train.
- Fixed: with Persistent Jobs, an engineer no longer waits for good behind cars that come back onto its way. It plans the trip again.
- Fixed: a warehouse job counted a loaded car as empty after Persistent Jobs suspended it.
- Fixed: with Realistic Firing's coal fireboxes off, steam engineers feed water through its injectors (needs Realistic Firing 1.35.0).
- Fixed: AI trains closing head-on no longer run into each other.

## 0.19.4 (2026-12-12)

- Fixed: with Persistent Jobs, trains no longer stop on the road when a distant destination yard's cars are suspended.
- Fixed: picking up several cuts on one track goes straight to the next cut instead of pulling out and backing in again.
- Fixed: pickups couple only to the cut you chose, and cars in the way no longer count as arriving.
- Fixed: Undo on the tablet no longer repeats a finished order.
- Fixed: orders added after a job or yard sort wait until it finishes.
- Fixed: giving a helper a new order, or stopping it, ends helping cleanly.
- Fixed: loaded trains no longer slide past their stop on snowy downgrades with the stock brakes.
- Idle engineers use less frame time.

## 0.19.3 (2026-12-11)

- Fixed: less horn/whistle spam while shunting in yards and across crossings.
- Fixed: DE2/DE6 limit motor current as traction motors heat instead of crawling on long climbs.
- Fixed: releases the independent brake on a hauled dead locomotive with no MU cables.
- Fixed: uphill steam starts build only the steam chest pressure needed for the grade, hold brakes if wet rail can't take the train, and briefly shorten cutoff on wheel slip.

## 0.19.2 (2026-12-10)

- Through trains keep to the main line: an engineer passing a station now
  goes round its industry and yard tracks instead of cutting through them,
  unless the way round is more than about 1 km longer. Work in the yard a
  train starts or ends in is unchanged.

## 0.19.1 (2026-12-05)

- Fixed: on snowy downgrades with loaded trains (Dynamic Seasons snowdrifts),
  the engineer braked too gently and could run far past its stop. It now
  brakes as firmly as the snowy rail allows and takes snow-covered
  downgrades more slowly, so it stops much closer to where it should, with
  less wheel wear. Dry and wet rail brake as before.

## 0.19.0 (2026-12-04)

- New: helpers now work with any mix of locomotives — diesel, electric, or
  steam helpers behind a diesel, electric, or steam lead.
- New: the engineer sounds whistle and horn signals while driving (starting
  off, backing up, stopping, road crossings, and approaching stations).
- Fixed: much less sand used on dry starts, climbs, and level runs, with
  low-sand rationing when a sandbox drops below a third full while keeping
  braking sand on slippery rail.
- Fixed: better handling on wet, snowy, and icy rails (including Dynamic
  Seasons): longer braking curves, gentler brake applications to curb wheel
  slide, and holding diesel starters through cold-weather starts.
- Fixed: with Realistic Brakes, the engineer bails off the engine brake
  during service applications, keeps a light locomotive on its independent
  brake, anticipates steep downgrades, and charges the train's reservoirs
  before releasing the brakes to start downhill.
- Fixed: clicking a track near a yard overview capsule on the map (such as
  CME-A3L) picks that track instead of opening the adjacent yard.

## 0.18.0 (2026-12-01)

- New: diesel-mechanical locomotives (DM3, DM1U, and modded manual-gearbox
  locomotives). The engineer shifts through the gears as speed and load
  change, cuts throttle and retarder to zero before every shift so the
  transmission takes no power-shift damage, stages multi-box gear changes to
  prevent over-revving, starts from neutral into 1st on gearboxes like the
  DM1U, holds brakes while shifting at a stand on a grade, and eases
  throttle if the engine or fluid coupler runs hot. Moving a gear lever
  yourself hands control back to you.
- Fixed: on a steam locomotive with **Fire: You**, low water in the gauge
  glass now only warns you instead of stopping the train (low steam pressure
  still stops it).

## 0.17.0 (2026-11-28)

- New: yard sorting. On the map, a yard with two or more freight tracks (an
  Interchange Yard, or a station's freight yard) has **Sort** for it. It
  shows the plan track by track, by destination or by job; then Sort now or
  Add to the queue. The engineer pulls, sets out, and couples cars until
  each group stands coupled on its own track.
- Fixed: Add to the queue with jobs canceled the job being worked. The new
  jobs now wait until it's done, and the tablet shows them as "then ...".
- Fixed: with cars on, coupling to more cars could run far out to turn
  round, then couple loco first between the two cuts. It now couples with
  its cars first.
- Much less wheel slip: the engineer sands before the wheels slip, holds
  the throttle short of a notch that would slip, and backs off sooner when
  they do, so the wheels wear far less.
- Fixed: with Realistic Brakes, an S060 or S282 could fail to start from a
  stand. The engineer now works the S-6 independent brake's positions and
  puts the H-6 back in Running to release.
- Fixed: on steam, the engineer could leave the cutoff hooked up as the
  train drifted with the regulator shut, which damages the cylinders with
  Realistic Firing. It now notches up as speed rises and drops back to full
  gear when it shuts off.
- Fixed: with Realistic Brakes, a loco with only a car or two could run
  past its stop on its own brake. It now plans a gentler stop and brings in
  the train brake if it falls short.
- The two engineer plates at the top right of the tablet show the engineers
  you used most recently, the latest first.
- The tablet's inventory icon now matches the game's own icons.

## 0.16.2 (2026-11-23)

- Fixed: with Realistic Brakes, while you rode in a diesel's cab, the
  engineer left the train brake slightly on, so the train was slow to start
  and ran with its brakes dragging.

## 0.16.1 (2026-11-21)

- Fixed: with Persistent Jobs, an engineer sent to pick up cars at a station
  far from you could find nothing there.
- Fixed: working jobs, the engineer set your caboose aside. It now keeps a
  caboose coupled next to the loco with the train.

## 0.16.0 (2026-11-21)

- New: the conductor, for the train you drive yourself. Aboard it, press a
  track on the map and choose Conductor: route here. The Conductor tab shows
  the route, and nothing changes until you press Execute. Then you drive
  while the conductor lines the switches ahead and tells you where to stop
  and reverse. It never touches the controls, and leaves any switch you
  throw as you set it. Stand down ends it.
- You can fire a steam loco while the engineer drives: Fire: You on its card
  on the Engineers page. The engineer leaves the fire and the water to you,
  tells you when the fire goes out or steam or water runs low, and waits for
  steam if it runs out. A setting chooses what new engineers start with.
- Gentler on the throttle: it opens about a notch at a time, eases off as
  the traction motors heat up, and feels its way back up after a wheel slip.
  It uses less sand on dry rail.
- If the traction motor fuse is off, it holds the train and tells you. Turn
  the fuse back on in the cab and it carries on.
- Starting uphill, it takes up power against the brakes before letting them
  off, so the train doesn't roll back.
- When it can't get a train moving, or keep it moving, it tells you which
  loco and why, drops its orders, and holds the train on its brakes. Give it
  another order to try again.
- With cars behind it, it slows and stops on the train brake and keeps the
  independent light, putting it on fully only to hold the train once it has
  stopped.
- Setting out cars on a track that already has some, it couples to them and
  shoves them in when that's much shorter than going round.
- The Engineers page lists the loco you're on and those coupled to it, with
  a button to give it orders.
- With no steam at all, it stops and waits on any kind of move.
- Fixed: with Realistic Brakes, stepping into the cab of a steam loco the
  engineer was driving handed you the controls. When you do take a lever,
  the message now says which one.
- Fixed: with Realistic Brakes, a diesel could stand at full throttle with
  no power, or blow its traction motor fuse when the power came back.
- Performance improvements and bug fixes.
- The Comms Tablet's Engineers app has these too.

## 0.15.3 (2026-11-18)

- Your engineer keeps the loco in front on the road. A train with its cars
  ahead of the loco used to shove them all the way to the next station. Now
  it turns on a wye or loop if one is within reach and runs loco first,
  backing up only at the end, where a track needs the cars first. Short
  shoves in a yard work as before.
- Sent to pick up cars, a loco no longer goes the long way round just to
  arrive facing away from them. If turning would add more than about 1 km,
  it couples on facing the cars.
- A loco with only its tender or a second unit now counts as running light.
- Fixed: a steam loco with a tender could wait forever at "Releasing the
  brakes".
- Fixed: with Double Track, the tablet's route map page couldn't find its
  switches, so it could miss which way they were set, your engineer's route,
  and trains out on the line.
- The Comms Tablet's Engineers app has all of these too.

## 0.15.2 (2026-11-17)

- Fixed: a loco that isn't yours (a company loco, or one you spawned), picked
  on the tablet's map with "Give orders to it", now stays picked and gets its
  plate, so its first order gives it an engineer. Before, the tablet dropped
  it within a second and the order went to one of your other engineers. The
  Comms Tablet's Engineers app has the same fix.
- The tablet's top bar always shows the plate of the loco you're giving
  orders to, even when you have more engineers than fit.
- The map has a clean, flat background, as the Comms Tablet's own map has,
  instead of the booklet's worn paper and the route map's stained grid, and
  its title is darker so it reads on it. On the Comms Tablet's Engineers app
  too.

## 0.15.1 (2026-11-17)

First public release.

- Give a locomotive an engineer: send it to a track, a cut of cars, or a
  spot on the map, and it finds the route, sets the switches, and drives
  there while you run another train. Queue more orders behind it.
- Orders: go to a track (cars first or loco first), couple to either end
  of a cut, set out cars, back or ahead by car lengths, stop here, hand
  back. Fuel and Service send it to the nearest service station.
- Hand over jobs, one or several at once. It fetches each job's cars, from
  several tracks or from behind other cuts, sets them out on their tracks,
  and plans the order with the least running. Shunting jobs are worked step
  by step, waiting at the warehouse machine for you.
- The engineer's tablet: held, or fitted to a large gadget mount. It comes
  in your starting kit once per save, is sold beside the clinometer, and F9
  puts one in front of you. Its pages are a map (the game's station
  booklet), your engineers, and your jobs. With the Comms Tablet
  installed, they are its Engineers app instead.
- The Comms Radio's AI ENGINEER mode, in VR too.
- Diesel, electric, and steam. On steam it works the regulator, cutoff, and
  cylinder cocks. With Realistic Firing (newer than 1.23.0) it puts the
  automatic fireman to work; on stock steam it fires the loco itself.
- A steam helper in your own train, worked by your whistle: two long to go,
  one short to stop, three short to back.
- With Realistic Brakes it waits for the air and sets the train brake as a
  crew would.
- It keeps to the speed limits, never throws a switch under a car, couples
  at walking pace, and eases off when its wheels slip.
- Works with Skin Manager: the tablet is kept in saves and comes from the
  shops.
