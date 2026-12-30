# Vehicle motion

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

Vehicles look heavy: the hull hangs on springs, follows the ground and rocks when the gun fires. Wheels and tracks stay on the ground and turn as far as the vehicle drives. All of this is only a picture. The simulation keeps every vehicle level and does not know about any of it, so maps, seeds, saves and replays stay the same.

## What moves

| Situation | What you see |
| --- | --- |
| Setting off, braking | The bow comes up or drops, then the hull rocks back to rest |
| Turning | The hull leans outward. The outer track runs faster than the inner one, and on the spot they run against each other |
| Slope, crater, bump | The vehicle lies on the ground below it. Every wheel goes up and down on its own |
| Firing | The hull rocks against the direction of the shot. Artillery rocks most |
| Artillery with a target | Lowers its spade before it fires. The spade takes a third of the push |
| Infantry fighting vehicle with squads getting in or out | Lowers its rear ramp within a second and closes it again before it drives on |
| Flak tank | The turret shows where the guns really point, also while they still turn. The guns rise almost straight up, and the search radar turns all the time |
| Something to aim at, or just hit | The hatch of the commander closes and the lights go out |
| 12 seconds of calm | The hatch opens. At night the vehicle drives with its lights on |
| All the time | Antennas lag behind the hull and swing back |

## How it works

After every tick `MechanicalPoseHistory` hands the way of a visible vehicle to `VehicleBody.Advance`. The result belongs to this tick and never changes. A picture between two ticks mixes the two states with `VehiclePose`, so a pause stops the movement and a replay shows the same one.

- `VehicleTraits` says how heavy each unit looks: swings per second, damping, lean for braking and turning, and the push of a shot. Change the feeling of a unit there.
- `VehicleGround` reads the terrain below ten places of a vehicle and lays a flat board on it. Craters come from the ground marks of the picture. Small bumps belong to their place on the map, and roads are nearly smooth. On a bridge the vehicle stays level.
- `VehicleBody` moves pitch, roll and height like springs in steps of 1/120 second. They stay stable at every game speed.
- The gun makes up for the tilt of the ground, so it still points at its target.

A vehicle at rest keeps the same state object, so nothing has to be sent again.

## Moving parts in the models

The models carry named parts, see the table in [Blender mechanical authoring](BlenderMechanicalAuthoring.md#supported-motion-semantics). `build/vehicle_parts.py` builds tracks, antennas and hatches for all vehicles.

A track consists of six parts per side: two around the end wheels, two slopes, the top and the ground. Each holds whole links of 0.3 m. A part moves by one link and starts again, which looks like an endless belt. For this the length must match `VehiclePose.LinkMeters`.

A vehicle has at most 32 moving parts per mesh. The largest one, the artillery, has 24 on the hull and 5 on the gun. Only the closest detail level has moving parts. Further away the whole vehicle still leans and rocks.

## Lights at night

`LocalLightSubmission` adds one warm light in front of every calm vehicle. It follows the rules of all [local lights](adr/ClusteredLocalLights.md): it needs the night, counts against the same limits and stands together with its neighbours far away. The setting **Local lights** turns it off, and the Low preset has none.

## Cost

| Work | Without springs | With springs |
| --- | ---: | ---: |
| Per simulation tick | 0.02 ms | 0.15 ms |
| Parts per picture | 0.12 ms | 0.18 ms |

Together that is less than 0.2 ms more, with a target of 0.5 ms.

These values come from `VehicleMotionBenchmarks`. It measures 80 vehicles that drive in curves through a field of craters, in a Linux container with four cores.

```powershell
dotnet run -c Release --project benchmarks/ForgeLine.Rendering.Benchmarks -- --filter '*VehicleMotion*'
```

There is no setting for the springs, because turning them off would save nothing that can be noticed.

The hatch and the antennas need two draws of their own for every kind of truck in view, and three for the scout. With **Object detail** on Low they stay at rest and are drawn together with the body, so a vehicle needs no more draws than before it had them. For this, `MechanicalGeometryBatching.JoinFittings` puts their triangles right behind those of the body when a mesh is loaded.

## Check it

The reference scene `VehicleMotion` shows eight vehicles in the middle of a movement: a braking tank, a truck in a turn, a gun that has just fired, a scout in a crater, a tank that fires to the side, a tank on the edge of a crater, a calm truck and a gun that turns.

```powershell
dotnet test --project tests/ForgeLine.Presentation.Tests/ForgeLine.Presentation.Tests.csproj -c Release --no-build -- --filter-class ForgeLine.Presentation.Tests.VehicleMotionTests ForgeLine.Presentation.Tests.MechanicalMotionTests
```

![The same vehicles before and now](evidence/vehicle-motion/before-after.jpg)
