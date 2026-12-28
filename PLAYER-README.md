# AI Engineer

Give a locomotive an engineer, as in Railroader: send it to a spot on the
map and it finds the way, sets the switches, and drives there, while you
run another train. Queue more stops, couplings, and set-outs behind it.

Diesel (including diesel-mechanical DM3 and DM1U), electric, and steam locos
(DE2, DE6, DH4, DM3, DM1U, BE2, S060, S282, and similar modded ones). On a steam
loco the engineer works the regulator, the cutoff (full gear to start,
notched up with speed), and the cylinder cocks (open while the cylinders
are cold or have water in them), and waits for steam before it moves. With Realistic Firing installed, its automatic fireman is put to
work (Shunting for yard work, Road for a run, Easing off ahead of a stop),
and his mode is put back as you left it when the engineer lets go: this needs a
Realistic Firing newer than 1.23.0. With 1.23.0 or older the engineer
still drives, but you keep the fire yourself (or with F7), and it tells you
so when it takes the loco. On stock steam the engineer fires it itself:
coal into the firebox as the work asks, the injector for the water, the
blower while it stands.

When taking a steam locomotive, the engineer opens the air pump and dynamo.
The engineer also tops up the oil cups and primes the mechanical
lubricator, even on a helper or when you fire. Keep oil in the locomotive
or tender. The engineer warns you if it needs oil and the supply runs out.
If DV Auto-Oiler is active, its settings control both jobs.

To fire it yourself, press **Fire: crew** on the loco's card on the Engineers
page so it reads **Fire: you**. The engineer then drives and leaves the fire,
water, blower, and damper to you, and gives Realistic Firing's fireman no
orders. It tells you if the fire goes out or the steam or water runs low. With
no steam left, or the water out of sight in the glass, it stops and holds the
train, and carries on by itself once you've put that right.

On an electric locomotive with a recognized overhead supply, the engineer
coasts through gaps in power and keeps the orders. If it stops without
power, check the pantograph, line voltage and main breaker. You operate
these controls. Check that your route has wire before sending the crew.

## Giving orders

The tablet follows the game's language. Some controls are available in
Czech, Polish, Russian, Chinese, Japanese and Korean. The rest appear
in English.

