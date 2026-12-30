using TUnit.Core;

// All live Goo windows must share one thread, so tests that open a headless window cannot run in parallel.
[assembly: NotInParallel]
