# Better Hotkeys (Dawn of War IV)

Read [.agents/README.md](.agents/README.md) first: it routes to the working agreement, live status and notes. People start at [README.md](README.md) and [CONTRIBUTING.md](CONTRIBUTING.md).

Never scan the game's Addressables by caching every bundle in memory; that has OOM'd this machine. When the private `research/` folder is present, use `research/data/contindex.txt` to find the one bundle for an asset and load it alone. Details in [.agents/conventions.md](.agents/conventions.md).
