# Stress test

`c.stress.start` puts artificial load on a server and compares its frame times before and under it. The load goes through
the game, so the server's own plugins and hooks react to it as they would to players. It works on Unity and Ferrite.

**Use it on a test server or a copy, not a live one.** It lags the server on purpose, and its NPCs attack whoever is near. It
refuses to start while there are connected or sleeping players, unless given `-force`.

| Command | |
|---|---|
| `c.stress.start <light\|medium\|heavy> [seconds=60] [-profile] [-force]` | Measures the server for 10s, builds the load up, measures again and logs both with the slowest plugins, saved to `carbon/profiles/stress-*.txt` too. `0` seconds runs until stopped. `-profile` then takes a `c.profile.capture` under load (Ferrite) |
| `c.stress.start custom <seconds> <players> <npcs> <hits> <spawns> <snapshots> <ticks> <loots> [-profile] [-force]` | The same with a load of your own |
| `c.stress.stop` | Ends it and removes what it spawned |
| `c.stress.status` | What it's doing |
| `c.stress.measure [seconds=10] [label]` | Logs frame times, with or without load |

| Preset | Fake players | NPCs | Hits a frame | Spawns a frame | Snapshots a frame | Ticks a second, each | Loots a second |
|---|---|---|---|---|---|---|---|
| `light` | 50 | 50 | 5 | 0 | 50 | 20 | 5 |
| `medium` | 200 | 200 | 30 | 1 | 300 | 20 | 20 |
| `heavy` | 500 | 500 | 100 | 3 | 1500 | 20 | 50 |

- **Fake players** are real player entities, in groups, walking around and taking damage. The ones that die are replaced.
- **Ticks** are the movement packets clients send. Each is encoded as a client does and goes through the server's packet reader,
  input handling and movement validation, so hooks on player input fire. `0` moves the players directly instead.
- **Loots** are the packets for opening a box, which go through the server's RPC handling and checks. They need ticks.
- **Spawns** are wooden boxes, removed after a while. **Snapshots** serialize an entity as it is done to send it to a client.
- **Outgoing traffic** is written, queued and handed to the network library, which has nowhere to send it.
- **Not simulated:** sockets and bandwidth, other RPCs (building, shooting, moving items), voice and EAC. A real server with as
  many players has more to do.
- **The player count stays as it is:** fake players aren't in `BasePlayer.activePlayerList`, so the server doesn't advertise them.
  Plugins that go through that list don't see them either.
- **The frame rate cap is lifted during the test** (`fps.limit`) and restored after: with it, frame times would be mostly waiting.
- **Nothing is saved**, and what it spawned is removed at the end, corpses included. Items dropped by NPCs that died
  despawn as usual.
- **It ends by itself** if frames take over 500ms for 10 seconds.

To see what the time goes to under load on Ferrite, run it with `0` seconds and use `c.profile.capture` (see
[Carbon for Ferrite](./FERRITE.md)).
