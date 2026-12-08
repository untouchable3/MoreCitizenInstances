# More Citizen Instances (MCI) — Experimental

[简体中文](README.md) · [Developer integration guide](MCI_COMPATIBILITY_GUIDE.en.md)

**Final pre-release: 0.2.25-experimental.** Use Language at the top of the mod settings to switch between Simplified Chinese and English.

## 1. What the mod does

Adds 65,536 pedestrian instances for ordinary residents in Cities: Skylines 1.

The original pool has up to 65,535 usable instance slots. MCI adds a separate pedestrian pool, bringing the two pools to a combined maximum of 131,071 usable slots. As the original pool fills up, ordinary residents whose remaining journey is confirmed to be entirely on foot can move to the expanded pool and continue to their original destination. The city's population limit stays at the base-game value.

## 2. How Two Pools Can Improve Mod Compatibility

Before releasing MCI, I saw that Limit Changer was already available on the Workshop and could raise the Citizen Instances limit. I decided to release MCI because it takes a slightly different technical approach.

MCI keeps the original instance pool and its 16-bit interfaces, and adds a separate high-ID pool for ordinary residents on foot. On a transit trip, walking to the stop, waiting, riding, and transferring all follow the base-game process. After getting off, a resident can move to the high-ID pool only if the rest of the trip is entirely on foot. Transit management mods such as IPT and TLM can keep handling waiting and boarding through the original pool without having to recognize high-ID instances. For example, when a resident takes the bus to work, MCI may handle the walk from the final stop to their workplace.

Residents use the original pool first while it has enough room. As it fills up, MCI can move eligible pedestrians to the high-ID pool, freeing original slots for activities that still rely on them, such as transit, driving, and parking. Keeping the original data structures and game behavior makes it easier for a wide range of mods to work alongside MCI.

## 3. Mod compatibility

MCI includes high-ID pool adapters for specific features in the following mods, allowing those features to recognize or handle high-ID pedestrians:

- TM:PE
- Watch It!
- FPS Camera

Please open an issue on GitHub if you encounter a problem. I’ll continue updating the mod.

## 4. For third-party mod developers

MCI provides `CitizenInstanceApi` to query high-ID pool usage and capacity, look up a high-ID instance by citizen ID, or look up a pedestrian’s citizen ID and current position by high-ID instance ID. Tools that count or locate high-ID pedestrians can use this API. High-ID instance IDs are 32-bit. Developers can treat MCI as an optional dependency and fall back to the base-game behavior when the API is unavailable.

[Developer integration guide](MCI_COMPATIBILITY_GUIDE.en.md)

## 5. Disclaimer

Back up your saves before using this mod.

The author is not responsible for data loss or other problems caused by game updates, mod conflicts, bugs in third-party mods, or corrupted saves.

This mod was developed with AI assistance.

This is an experimental mod and may still contain unknown bugs. The author is not responsible for any resulting data loss or other problems.
