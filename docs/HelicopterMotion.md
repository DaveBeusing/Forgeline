# Helicopter motion

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

A helicopter hangs below its rotor like several tons on a rope. All of this is only a picture. The simulation keeps every aircraft level and does not know about any of it, so maps, seeds, saves and replays stay the same. How aircraft really fly is described in [Air movement](AirMovement.md).

![Helicopters in the middle of a movement](evidence/helicopter-motion/situations.jpg)

## What you see

| Situation | Picture |
| --- | --- |
| Speeding up, braking | The nose goes down or up, then the hull swings back to rest |
| Turning | The hull leans into the turn |
| Hovering | It drifts by less than half a metre and never hangs quite still |
| Starting | The rotor turns slowly, then faster, until single blades melt into a disc. Standing next to its pad it is off |
| Low above the ground | Grass bends away from it and dust runs outward. Over snow the dust is white, over water it is spray |
| Badly damaged | It sways, turns its nose to and fro and leaves smoke and fire behind |
| Shot down | It spins around its rotor with its nose low, burns and falls. The hull stays whole until it hits the ground |

It is heard before it is seen: a deep beat reaches 2.5 times as far as other sounds. Close to it the bright sound of the blades joins in, and on the ground the engine idles. Both come from the direction of the aircraft.

## How it works

After every tick `MechanicalPoseHistory` hands the way of a visible aircraft to `AircraftBody.Advance`. The result belongs to this tick and never changes. A picture between two ticks mixes the two states with `AircraftPose`, so a pause stops the movement and a replay shows the same one.

- `AircraftTraits` says how heavy each aircraft looks: swings per second, damping, lean, sway, and where its rotors sit. Every aircraft with a rotor needs an entry in `UnitPresentations.cs`.
- The hull turns around the rotor and not around its own middle. On the ground it stands on the slope below its wheels.
- `RotorDiscs` draws the discs of fast rotors as soft effects. They are no part of the model, because a solid model cannot be half transparent. The shadow always shows single blades.
- `Downwash` finds the six strongest rotors near the view. Six is the number of places that the grass shader reads. The wind from a rotor ends at eight times its radius above the ground.
- `DownwashDust` follows from the time alone, so it stores nothing between two pictures.

Blades and hull are equal in all three detail levels, and the rotor turns in each of them. `HelicopterFlightNativeTests` records a flight with start, turn and braking and draws the same moments with two neighbouring levels.

## Quality levels

| | Low | Medium | High | Ultra |
| --- | ---: | ---: | ---: | ---: |
| Puffs of dust per rotor | none | 22 | 34 | 48 |
| Grass bends, with moving plants | no | yes | yes | yes |
| Discs of the rotors | yes | yes | yes | yes |

## Cost

| Work for twelve helicopters on the processor | Time |
| --- | ---: |
| Movement, per simulation tick | 0.012 ms |
| Discs and dust, per picture | 0.20 ms |

These values come from `HelicopterMotionBenchmarks` in a Linux container with four cores. A helicopter has 3,968, 1,692 and 616 triangles in its three levels. On a software adapter twelve of them close to the camera take about 1.4 times as long to draw as twelve battle tanks in the same places. Discs and dust made no difference that could be measured there. The goal of 0.5 ms graphics time at Medium still has to be checked on the reference machine with the scene `HelicopterFlight`.

```powershell
dotnet run -c Release --project benchmarks/ForgeLine.Rendering.Benchmarks -- --filter '*HelicopterMotion*'
```

The transport helicopter flies like this in the match, see [Air lift](AirLift.md). The reference scenes `HelicopterMotion` and `HelicopterFlight` show the situations above and twelve helicopters in formation.

![Twelve helicopters in formation](evidence/helicopter-motion/flight.jpg)
