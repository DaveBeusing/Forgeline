# Sharp picture from smaller frames

Status: Accepted.

## Context

A lower world resolution makes a picture cheaper. Until now each picture was enlarged on its own, so thin wires broke up and everything became soft. The size was also fixed for the whole match, although a battle can cost several times as much as a quiet base. [Temporal antialiasing](TemporalAntialiasing.md) already moves the world by parts of a pixel and knows where everything was before. That is all that is needed to collect the missing pixels over several pictures.

## Decision

- **One filter for both.** The temporal blend also enlarges. Its history has the size of the window, while the world is smaller. Each new picture contributes to the pixels near its own sample points, and the others keep what earlier pictures have shown.
- **Enlarging comes before particles.** Water, smoke, particles, glow, markers and interface follow afterwards at full size. They leave no trail, because they are not part of the history. The depth is enlarged with them: exact on surfaces, and taken from the nearest sample at edges.
- **More positions at smaller sizes.** The cycle of shifts gets longer the smaller the world is, and more pictures count, up to 96 while the camera rests.
- **Short light does not stay.** A history pixel also remembers how many pictures it holds. Where the surroundings change brightness, old light is given up at once.
- **Finer textures.** Texture levels are chosen for the finished size, not for the size of the world.
- **The size may change with every picture.** All targets are created for the largest size, and a smaller world uses a part of them. A change allocates nothing and keeps the history.
- **`ResolutionController` holds the frame rate.** It uses the measured time of the graphics card and aims at 92 % of the time for a picture. Three measurements above that lower the size at once to what should fit. It grows by one step of 2 % only after half a second below 82 %. A step that turns out to be too much doubles the wait, up to eight seconds, so the picture does not pump.
- **Measurements belong to a size.** The time of a picture arrives a few pictures later. Times of pictures with another size are ignored.
- **Off by default.** The player chooses the frame rate and the smallest size. The world resolution is the upper limit. A world resolution below 100 % uses the temporal filter unless another one is chosen.
- **`ITemporalFilter` is the place for other filters.** It gets the pictures, the cameras and the sizes and returns a finished picture. Libraries of graphics vendors would fit there. They need their own decision about licences and packages.

## Alternatives

- **Enlarge after everything else:** cheaper, because smoke and glow are calculated small as well. Fast particles would leave trails or need a mask, and fine sparks would break up.
- **A new set of targets for each size:** saves memory while the world is small, but every change would stop the game for a moment.
- **Lower quality settings instead of the size:** shadows and plants would visibly appear and disappear.
- **A filter from a vendor:** good results, but only on some cards or with an additional library.

## Consequences

- Holding a frame rate always turns on temporal antialiasing. Software rendering, linear composition that is not supported, and profiles that were reduced to fit the memory keep a fixed size.
- The largest size decides about the memory. An enlarged picture needs 8 bytes per pixel of the window in addition.
- Reference captures and tests always show the size that was asked for.
- If the processor is the limit, a smaller world does not help. The controller only looks at the graphics card and then leaves the size alone.
- The savings on real hardware are measured together with the other open values in #623.

[Compared pictures](../evidence/sharp-upscaling/compared.jpg) of a battle, enlarged: native on the left, two thirds with this filter in the middle, two thirds as before on the right. [The same while the camera moves](../evidence/sharp-upscaling/moving.jpg), from top to bottom.
