# Particles on the graphics card

## Status

Accepted. [Dense smoke](DenseSmoke.md) changes the limits of the covered area. It replaces the creation of particles, the upload and the limits of [Bounded analytic GPU particles](BoundedAnalyticGpuParticles.md). What that decision says about authority, visibility, order and composition stays in force.

## Context

The processor wrote every particle of every picture: its start, speed, age, color and size, 64 bytes each. That limited a picture to 512, 2,048 or 4,096 particles. A large battle needs far more, and whatever did not fit was missing. Clods and splinters fell through the ground, because nobody knew where it was.

## Decision

- **The processor describes effects, not particles.** Each visible layer of an effect becomes one record of 160 bytes with its place, age, color, number of particles and start value. A compute step turns all records into particles.
- **A particle has no memory.** Its place follows from the record, its number and its age. Nothing is kept from one picture to the next. A pause, a jump in time, another frame rate or an effect that comes into view late therefore need no special care, and two captures of the same moment are the same.
- **The way it is drawn stays.** The compute step writes the same 64 bytes that the processor wrote before, and the same shader draws them.
- **Contact with the ground.** Clods, splinters, sparks and cartridge cases land on the heights of the map, jump once and lie still. A flight is followed in 24 equal steps of the lifetime, so the place of the impact does not depend on the frame rate. The dust behind a clod ends where the clod lands.
- **Air and source.** Sparks and clods lose speed to the air. Muzzle flash, its smoke and the cartridge take over the speed of the vehicle that fires. Only a visible vehicle tells its speed.
- **Limits.** 16,384 particles at Low, 65,536 at Medium, 131,072 at High and 262,144 at Ultra. The limits of the covered area stay as they were, because they protect the time for drawing.
- **Captures.** A frame that records evidence must not compute anything. There the processor creates the particles with the same steps. A test compares both for every effect.

## Alternatives

- **Particles that live in a buffer and move a step per frame:** the usual way, and the one the plan suggested. It needs lists of free places, a sort on the graphics card, a way to remove the particles of effects that a player may no longer see, and a warm-up for captures. All motions of the game can be calculated directly.
- **Indirect draws:** the processor knows the number of particles, because it chose the effects. An indirect draw would save nothing, and evidence captures cannot use it.
- **Contact through the depth of the picture:** the path of a splinter would change with the camera.
- **Speed for dust behind vehicles:** its source moves all the time. A trail that stays in place needs the earlier places of the vehicle, which is a task of its own.

## Consequences

- The time of the processor grows with the number of visible effects and no longer with the number of their particles.
- The heights take 8.4 MB for a map of 4,096 m or more. The particles take 1 MB and grow with the battle up to 4 MB at Medium and 16 MB at Ultra.
- Smoke and dust drift in the same wind as before. The wind is not yet shared with trees and grass.
- A motion that depends on earlier pictures, such as smoke that flows around a house, is not possible with this design.
- Particles do not land on houses or vehicles.
- The time on a graphics card is an open measurement.

[A large battle](../evidence/card-particles/battle-before-after.jpg) in software, before on the left and after on the right. It should look the same.
