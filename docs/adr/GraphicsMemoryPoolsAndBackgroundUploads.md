# Graphics memory pools and background uploads

Status: Accepted

## Context

Every mesh and texture was a resource with memory of its own. The driver had to find memory for each of them, and the copy into graphics memory ran on the same queue as the drawing. When many new models or pieces of ground came into view at once, both made a frame longer.

## Decision

- Meshes, textures and frame data each have a pool of 8 MiB heaps. `GraphicsMemoryBlocks` hands out places in them. It takes the smallest gap that fits and joins neighbouring gaps again.
- Resources above 1 MiB get memory of their own. In the heaps they would leave gaps that nothing else fills. Loading and unloading around 300 MB in random order kept 91 % of the heaps in use on average with this limit, but only 78 % with 4 MiB in heaps of 32 MiB.
- One empty heap per pool stays for the next load. Others are released.
- Pictures and depth that are drawn into, writable resources and readback buffers keep memory of their own. They are few and large, and compute passes may rely on zeros at the start. Graphics cards also compress them best this way.
- Uploads run on a copy queue with its own fence. A resource belongs to its upload until the copy is complete. If a frame needs it earlier, the graphics queue waits for the copy, the processor does not.
- `IGraphicsDevice.UploadBytesLeft` tells loading that can wait when to stop: after 4 MiB or one millisecond in a frame, or when earlier copies still fill the upload memory. What a frame needs is always accepted.
- Frame data lies directly in graphics memory where the device offers it (GPU upload heaps), up to 256 MiB. Otherwise it stays in system memory. `GraphicsConfiguration.FrameDataOnCard` switches this off.

## Consequences

- Each buffer still takes at least 64 KiB, as before, because Direct3D places buffers only at multiples of that size. Putting several meshes into one buffer would save it. The frame evidence compares each buffer with its native size, so that change needs a new form of evidence.
- Memory in a pool can hold old content. Meshes and textures are always filled completely. Frame data buffers are cleared when they take a used place.
- Meshes and textures stay in the common resource state. Copying and drawing promote them, so uploads need no barriers.
- What to load and what to remove is still decided outside. Streaming will use the limit.
