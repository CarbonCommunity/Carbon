# Carbon

Carbon is a modding framework for [Rust](https://rust.facepunch.com) game servers. It patches the game in memory with Harmony and compiles C# plugins on the server. Other people write those plugins, many of them private, and servers update Carbon by themselves, so what we ship runs next to code we have never seen.

**Fast and light, everywhere.** A faster server is why owners pick Carbon. Nearly everything shares the game's main thread, so slow code or garbage is a freeze for every player. Hooks are the hottest part, but startup, compiling, commands and memory that is never given back count too. What nobody uses should cost nothing.

**Oxide plugins just work.** Nearly every public plugin is written for Oxide, another Rust modding framework. So what Oxide does is our reference, odd parts included: its API in `Carbon.Oxide`, the hooks and the CUI. Plugins use much of it that nothing in this repository calls. Breaking it can still be right, but whoever decides that has to know what breaks.

**The rest is free to change.** Most of Carbon is `public`, which does not mean that plugins depend on it.

**Oxide is optional.** Carbon Vanilla is the build without `Carbon.Oxide`, so the core does not know about Oxide. `OxidePackage.cs` plugs it in.

**The game moves.** Rust updates every month, so what anyone remembers of its code, or an old copy of it, is out of date. `rust/` holds the current DLLs: `setup` downloads them, `update` in `tools/build` refreshes them.

**A server proves it, a build does not.** A hook on the wrong method still compiles. We try changes on a real server, with a small plugin to test them.

**One source, two runtimes.** `net48` on Unity's Mono and `net11.0` on Ferrite, Rust's new server (`-p:CarbonFerrite=true`). CI builds both, and Release fails on warnings.

How things work, and why: `docs/`, `src/Carbon.Tests/`, and `site/devs/internals/` in https://github.com/CarbonCommunity/Carbon.Website.

**This file** is loaded into every agent session, so each line has to earn its place. Fix a line that became wrong. Anything beyond that is up to a maintainer, not a side effect of other work.
