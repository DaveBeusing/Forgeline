# Air flights

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

Aircraft that need a [runway](Airfield.md) attack, patrol and escort in flights of up to four. Everybody in a flight has the same task and follows one plan. The rules are in `FlightPlanner.cs` and `AirFlights.cs`, the preview is in `FlightView.cs`.

![The plan of an air strike: the way of three aircraft from the airfield, the direction of the attack and an air defence team next to the target](evidence/air-flights/plan.jpg)

## Tasks

| Order in the ring | Click | What the flight does |
| --- | --- | --- |
| Strike | an enemy or a place | It attacks once. The crews choose the direction, with a short way that keeps away from known air defence. |
| Along a line | first the place, then the direction | It attacks once in this direction. |
| Patrol | a place | It circles over the place until the fuel is just enough for the way home. |
| Escort | an own unit | It circles over the unit. Next to an aircraft it flies on both sides instead. |

- **Attack** and **attack move** work too: aircraft in the selection fly a strike or a patrol, and the units on the ground attack as usual.
- **Shift** adds a task to the queue. The flight begins it when the one before is done.
- **On the minimap** both attacks are strikes, because a direction does not fit there.
- More than four aircraft fly in several flights.

## Before the click

The preview uses the same planner as the flight. It shows

- the way of every aircraft with its turns, the attack and, dashed, the way home;
- the direction of the attack on the ground, or the circle of a patrol;
- known air defence that reaches the way, and the part of the way in its reach, in orange;
- the time until the attack, or how long a patrol can stay;
- how many have to fill up first, and a way that is too long for full tanks, in red.

## From the order to the target

| Step | What happens |
| --- | --- |
| Preparing | Whoever has not enough fuel for the task, less than half of the ammunition or less than 35% health goes to the airfield first and keeps its place in the flight. The others wait. |
| Forming | The time of the attack is known as soon as all are ready. Whoever would be early flies full circles near the start. |
| Approach | Everybody flies its own way. The speed makes up for small delays. |
| Attack | One aircraft after the other passes the target, 2.5 seconds apart, after 5 seconds straight ahead. |
| Way home | The flight lands together unless it has another task. |

- **A moving target:** the flight follows it as long as its side sees it. After that it attacks the last known place.
- **Losses:** when somebody is shot down, the others go on.
- **Somebody without fuel or power** at the airfield is left behind after 60 seconds.
- **A lost airfield** does not end the task. Afterwards the flight uses another field or the [border of the map](Airfield.md#without-an-airfield).

The status line of a selected aircraft names the task, the step and the seconds until its attack.

## Measured

| | |
| --- | --- |
| Time over the target against the plan | at most 1.5 s off in 17 flights with 1 to 4 aircraft, most of them within 0.1 s |
| Distance from the target when passing | at most 2 m |
| Distance from the way in the preview | at most 14 m |
| Time over a place against the preview | 152 s, shown were 140 s |

The numbers come from `AirFlightTests`.

## Saves and replays

A flight is part of the saved match, and its order travels in the movement command. `FlightsOfAMatchSurviveSaveAndReplay` compares a match with its save in every step.

The [ground-attack aircraft](GroundAttackAircraft.md) and the [fighter](Fighter.md) fly these tasks. A fighter that gets the order to attack an aircraft in the air intercepts it. Over a target on the ground it patrols. The reference scene `FlightPlan` shows the picture above.
