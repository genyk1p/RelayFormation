# Changelog

## 0.4.0 — 2026-12-28

- **Fly the formation** (with MechJeb installed): the written maneuvers are flown one after another. The game goes to the relay of the next one, MechJeb flies it with its warp, the
  orbit is checked. It stops by itself and says why: a maneuver or an alarm of yours comes first, something breaks or stops the time, a window opens, the link or the charge is
  lost, you step in, a maneuver has failed. A burn that has begun is always finished; «Go on» goes on from there. At the end the window counts the formation again.
- **Spread evenly:** when the planes have different numbers of relays, the window can choose the planes itself, as many relays in each as can be, for the least Δv. The price is shown before
  anything is written. «All to the nearest» drops the choice.
- A plane you choose for a relay has no tolerance any more: the relay turns there from any angle, the Δv is in the table. It used to be left out as «too far», and at a polar formation of two
  planes even a tolerance of 100 % let it in or not by a hundredth of a degree.
- Maneuvers written after the list of saves had been opened lost their alarms at once, and the next writing took them for yours.
- The window hides with the game's interface (F2). It stayed in its place unseen, and took the clicks and the mouse wheel there.
- Of windows of several of these mods the one just opened or clicked is in front. Before, one of them always took the clicks where they overlap.
- With a bigger scale of the interface, set in flight, an open window stays on the screen.
- Opened for the first time in flight, the window stands at the left of the screen, clear of those of NearbyTransfer and FlightSheet.
- A long name of a relay is whole in its hint, and the nodes the window has written stand first in the column «Engine»: both used to be cut off.
- Maneuvers written to a relay that was the target of your ship vanished once the target was dropped or changed.
- With Kerbalism a radioisotope generator counts as one, and so does a fuel cell that is switched on: a relay with an ion engine had a tenth of its Δv.
- The window warns when the height of the formation, or the orbits on the way to the places, cross the path of a moon.
- Relays dropped at another body in the same scene are seen at once; relays of one name are told apart by a number, a new name shows at once.
- The alarms of a relay that is gone (docked, crashed) are deleted with the next writing.
- A satellite put there by a contract is out of the formation until you tick it.
- «Count again» no longer promises the written formation when the ticked relays are others.

New since 0.2.0, the last version released on its own (0.3.0 and 0.3.1 came out only inside Homestead Pack):

- **Several planes:** the field «Planes», the angle between their nodes and the shift of the places between neighbouring planes. All planes have one altitude and one inclination; a button in a relay's line
  chooses its plane.
- **The link at the burn:** when the relay seems to be behind a body from the home world during a burn, its line and its alarm say so.
- A long tooltip stays on the screen.

## 0.3.1 — 2026-12-25 (in Homestead Pack only)

- A long tooltip stays on the screen: near an edge it moves to where there is room for it.

## 0.3.0 — 2026-12-22 (in Homestead Pack only)

- Several planes (stage 2 of the author's plan): the field «Planes» with the angle between their nodes (empty — 180° / planes
  for a polar formation, 360° / planes for others) and the shift of the places between neighbouring planes (empty — half of
  the gap in a full plane). All planes have one altitude and one inclination; each relay goes to the plane nearest to its
  orbit, or to the one chosen by the button in its line; each plane has its own ring of places. A relay farther from its
  plane than the inclination tolerance is left out with «too far from plane N». Anchors stand in their planes; the first one
  sets the rings of the others, and an anchor of another plane off its ring makes the formation impossible (both named).
  One plane works exactly as before.
- The link at the burn (Mike S): when from the alarm to the end of a maneuver the relay seems to be behind a body from the
  home world (by the orbits, CommNet's occlusion), the relay's line and the alarm say so. Only a warning; links through other
  relays and antenna range are not counted; no warning without «require signal for control» or with a crew aboard.
- The column «Plane» of the plan (the angle to turn) is called «Turn» now; the plan has a column of the plane number.

## 0.2.0 — 2026-12-13

- Other tech trees (reported by Mike S, Gradual Progression Tech Tree): when a tree leaves the node Advanced Unmanned Tech
  without parts or drops it, the window opens with any node that has a probe core with a full SAS, and the line «Not
  available yet» names the cheapest of them. No such probes in the tree — the window is open. The stock tree is as before.
- Alarms with the stock alarm clock switched off by another mod (reported by Mike S, StockAlarmClockDisabler): the window
  sets them in Kerbal Alarm Clock, tied to the relay, stopping the time warp, and replaces its old ones there too. With
  neither clock the window says so in plain words, before and after writing.
- The message after writing no longer promises «an alarm before each» when alarms were not set.

## 0.1.0 — 2026-12-06

- First version: the window «Relay formation» in flight, the map and the Tracking Station — the relays of a body with a
  mark «in the formation» each; one circular orbit (altitude, inclination), one period (drift a year), equal gaps; for
  each relay a plane turn, two burns to the altitude, phasing in k revolutions; anchors (no engine, fuel, power or Δv),
  errors (too far from the inclination, two anchors of different periods or planes); Δv needed and on board, also for
  vessels not loaded; maneuver nodes for every relay (loaded or not) and a stock alarm before each burn; count again.
  Opens with the node Advanced Unmanned Tech. Times: the first burn an hour after the count at the soonest, burns of different
  relays at least 20 minutes apart (a taken time waits for the next pass of the burn's point of the orbit).
