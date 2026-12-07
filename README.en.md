# More Citizen Instances (MCI) — Experimental

[简体中文](README.md) · [Developer integration guide (Chinese)](MCI_COMPATIBILITY_GUIDE.md)

**Final pre-release: 0.2.25-experimental.** Use Language at the top of the mod settings to switch between Simplified Chinese and English.

## 1. What the mod does

Adds 65,536 pedestrian instances for ordinary residents in Cities: Skylines 1.

The original pool has up to 65,535 usable instance slots. MCI adds a separate pedestrian pool, bringing the two pools to a combined maximum of 131,071 usable slots. As the original pool fills up, ordinary residents whose remaining journey is confirmed to be entirely on foot can move to the expanded pool and continue to their original destination. The city's population limit stays at the base-game value.

## 2. Why I chose two pools

Before releasing MCI, I saw that Limit Changer was already available on the Workshop and could raise the Citizen Instances limit. I decided to release MCI because it takes a slightly different technical approach.

To improve compatibility with other mods, I kept the original instance pool and its 16-bit interfaces, and added a separate pool for residents on foot. Waiting for transit, transferring, driving, and parking still use the original pool. Mods that rely on the original interfaces can continue working with low-ID instances. Features that need to recognize expanded-pool pedestrians can use MCI’s API or a dedicated adapter.

## 3. Mod compatibility

MCI provides adapters for the following mods:

- TM:PE
- Watch It!
- FPS Camera

Please open an issue on GitHub if you encounter a problem. I’ll continue updating the mod.

## 4. Disclaimer

Back up your saves before using this mod.

The author is not responsible for data loss or other problems caused by game updates, mod conflicts, bugs in third-party mods, or corrupted saves.

This mod was developed with AI assistance.

This is an experimental mod and may still contain unknown bugs. The author is not responsible for any resulting data loss or other problems.
