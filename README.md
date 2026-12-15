<p align="center">
  <a href="https://carbonmod.gg">
    <picture>
      <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/CarbonCommunity/.github/refs/heads/main/profile/press/carbonlogo_w.png">
      <img alt="Carbon" src="https://raw.githubusercontent.com/CarbonCommunity/.github/refs/heads/main/profile/press/carbonlogo_b.png">
    </picture>
  </a>
</p>

<p align="center">
  A fast, self-updating modding framework for <a href="https://rust.facepunch.com">Rust</a> servers.
</p>

<p align="center">
  <a href="https://github.com/CarbonCommunity/Carbon/releases/latest"><img alt="Production build" src="https://github.com/CarbonCommunity/Carbon/actions/workflows/production-build.yml/badge.svg"></a>
  <a href="https://www.nuget.org/packages/Carbon.Community"><img alt="NuGet" src="https://img.shields.io/nuget/v/Carbon.Community.svg"></a>
  <a href="./LICENSE"><img alt="License" src="https://img.shields.io/github/license/CarbonCommunity/Carbon"></a>
</p>

<p align="center">
  <a href="https://github.com/CarbonCommunity/Carbon/releases/latest">Download</a> ·
  <a href="https://carbonmod.gg">Documentation</a> ·
  <a href="https://carbonmod.gg/references/hooks/">Hooks</a> ·
  <a href="https://discord.gg/carbonmod">Discord</a>
</p>

---

Carbon lets you run plugins on your Rust server: small C# files that add commands, features or whole new game modes. It loads them, keeps itself up to date, and gives you an in-game panel to manage everything.

- **Runs Oxide plugins.** Switch from Oxide and keep your plugins.
- **Only does what's needed.** Carbon patches just the parts of the game your plugins use.
- **Updates itself.** New versions are installed when the server starts.
- **Managed in-game.** Plugins, permissions, players and settings, all in one admin panel.
- **Made for developers.** The latest C#, hot reload, Harmony patches and a built-in profiler.

## Install

1. Download Carbon for [Windows](https://github.com/CarbonCommunity/Carbon/releases/latest/download/Carbon.Windows.Release.zip) or [Linux](https://github.com/CarbonCommunity/Carbon/releases/latest/download/Carbon.Linux.Release.tar.gz).
2. Extract it into your server's root folder.
3. Start the server.

Put your plugins in `carbon/plugins`, and type `/cp` in the game's chat to open the admin panel.

Setting up a new server? The [quick start scripts](https://github.com/CarbonCommunity/Carbon.QuickStart) do it for you. Coming from Oxide? Read the [porting guide](https://carbonmod.gg/owners/oxide-porting).

### Which download do I need?

Most servers want the standard **Release** build linked above. The other files on the [releases page](https://github.com/CarbonCommunity/Carbon/releases) are named after what's in them:

| Name | What it is |
| --- | --- |
| `Release` | The standard build. |
| `Debug` | Like Release, with more detailed errors. Meant for development and testing. |
| `Minimal` | Only runs plugins: no admin panel, modules or other extras. |
| `.Vanilla` | Carbon without Oxide support, for servers that only run Carbon plugins. |
| `.Ferrite` | Carbon for Rust's new .NET 11 server. It has its own releases, see [Carbon for Ferrite](./docs/FERRITE.md). |

## Write a plugin

Save this as `carbon/plugins/Hello.cs`. Carbon compiles it right away, and again every time you save.

```csharp
namespace Carbon.Plugins;

[Info("Hello", "You", "1.0.0")]
public class Hello : CarbonPlugin
{
	[ChatCommand("hello")]
	private void HelloCommand(BasePlayer player, string command, string[] args)
	{
		player.ChatMessage($"Hello, {player.displayName}!");
	}
}
```

Continue with [creating your first plugin](https://carbonmod.gg/devs/creating-your-first-plugin), or browse the [available hooks](https://carbonmod.gg/references/hooks/).

## Build from source

You need [Git](https://git-scm.com) and the [.NET SDK](https://dotnet.microsoft.com/download) (10 and 11).

```
git clone https://github.com/CarbonCommunity/Carbon.git
cd Carbon
setup.bat
```

On Linux, run `./setup.sh` instead. It downloads everything Carbon depends on, including Rust's own assemblies, and puts the result in `release`. After that, use the scripts in [`tools/build`](./tools/build) to update or rebuild.

### Project structure

| Folder | What's inside |
| --- | --- |
| [`src/Carbon.Components`](./src/Carbon.Components) | Carbon itself: startup, plugin API, compiler, modules and Oxide support. |
| [`src/Carbon.Hooks`](./src/Carbon.Hooks) | The hooks plugins can use, and the tool that generates the Oxide ones. |
| [`src/Carbon.Profiler`](./src/Carbon.Profiler) | The profiler, also available as a standalone Harmony mod. |
| [`src/Carbon.Tests`](./src/Carbon.Tests) | Automated tests that run on a real Rust server. |
| [`tools`](./tools) | Build and update scripts. |

[Carbon 3.0](./docs/CARBON-3.md) explains the architecture in detail.

### Branches

| Carbon branch | Rust branch | Build |
| --- | --- | --- |
| `production` | `release` | [Production](https://github.com/CarbonCommunity/Carbon/releases/tag/production_build), the stable version |
| `main` | `release` | [Edge](https://github.com/CarbonCommunity/Carbon/releases/tag/edge_build), updated with every change |
| `experimental` | `release` | [Experimental](https://github.com/CarbonCommunity/Carbon/releases/tag/experimental_build), features being tried out |
| `rust_beta/release` | `release` | [Rust (Release)](https://github.com/CarbonCommunity/Carbon/releases/tag/rustbeta_release_build) |
| `rust_beta/staging` | `staging` | [Rust (Staging)](https://github.com/CarbonCommunity/Carbon/releases/tag/rustbeta_staging_build) |
| `rust_beta/aux*` | `aux*` | Rust's experimental branches, with limited support |

## Contribute

Pull requests are welcome. Open them against `main`, unless the change is only for one of Rust's beta branches. For bugs and ideas, [open an issue](https://github.com/CarbonCommunity/Carbon/issues) or talk to us on [Discord](https://discord.gg/carbonmod).

If Carbon is useful to you, you can support its development on [Patreon](https://patreon.com/CarbonMod). Thank you to everyone who does.

## License

Carbon is licensed under the [GNU GPL v3](./LICENSE).