- **The engineer's tablet.** A tablet you hold, or fit to a large gadget
  mount in a cab, like Realistic Firing's firing tablet. You get one in
  your starting kit (once per save), it is sold beside the clinometer, and
  **F9** equips it from your inventory on desktop or puts one in front
  of you if you have none. Hold it and press its
  screen (mouse mode while held on desktop; your hand in VR). Three pages
  behind its tab bar, and a plate for each of your engineers beside the
  tabs: press one to give it orders.
  - **Map:** the game's own station booklet, page by page. Map shows the
    route map; press a station's badge, or its tab down the left (nine at
    a time, ▲ and ▼ for the rest), for its overview; press a yard's
    capsule, or its letter on the right, for the yard. The lit letter,
    pressed again, goes back up. + and – zoom; the arrows move the page;
    Show opens your loco's page. The cars are drawn on the tracks in their jobs' colors,
    your locos light, the chosen loco's route in yellow, its orders
    numbered, and each switch's setting as a green bar. Press a track, a
    cut of cars, or a loco: its orders come up at the bottom (Go to, cars
    first or loco first, or Stop at marker; Couple on either end; Work a job its cars belong
    to; Back or Ahead by car lengths), Now or After its orders.
    Press **Cars: all** to cycle through 1, 2 or 5 cars and back to all.
    Only smaller quantities appear. Choose **Leave** on a track or pick
    an end of a cut to take cars from. The engineer stops and secures
    the cars left behind. A new selection starts at all.
    For several cuts on one track, queue them in order from the near end.
    The engineer continues to the next reachable cut along the track.
  - **Engineers:** use **Previous** and **Next** to select one loco at a
    time, or open **Fleet** for the list. The roster includes your own locos, those with engineers, and the loco
    you're on with those coupled to it (a button at the top gives it
    orders); what each is doing and its orders, each with ✕; Give
    orders, Stop now / Cancel orders, Hand back. **Hand back** clears pending orders and
    returns control to you. **Fuel** sends it to the nearest service
    station selling what it runs on. **Service** opens a check of the
    train's brakes, supplies and equipment. **Route to service** replaces
    the orders and stops the loco at a repair pit. Pay at the station.
  - **Fleet** shows where crews are, who's waiting and who needs help.
    Press **Review** for an incident or **Map** to find the train.
    The ETA covers travel to the next stop only. Allow extra time for
    traffic, weather, shunting and work at the stop.
  - **Log:** on an engineer's card, review recent activity for this session.
    **Copy report** copies the locomotive's state and history to your clipboard.
    You can review it before sharing it in a bug report. Choose **Auto**,
    **Priority** or **Yield** for future meets. A crew already giving way
    finishes that move. The log shows the siding it has claimed. If crews
    report a circular wait, check the map and send one to a clear siding.
  - **Drive a job yourself.** Board your locomotive and tick one freight job on Jobs.
    Tap the movement to cycle through destinations. Plan pickup routes to
    the cut containing the first missing car. Plan delivery routes to the
    destination once the cars are coupled. Review the plan and press Execute.
    You handle the train, coupling and brakes. After each movement, dismiss
    the route and return to Jobs for the next one. To delegate the remaining
    work, select an engineer and use Do it now or Add to the queue.
  - **Jobs:** the jobs you hold (their booklets; Railroad Contracts'
    waybills become these). Tick one or several and press **Preview** to
    check pickups, set-outs and the first approach from here. **Do it now**
    replaces work. **Add to the queue** leaves the current run in place.
    If Persistent Jobs has put cars away, tick the job and press
    **Restore cars** for the yard shown. Wait for the cars to return,
    then check the preview again before sending the crew.
    The crew checks the job again when it starts. If your loco is coupled to cars that aren't
    the jobs', it uncouples from them first, where they stand. Then it
    fetches each job's cars, wherever they are: from several tracks for
    one job, and buried behind other cuts, which it couples on through and
    takes along. It takes only the job's cars from a cut: those beyond them
    it leaves where they stand, hand brakes on; those between it takes along
    and puts back after. It sets each job's cars out on its track, cars
    first, as far in as the track goes, hand brakes on, coupled to the
    job's cars already there. If cars by the entry leave no room, it
    couples to them (and the next cut, if need be) and shoves them further
    in. On shunting jobs, the crew stops on the warehouse track, loads or
    unloads its assigned cars one at a time, then takes them on. To work
    the machine yourself, turn off **Work warehouse machines for assigned
    jobs** in AI Engineer settings. The crew will wait for you. Turn in the booklets
    afterward. Queued jobs wait until the current jobs are done.
  - **Passenger Jobs:** Hand over one express or local service at a time.
    Use a light engine or one coupled only to that train's coaches. Keep the
    coaches together in one cut. The engineer collects them, waits for
    boarding, and stops for passengers at each platform in booklet order.
    Passenger Jobs handles the transfers even when warehouse work is off.
    The engine stays coupled after the last passengers get off.
  - **Sorting a yard:** on the map, a yard with two or more freight tracks
    (an Interchange Yard, or a station's freight yard) has **Sort** for it,
    on its page or on a track or cut in it. It shows the plan track by
    track, **By destination** or **By job**; then **Sort now** or **Add to
    the queue**. The engineer pulls, sets out, and couples cars until each
    group stands coupled on its own track.
  - When an order needs the loco turned round, it runs round a wye or a
    loop. If there's none it can reach, it does the move anyway and tells
    you what it couldn't manage.
  - On the road the loco leads: a train with its cars ahead turns on a wye
    or loop within reach and runs loco first, backing in only where a track
    needs the cars first. Picking up cars, a loco turns to face away from
    them only if that's less than about 1 km out of its way; otherwise it
    couples on facing them.
  - Under every page, the last order you gave, with **Undo** while the
    order can still be reversed. Undo removes a queued waypoint without
    repeating work the engineer has already finished.
  - **With the Comms Tablet installed,** these pages are its **Engineers**
    app instead, on the Comms Tablet's home screen, and the engineer's
    tablet is not given, sold, or put in front of you by F9; one you saved
    loads as a Comms Tablet. With the original Multiplayer mod, only the host has the app.
- **A helper, by the whistle or horn (doubleheading).** Any locomotive the
  engineer can drive (steam, diesel-electric, diesel-hydraulic,
  diesel-mechanical, electric, or modded) coupled in the train you drive — and
  not already linked in MU with your lead — can be your helper: press **Helper**
  on its card on the Engineers page (it shows when you are in the lead loco or
  its tender), or **Be my helper** on it on the map. A group of MU-linked
  diesels behind a steam lead can also help as one from a single helper. Then
  from your cab:
  - **Two long:** it releases its brake and works the way your reverser is
    set, matching your throttle/regulator (and cutoff for steam behind steam;
    a steam helper behind a diesel chooses its own cutoff from speed; a manual
    gearbox shifts its own gears; diesel/electric helpers notch up smoothly and
    protect their own motors, transmission oil, amps, fuses, and wheels), and
    shuts off when you do or when you apply dynamic/hydraulic brake.
  - **One short:** it shuts off and applies its brake.
  - **Three short, standing:** it sets back and works the other way. Your
    reverser must be set that way too, or it stays shut off.
  - It listens to your whistle or horn's **sound**, so you can quill a steam
    whistle and you needn't let the cord go between blasts: ease it until the
    sound drops to well under half (a sigh is fine) and pull again. A dip
    shorter than a quarter second, or shallower, is the same blast.
  - A **long** is a pull of a second and a half or more; anything
    shorter is a **short**; a blip under 0.4 s isn't counted, nor is the
    cord springing back after you let it go. The signal ends 2 s after
    your last blast.
  - It answers each signal it takes with two short on its own whistle or horn.
    Your brake handle works the whole train; its automatic brake valve (and any
    MU-linked partners') is cut out while it helps. **Helping** on its card,
    uncoupling it, or connecting MU between it and your lead stops it cleanly.
    **Stop helping** on a helper shuts it off and brakes it, leaving you in charge of
    the train brake. An independent order ends helper duty before it starts.
- **Comms Radio, AI ENGINEER mode** (also in VR). Point at a loco and click
  to take it. Then point at track; the radio's arrow buttons choose the
  order (GO TO MARK, ADD STOP, GO COUPLE, ADD COUPLE, ADD LEAVE 1/2/3/5,
  STOP + CANCEL, HAND BACK, BACK), and a click gives it. GO TO MARK sends
  the train to the point you aim at. STOP + CANCEL brakes immediately and
  clears its orders. On a helper this reads STOP HELPER.

## Orders

**Queue wait…** Press a track, car or locomotive on the map. A wait goes
after the orders already given. With no orders, the train brakes here.
Leave room for other crews to get by. Wait for a set time, sand, your
release, all other cars to clear a track, another crew to finish its
current orders, or a car to be loaded, emptied or coupled. On the
Engineers page, release a wait or remove it with ✕.

**Shuttles.** Queue at least two ordinary stops. Select that engine on
the map and press **Repeat stops**. Each completed stop goes to the back
of the queue. **End shuttle** runs the remaining stops once. Changing the
queue also ends repetition. Coupling, set-outs, conditional waits and jobs
cannot repeat. Turn repetition back on after loading a saved assignment.

**Automatic shutdown.** Turn on **Shut down a light engine after its last
order** in settings to park a solo engine after a successful stop or job.
It applies the hand brake before switching off. Engines with cars, steam
engines, helpers and locomotives with a driver or paired remote stay on.

**Service round trip.** Start with a stopped single locomotive with no other orders
on the spot where you want it back. Choose **Service and return** on
the Service sheet. The crew waits at the pit until you finish service and
press **Release** on Engineers. Paying alone never sends it away.

- **Stop:** the leading end stops at the waypoint.
- **Couple:** runs on up to ten car lengths past the waypoint to the cars
  standing there, couples at walking pace, and leaves their hand brakes set. The engineer
  releases them when the train is ready to leave. Release them yourself if
  you drive it away.
- **Leave N:** stops at the waypoint and cuts off the N cars at the end of
  the train away from the loco, setting their hand brakes.

Its routes keep to the main line rather than passing sidings and yards the
train only passes, keep right on double track, and take a longer, easier way
round a climb too steep for a heavy train. For a train starting or ending on a turntable
approach, the engineer can line up an empty bridge for a straight
crossing. Keep the pit clear. Turning a train on the bridge still takes
manual control. When two AI
trains meet head-on, the shorter one steps aside and the other waits,
unless you set a preference on its log. If the one stepping aside has
nowhere to go, the other tries instead.

It keeps to the posted speed limits (a custom map's own track speeds
included, and a cap on yard tracks), never
throws a switch with a car on it, never plans a way through standing cars
or past cars left too near a switch (about 35 m from the points), and backs
a train through a switchback when that's the way in. It opens the throttle
about a notch at a time and sands before its wheels would slip. If they
slip it eases off, sands, and feels its way back up. It eases the throttle as the traction motors get hot,
and if their fuse is off it shuts off, holds the train, and tells you: reset
the fuse in the cab and it carries on. While driving on its own it sounds
the rulebook's whistle or horn signals: two long before starting forward,
three short before backing up, long–long–short–long approaching a road
crossing, one long approaching a station or yard from the main line, and one
short on stopping (a setting turns these off).

**Hold and resume.** On the Engineers page, press **Hold** to brake and
keep the work and queued orders. Once stopped, press **Resume** to continue
after the engineer checks the train and route. Giving orders during a hold
keeps the hold in effect. If you changed the consist, cancel the orders and
assign the work again. Helpers take their signals from the lead instead.

**Stopping it.** **Stop at marker** on the map sends the train to the
point you pressed. **Stop now / Cancel orders** on the loco's card or
map menu starts braking immediately, ends any job or sort, clears queued
orders and keeps the engineer aboard. **Hand back** also gives the controls back. Taking a lever yourself, aboard
the train or with a remote paired to the loco, hands it straight to you,
and the message says which lever. Stepping into the cab doesn't count,
even where a lever springs into a notch as the cab loads. A
train that stands five minutes on one order tells you what it is waiting
on. If it can't get the train moving, or can't keep it moving, after a
fair try, it tells you why if it can (the wheels slipping on wet rail, or
the train too heavy for it on the grade), drops its orders, and holds the
train on its brakes until you give it another. If the end
of a cut you asked for can't be reached without going through the cars, it
couples on the other end and tells you.

## The conductor

For the train you drive yourself. Aboard it, open the map, press a track,
and choose **Conductor: route here**. The **Conductor** tab shows the plan:
where to, how far, how many reversals, which end leads, the switches to be
thrown, and anything in the way; the route is drawn on the map. Nothing on
the railroad changes yet. Press **Execute** and drive: the conductor lines
the switches ahead of the train and tells you when to stop and reverse, on
the tab and in the game's notifications. It never touches the throttle,
brakes, or reverser. A switch you throw the other way stays as you left it;
the conductor plans around it and says so. On arrival it tells you it's
done. **Stand down** ends it at any time and leaves the switches as they lie.
A train has an engineer or a conductor, not both.

If other traffic changes switches, turn on **Conductor re-lines changed switches**
before assigning a crew. The conductor keeps the route and waits for nearby
traffic to clear before setting the switch again. This includes switches you
throw by hand or radio. Stand down first to take control of the switches.

## With Realistic Brakes

The engineer works the air as a crew would: it won't start until every
car's brakes are off and the train line is charged (it says so while it
waits), it sets the train brake for a stop and steps it up rather than
easing it (American brakes release all the way), and it plans its stops
longer: 0.12 m/s², a setting. Its own cars' hand brakes come off before it
starts; cars it leaves get theirs on.

## Settings

In the mod's settings (Ctrl+F10), and on the Comms Tablet's Settings app
when it is installed:

- **Driving:** top speed on runs, speed for yard moves, the speed cap on
  yard tracks (read when a save loads), how far short of standing cars it
  stops, whether it starts a shut-down loco, whether new engineers on
  steam locos leave the firing to you, and whether driving engineers sound
  whistle and horn signals.
- **Braking:** how hard it plans to brake with cars, running light, and
  with cars on Realistic Brakes.
- **Display:** notifications.
- **Keys:** change **Tablet shortcut** (default F9) to equip the tablet
  you carry on desktop. With the Comms Tablet, select **Engineers** on
  its home screen after equipping it.

An engineer takes the speeds, gap, and braking when it is put on a loco.
Hover a setting's ? in the mod manager's window for more.

## Works with

- **Realistic Brakes** 1.2 or newer: the air as above.
- **Realistic Firing** newer than 1.23.0: its fireman, as above.
- **The Comms Tablet:** the pages become its Engineers app.
- **Skin Manager:** the tablet is kept in saves and comes from the shops.
- **Railroad Contracts:** its waybills are jobs on the Jobs page. Dispatch can
  show which crew has a job and whether it is queued.

## Limits

- **VR:** the tablet's plates can be pressed, but not the tracks and cars
  on its map; use the Comms Radio mode to point at track.
- **Multiplayer Rewrite** lets each player give orders on trains their game controls.
  With the original Multiplayer mod only the host gives orders and drives.
  Everyone needs the same version of AI Engineer.
- After loading, check **Engineers → Saved**. Nothing sets off on its
  own. Resume a draft to check its cars and orders, or discard it.
  **Resume valid** skips held work and drafts needing review. Timed waits
  start over. Check crew and car conditions yourself before releasing a
  restored wait. Give road moves and helper duty again.
- A job whose cars stand in two lots on one track, with other cars between
  them, may be set out with the second lot left uncoupled; couple it
  yourself to turn the job in.
- Removing the mod: a saved engineer's tablet is dropped from the save
  when it loads.
