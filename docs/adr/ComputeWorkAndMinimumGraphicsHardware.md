# Compute work and minimum graphics hardware

Status: Accepted

## Context

Selecting objects, simulating particles and filtering pictures should move to the graphics card, because large battles spend most of the frame on the processor. The graphics layer offered only direct draws, and it accepted feature level 11_0.

## Decision

- The graphics layer offers compute pipelines, writable buffers and textures, indirect dispatches and draws with a count buffer, clears and copies for reading back.
- The minimum is feature level 12_0 with resource binding tier 2. The next milestones build on these features and keep one way to draw the game. A second path for older cards would double the work and the tests for every renderer.
- A computer with an older card gets a message instead of the software adapter. Drawing in software would start, but it is far too slow to play.
- Compute work runs on the direct queue. A second queue adds synchronization, and its gain has to be measured first.
- The command context tracks the state of writable resources. Buffers return to their first state after every frame, so their state is tracked per frame. Each mip of a texture keeps its own state.
- Buffers are bound by address, not by a view. This costs no descriptor and allows any offset. In return, shaders must stay inside their buffers. The debug layer with GPU-based validation checks the tests where Windows has it installed.
- Counters are ordinary buffers. The hidden counters of append buffers need a view and offer nothing more.

## Consequences

- Cards before feature level 12_0 no longer start the game.
- Every dispatch waits for earlier writes to the resources that it uses, even if they do not overlap. Work that may overlap needs separate buffers.
- Frame evidence describes only direct draws. The first renderer that draws indirectly has to extend it.
- Mesh shaders, work graphs and ray tracing stay out of scope.
