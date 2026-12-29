// How often each brightness occurs in the scene. The bins cover sixteen stops.
static const uint BinCount = 64;
static const float DarkestStop = -12, StopsPerBin = .25;
// A sample between two bins counts for both, so that slow changes stay smooth.
static const uint SampleWeight = 16;
