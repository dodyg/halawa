# Page-load benchmark

Run `dotnet run -c Release --project benchmarks/Halawa.Benchmarks.csproj` to measure five fresh page sessions for Scripting News. Pass a URL to measure another page, or `--no-prefetch` to compare without speculative metadata loading. The first run includes process and engine warm-up; compare subsequent runs across repeated trials, since network and server latency vary.

The clock starts immediately before navigation and stops after the first 1200×800 frame is rendered. It includes Markdown detection, reader navigation, metadata retrieval, and rendering, but excludes process/window startup and does not wait for all images or later updates. Each run creates a new transport and page session. This is a live network benchmark, not an offline regression test.
